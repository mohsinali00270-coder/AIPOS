using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Pos;

/// <summary>Shifts and cash management (SHF-01..05): float, cash in/out, blind close, X and Z reports.</summary>
public sealed class ShiftService(AppDbContext db, ICurrentUser me, IStoreAccess storeAccess, ApprovalService approvals)
{
    private static readonly SaleStatus[] Counted = [SaleStatus.Completed, SaleStatus.PartiallyReturned, SaleStatus.Returned];

    public async Task<(ShiftDto Shift, bool Duplicate)> OpenAsync(OpenShiftRequest r, bool offline, CancellationToken ct)
    {
        var id = r.Id ?? Guid.NewGuid();
        if (await db.Shifts.AnyAsync(s => s.Id == id, ct)) return (await GetAsync(id, ct), true);

        var register = await db.Registers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r.RegisterId, ct)
                       ?? throw new NotFoundException("Register", r.RegisterId);
        if (!register.IsActive) throw new BadRequestException("This register is disabled.");
        await storeAccess.EnsureCanAccessAsync(register.StoreId, ct);

        var open = await db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.RegisterId == register.Id && s.Status == ShiftStatus.Open, ct);
        if (open is not null)
            throw new ConflictException($"{open.UserName} already has an open shift on this register since {open.OpenedAt:g}. Close it first.");

        var shift = new Shift
        {
            Id = id, StoreId = register.StoreId, RegisterId = register.Id, UserId = me.UserId!.Value, UserName = me.UserName ?? "",
            OpenedAt = offline && r.DeviceOpenedAt is DateTime dev ? dev : DateTime.UtcNow, OpeningFloat = r.OpeningFloat, Notes = r.Notes
        };
        db.Shifts.Add(shift);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(id, ct), false);
    }

    public async Task<ShiftDto?> CurrentAsync(Guid registerId, CancellationToken ct)
    {
        var id = await db.Shifts.Where(s => s.RegisterId == registerId && s.Status == ShiftStatus.Open).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        return id is Guid sid ? await GetAsync(sid, ct) : null;
    }

    public async Task<ShiftDto> GetAsync(Guid id, CancellationToken ct)
    {
        var s = await db.Shifts.AsNoTracking().Include(x => x.Register).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Shift", id);
        await storeAccess.EnsureCanAccessAsync(s.StoreId, ct);
        // Blind count: expected cash is shown only after the shift is closed.
        return new ShiftDto(s.Id, s.StoreId, s.RegisterId, s.Register.Name, s.UserId, s.UserName, s.Status, s.OpenedAt, s.OpeningFloat,
            s.ClosedAt, s.CountedCash, s.Status == ShiftStatus.Closed ? s.ExpectedCash : null, s.OverShort, s.RequiresReview, s.Notes);
    }

    public async Task<PagedResult<ShiftDto>> SearchAsync(Guid? storeId, Guid? registerId, ShiftStatus? status, bool? requiresReview,
        DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.Shifts.AsNoTracking().AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(s => allowed.Contains(s.StoreId));
        if (storeId is Guid st) q = q.Where(s => s.StoreId == st);
        if (registerId is Guid rg) q = q.Where(s => s.RegisterId == rg);
        if (status is ShiftStatus ss) q = q.Where(s => s.Status == ss);
        if (requiresReview is bool rr) q = q.Where(s => s.RequiresReview == rr);
        if (from is DateTime f) q = q.Where(s => s.OpenedAt >= f);
        if (to is DateTime t) q = q.Where(s => s.OpenedAt <= t);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(s => s.OpenedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new ShiftDto(s.Id, s.StoreId, s.RegisterId, s.Register.Name, s.UserId, s.UserName, s.Status, s.OpenedAt, s.OpeningFloat,
                s.ClosedAt, s.CountedCash, s.Status == ShiftStatus.Closed ? s.ExpectedCash : null, s.OverShort, s.RequiresReview, s.Notes))
            .ToListAsync(ct);
        return new PagedResult<ShiftDto>(rows, page, pageSize, total);
    }

    // ------------------------------------------------------------------ cash in / out (SHF-02)
    public async Task<(CashMovementDto Movement, bool Duplicate)> AddCashMovementAsync(Guid shiftId, CashMovementRequest r, bool offline, CancellationToken ct)
    {
        var id = r.Id ?? Guid.NewGuid();
        var dup = await db.CashMovements.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (dup is not null) return (ToDto(dup), true);

        var shift = await db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == shiftId, ct) ?? throw new NotFoundException("Shift", shiftId);
        await storeAccess.EnsureCanAccessAsync(shift.StoreId, ct);
        if (shift.Status != ShiftStatus.Open && !offline) throw new BadRequestException("This shift is closed.");

        Guid? approvedBy = null;
        if (r.Type != CashMovementType.CashIn)
        {
            var limits = await approvals.GetMyLimitsAsync(ct);
            if (limits.MaxCashOutAmount is decimal max && r.Amount > max)
                approvedBy = (await approvals.VerifyAsync(r.Approval, ["Shifts.Approve"],
                    l => l.MaxCashOutAmount is null || l.MaxCashOutAmount >= r.Amount,
                    $"{r.Type} of {r.Amount:N2} is above your limit of {max:N2}.", ct)).UserId;
        }

        var m = new CashMovement
        {
            Id = id, ShiftId = shiftId, Type = r.Type, Amount = r.Amount, Reason = r.Reason.Trim(), UserId = me.UserId!.Value,
            ApprovedBy = approvedBy, Date = offline && r.DeviceDate is DateTime dev ? dev : DateTime.UtcNow
        };
        db.CashMovements.Add(m);
        await db.SaveChangesAsync(ct);
        return (ToDto(m), false);
    }

    public async Task<IReadOnlyList<CashMovementDto>> CashMovementsAsync(Guid shiftId, CancellationToken ct)
        => (await db.CashMovements.AsNoTracking().Where(m => m.ShiftId == shiftId).OrderBy(m => m.Date).ToListAsync(ct)).Select(ToDto).ToList();

    // ------------------------------------------------------------------ close (SHF-03 / SHF-05)
    public async Task<(ShiftReportDto Report, bool Duplicate)> CloseAsync(Guid shiftId, CloseShiftRequest r, bool offline, CancellationToken ct)
    {
        var shift = await db.Shifts.Include(s => s.Register).FirstOrDefaultAsync(s => s.Id == shiftId, ct) ?? throw new NotFoundException("Shift", shiftId);
        await storeAccess.EnsureCanAccessAsync(shift.StoreId, ct);
        if (shift.Status == ShiftStatus.Closed) return (await ReportAsync(shiftId, ct), true);

        if (shift.UserId != me.UserId && !await approvals.HasAsync("Shifts.Approve", ct))
            throw new ForbiddenException("Only the shift's cashier or a manager can close it.");

        var report = await BuildShiftReportAsync(shift, ct);
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == shift.TenantId, ct);

        shift.Status = ShiftStatus.Closed;
        shift.ClosedAt = offline && r.DeviceClosedAt is DateTime dev ? dev : DateTime.UtcNow;
        shift.ClosedBy = me.UserId;
        shift.CountedCash = r.CountedCash;
        shift.ExpectedCash = report.ExpectedCash;
        shift.OverShort = r.CountedCash - report.ExpectedCash;
        shift.RequiresReview = Math.Abs(shift.OverShort ?? 0) > tenant.OverShortAlertAmount;
        if (!string.IsNullOrWhiteSpace(r.Notes)) shift.Notes = string.IsNullOrEmpty(shift.Notes) ? r.Notes : shift.Notes + "\n" + r.Notes;

        var final = report with
        {
            Kind = "Z", To = shift.ClosedAt, CountedCash = shift.CountedCash, OverShort = shift.OverShort
        };
        shift.ZReportJson = JsonSerializer.Serialize(final);
        await db.SaveChangesAsync(ct);
        return (final, false);
    }

    // ------------------------------------------------------------------ reports (SHF-04)
    /// <summary>X-report while open (no expected cash revealed to the cashier), Z-report once closed.</summary>
    public async Task<ShiftReportDto> ReportAsync(Guid shiftId, CancellationToken ct)
    {
        var shift = await db.Shifts.AsNoTracking().Include(s => s.Register).FirstOrDefaultAsync(s => s.Id == shiftId, ct)
                    ?? throw new NotFoundException("Shift", shiftId);
        await storeAccess.EnsureCanAccessAsync(shift.StoreId, ct);

        if (shift.Status == ShiftStatus.Closed && shift.ZReportJson is not null)
            return JsonSerializer.Deserialize<ShiftReportDto>(shift.ZReportJson)!;

        var report = await BuildShiftReportAsync(shift, ct);
        var canSeeExpected = await approvals.HasAsync("Shifts.Approve", ct);
        return canSeeExpected ? report : report with { ExpectedCash = null };
    }

    /// <summary>Store end-of-day: all sales and returns of a calendar day in the tenant's time zone.</summary>
    public async Task<ShiftReportDto> StoreDayReportAsync(Guid storeId, DateOnly date, CancellationToken ct)
    {
        await storeAccess.EnsureCanAccessAsync(storeId, ct);
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == me.TenantId, ct);
        var tz = FindZone(tenant.TimeZone);
        var fromLocal = date.ToDateTime(TimeOnly.MinValue);
        var from = TimeZoneInfo.ConvertTimeToUtc(fromLocal, tz);
        var to = TimeZoneInfo.ConvertTimeToUtc(fromLocal.AddDays(1), tz);

        var sales = db.Sales.Where(s => s.StoreId == storeId && s.CompletedAt >= from && s.CompletedAt < to);
        var returns = db.SaleReturns.Where(x => x.StoreId == storeId && x.Date >= from && x.Date < to && !x.IsVoid);
        var shiftIds = await db.Shifts.Where(s => s.StoreId == storeId && s.OpenedAt >= from && s.OpenedAt < to).Select(s => s.Id).ToListAsync(ct);
        var floats = await db.Shifts.Where(s => shiftIds.Contains(s.Id)).SumAsync(s => s.OpeningFloat, ct);
        var cash = db.CashMovements.Where(m => shiftIds.Contains(m.ShiftId));
        var receipts = db.CustomerLedger.Where(l => l.ShiftId != null && shiftIds.Contains(l.ShiftId.Value));

        var counted = await db.Shifts.Where(s => shiftIds.Contains(s.Id) && s.Status == ShiftStatus.Closed).SumAsync(s => s.CountedCash ?? 0, ct);
        var report = await BuildReportAsync("Day", null, storeId, null, null, from, to, floats, sales, returns, cash, receipts, ct);
        var allClosed = shiftIds.Count > 0 && !await db.Shifts.AnyAsync(s => shiftIds.Contains(s.Id) && s.Status == ShiftStatus.Open, ct);
        return allClosed ? report with { CountedCash = counted, OverShort = counted - report.ExpectedCash } : report;
    }

    private Task<ShiftReportDto> BuildShiftReportAsync(Shift shift, CancellationToken ct)
        => BuildReportAsync(shift.Status == ShiftStatus.Open ? "X" : "Z", shift.Id, shift.StoreId, shift.Register.Name, shift.UserName,
            shift.OpenedAt, shift.ClosedAt, shift.OpeningFloat,
            db.Sales.Where(s => s.ShiftId == shift.Id),
            db.SaleReturns.Where(x => x.ShiftId == shift.Id && !x.IsVoid),
            db.CashMovements.Where(m => m.ShiftId == shift.Id),
            db.CustomerLedger.Where(l => l.ShiftId == shift.Id),
            ct);

    private async Task<ShiftReportDto> BuildReportAsync(
        string kind, Guid? shiftId, Guid storeId, string? registerName, string? userName, DateTime from, DateTime? to, decimal openingFloat,
        IQueryable<Sale> sales, IQueryable<SaleReturn> returns, IQueryable<CashMovement> cash, IQueryable<CustomerLedgerEntry> ledger,
        CancellationToken ct)
    {
        var done = sales.Where(s => Counted.Contains(s.Status));
        var totals = await done.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(), Gross = g.Sum(s => s.Subtotal), Disc = g.Sum(s => s.LineDiscountTotal + s.BillDiscount),
            Tax = g.Sum(s => s.TaxTotal), Rounding = g.Sum(s => s.Rounding), Net = g.Sum(s => s.Total), Cost = g.Sum(s => s.CostTotal)
        }).FirstOrDefaultAsync(ct);

        var voids = await sales.Where(s => s.Status == SaleStatus.Voided).GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Total = g.Sum(s => s.Total) }).FirstOrDefaultAsync(ct);

        var doneIds = done.Select(s => s.Id);
        var payments = await db.SalePayments.Where(p => doneIds.Contains(p.SaleId)).GroupBy(p => p.Method)
            .Select(g => new MethodTotalDto(g.Key, g.Count(), g.Sum(p => p.Amount))).ToListAsync(ct);

        var refunds = await returns.GroupBy(x => x.RefundPaymentMethod)
            .Select(g => new MethodTotalDto(g.Key, g.Count(), g.Sum(x => x.RefundTotal))).ToListAsync(ct);

        var items = db.SaleLines.Where(l => doneIds.Contains(l.SaleId));
        var itemsSold = await items.SumAsync(l => (decimal?)l.Quantity, ct) ?? 0;
        var top = await items.GroupBy(l => new { l.Sku, l.Name })
            .Select(g => new TopItemDto(g.Key.Sku, g.Key.Name, g.Sum(l => l.Quantity), g.Sum(l => l.NetTotal)))
            .OrderByDescending(t => t.Amount).Take(10).ToListAsync(ct);

        var cashGroups = await cash.GroupBy(m => m.Type).Select(g => new { g.Key, Sum = g.Sum(m => m.Amount) }).ToListAsync(ct);
        decimal CashOf(CashMovementType t) => cashGroups.FirstOrDefault(c => c.Key == t)?.Sum ?? 0;

        var creditCash = await ledger.Where(l => l.Type == LedgerEntryType.PaymentReceived && l.PaymentMethod == PaymentMethod.Cash)
            .SumAsync(l => (decimal?)l.Credit, ct) ?? 0;

        var cashSales = payments.FirstOrDefault(p => p.Method == PaymentMethod.Cash)?.Amount ?? 0;
        var cashRefunds = refunds.FirstOrDefault(p => p.Method == PaymentMethod.Cash)?.Amount ?? 0;
        var expected = openingFloat + cashSales + creditCash + CashOf(CashMovementType.CashIn)
                       - CashOf(CashMovementType.CashOut) - CashOf(CashMovementType.BankDrop) - cashRefunds;

        var count = totals?.Count ?? 0;
        var net = totals?.Net ?? 0;
        return new ShiftReportDto(kind, shiftId, storeId, registerName, userName, from, to, openingFloat,
            count, totals?.Gross ?? 0, totals?.Disc ?? 0, totals?.Tax ?? 0, totals?.Rounding ?? 0, net, totals?.Cost ?? 0,
            refunds.Sum(r => r.Count), refunds.Sum(r => r.Amount), voids?.Count ?? 0, voids?.Total ?? 0,
            itemsSold, count > 0 ? Math.Round(net / count, 2) : 0,
            payments.OrderBy(p => p.Method).ToList(), refunds.OrderBy(p => p.Method).ToList(),
            creditCash, CashOf(CashMovementType.CashIn), CashOf(CashMovementType.CashOut), CashOf(CashMovementType.BankDrop),
            expected, null, null, top);
    }

    private static CashMovementDto ToDto(CashMovement m) => new(m.Id, m.Type, m.Amount, m.Reason, m.Date, m.UserId, m.ApprovedBy);

    internal static TimeZoneInfo FindZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception) { return TimeZoneInfo.Utc; }
    }
}
