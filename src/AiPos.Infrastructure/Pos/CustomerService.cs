using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Pos;

/// <summary>Customers, credit (udhaar) ledger, store credit and loyalty (CUS-01..06).</summary>
public sealed class CustomerService(AppDbContext db, ICurrentUser me, ICustomFieldService fields, ApprovalService approvals, PosAtomic atomic)
{
    public static string NormalizePhone(string phone)
    {
        var digits = new string(phone.Where(c => char.IsDigit(c) || c == '+').ToArray());
        // 0300xxxxxxx and +92300xxxxxxx are the same number.
        if (digits.StartsWith("+92", StringComparison.Ordinal)) digits = "0" + digits[3..];
        else if (digits.StartsWith("92", StringComparison.Ordinal) && digits.Length == 12) digits = "0" + digits[2..];
        return digits;
    }

    public async Task<PagedResult<CustomerDto>> SearchAsync(string? search, string? group, bool? withBalance, bool? isActive,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.Customers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            var phone = NormalizePhone(s);
            q = q.Where(c => c.Name.Contains(s) || (c.Code != null && c.Code == s) || (phone.Length >= 4 && c.Phone != null && c.Phone.Contains(phone)));
        }
        if (!string.IsNullOrWhiteSpace(group)) q = q.Where(c => c.CustomerGroup == group);
        if (withBalance == true) q = q.Where(c => c.Balance > 0);
        if (isActive is bool a) q = q.Where(c => c.IsActive == a);

        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(c => c.Name).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var reader = await fields.GetReaderAsync(CustomFieldEntity.Customer, ct);
        return new PagedResult<CustomerDto>(rows.Select(c => ToDto(c, reader)).ToList(), page, pageSize, total);
    }

    public async Task<CustomerDto> GetAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Customer", id);
        return ToDto(c, await fields.GetReaderAsync(CustomFieldEntity.Customer, ct));
    }

    public async Task<CustomerDto?> FindByPhoneAsync(string phone, CancellationToken ct)
    {
        var p = NormalizePhone(phone);
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Phone == p, ct);
        return c is null ? null : ToDto(c, await fields.GetReaderAsync(CustomFieldEntity.Customer, ct));
    }

    public async Task<CustomerDto> CreateAsync(SaveCustomerRequest r, CancellationToken ct)
    {
        var c = new Customer();
        await ApplyAsync(c, r, true, ct);
        db.Customers.Add(c);
        await db.SaveChangesAsync(ct);
        return await GetAsync(c.Id, ct);
    }

    public async Task<CustomerDto> UpdateAsync(Guid id, SaveCustomerRequest r, CancellationToken ct)
    {
        var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Customer", id);
        if (r.CreditLimit != c.CreditLimit && !await approvals.HasAsync("Customers.Approve", ct))
            throw new ForbiddenException("Changing a credit limit needs Customers.Approve.");
        await ApplyAsync(c, r, false, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Phone-only quick add at the register; returns the existing customer when the phone is known (CUS-02).</summary>
    public async Task<(CustomerDto Customer, bool Existing)> QuickAddAsync(QuickAddCustomerRequest r, CancellationToken ct)
    {
        var phone = NormalizePhone(r.Phone);
        if (phone.Length < 7) throw new BadRequestException("Enter a valid phone number.");
        if (r.Id is Guid id && await db.Customers.AnyAsync(c => c.Id == id, ct)) return (await GetAsync(id, ct), true);

        var existing = await FindByPhoneAsync(phone, ct);
        if (existing is not null) return (existing, true);

        var c = new Customer { Id = r.Id ?? Guid.NewGuid(), Phone = phone, Name = string.IsNullOrWhiteSpace(r.Name) ? phone : r.Name.Trim() };
        db.Customers.Add(c);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(c.Id, ct), false);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Customer", id);
        if (c.Balance != 0 || c.StoreCredit != 0) throw new BadRequestException("Settle the customer's balance and store credit first.");
        db.Customers.Remove(c);
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ ledger (CUS-03)
    public async Task<PagedResult<LedgerEntryDto>> LedgerAsync(Guid customerId, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var q = db.CustomerLedger.AsNoTracking().Where(l => l.CustomerId == customerId);
        if (from is DateTime f) q = q.Where(l => l.Date >= f);
        if (to is DateTime t) q = q.Where(l => l.Date <= t);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(l => l.Date).ThenByDescending(l => l.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(l => new LedgerEntryDto(l.Id, l.Date, l.Type, l.Debit, l.Credit, l.BalanceAfter, l.ReferenceType, l.ReferenceId,
                l.ReferenceNumber, l.PaymentMethod, l.Notes, l.DueDate))
            .ToListAsync(ct);
        return new PagedResult<LedgerEntryDto>(rows, page, pageSize, total);
    }

    /// <summary>Customer pays off (part of) their udhaar. Cash at a register counts in that shift's expected cash.</summary>
    public async Task<LedgerEntryDto> ReceivePaymentAsync(Guid customerId, ReceivePaymentRequest r, CancellationToken ct)
    {
        if (r.Method is PaymentMethod.OnCredit or PaymentMethod.Loyalty or PaymentMethod.StoreCredit)
            throw new BadRequestException($"{r.Method} cannot be used to pay a balance.");
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == customerId, ct) ?? throw new NotFoundException("Customer", customerId);

        if (r.ShiftId is Guid sid && !await db.Shifts.AnyAsync(s => s.Id == sid && s.Status == ShiftStatus.Open, ct))
            throw new BadRequestException("The shift is not open.");

        CustomerLedgerEntry entry = null!;
        await atomic.RunInTransactionAsync(async () =>
        {
            var balance = await atomic.AdjustCustomerBalanceAsync(c.Id, -r.Amount, ct);
            entry = new CustomerLedgerEntry
            {
                TenantId = c.TenantId, CustomerId = c.Id, Date = DateTime.UtcNow, Type = LedgerEntryType.PaymentReceived,
                Credit = r.Amount, BalanceAfter = balance, PaymentMethod = r.Method, ReferenceNumber = r.Reference,
                Notes = r.Notes, ShiftId = r.ShiftId
            };
            db.CustomerLedger.Add(entry);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

        return ToLedgerDto(entry);
    }

    /// <summary>Manual correction or opening balance (positive = customer owes more). Needs Customers.Approve.</summary>
    public async Task<LedgerEntryDto> AdjustAsync(Guid customerId, LedgerAdjustmentRequest r, CancellationToken ct)
    {
        if (r.Amount == 0) throw new BadRequestException("Amount cannot be zero.");
        if (!await approvals.HasAsync("Customers.Approve", ct)) throw new ForbiddenException("Balance adjustments need Customers.Approve.");
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == customerId, ct) ?? throw new NotFoundException("Customer", customerId);

        CustomerLedgerEntry entry = null!;
        await atomic.RunInTransactionAsync(async () =>
        {
            var balance = await atomic.AdjustCustomerBalanceAsync(c.Id, r.Amount, ct);
            entry = new CustomerLedgerEntry
            {
                TenantId = c.TenantId, CustomerId = c.Id, Date = DateTime.UtcNow,
                Type = r.IsOpeningBalance ? LedgerEntryType.OpeningBalance : LedgerEntryType.Adjustment,
                Debit = r.Amount > 0 ? r.Amount : 0, Credit = r.Amount < 0 ? -r.Amount : 0, BalanceAfter = balance, Notes = r.Notes
            };
            db.CustomerLedger.Add(entry);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return ToLedgerDto(entry);
    }

    // ------------------------------------------------------------------ history (CUS-05)
    public async Task<CustomerStatsDto> StatsAsync(Guid customerId, CancellationToken ct)
    {
        SaleStatus[] counted = [SaleStatus.Completed, SaleStatus.PartiallyReturned, SaleStatus.Returned];
        var sales = db.Sales.Where(s => s.CustomerId == customerId && counted.Contains(s.Status));
        var agg = await sales.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(), Spent = g.Sum(s => s.Total - s.ReturnedTotal), Returned = g.Sum(s => s.ReturnedTotal),
            First = g.Min(s => s.CompletedAt), Last = g.Max(s => s.CompletedAt)
        }).FirstOrDefaultAsync(ct);

        var ids = sales.Select(s => s.Id);
        var top = await db.SaleLines.Where(l => ids.Contains(l.SaleId)).GroupBy(l => new { l.Sku, l.Name })
            .Select(g => new TopItemDto(g.Key.Sku, g.Key.Name, g.Sum(l => l.Quantity - l.ReturnedQuantity), g.Sum(l => l.NetTotal)))
            .OrderByDescending(t => t.Quantity).Take(10).ToListAsync(ct);

        var count = agg?.Count ?? 0;
        var spent = agg?.Spent ?? 0;
        return new CustomerStatsDto(customerId, count, spent, count > 0 ? Math.Round(spent / count, 2) : 0, agg?.Returned ?? 0,
            agg?.First, agg?.Last, top);
    }

    public async Task<IReadOnlyList<LoyaltyTransactionDto>> LoyaltyHistoryAsync(Guid customerId, CancellationToken ct)
        => await db.LoyaltyTransactions.AsNoTracking().Where(l => l.CustomerId == customerId).OrderByDescending(l => l.CreatedAt).Take(500)
            .Select(l => new LoyaltyTransactionDto(l.Id, l.CreatedAt, l.Type, l.Points, l.SaleId, l.ExpiresAt, l.Notes)).ToListAsync(ct);

    /// <summary>Customers who owe money, largest first (for reminders, CUS-03).</summary>
    public async Task<IReadOnlyList<CustomerDto>> DebtorsAsync(decimal minBalance, CancellationToken ct)
    {
        var rows = await db.Customers.AsNoTracking().Where(c => c.Balance >= minBalance && c.Balance > 0).OrderByDescending(c => c.Balance).Take(500).ToListAsync(ct);
        var reader = await fields.GetReaderAsync(CustomFieldEntity.Customer, ct);
        return rows.Select(c => ToDto(c, reader)).ToList();
    }

    // ------------------------------------------------------------------ helpers
    private async Task ApplyAsync(Customer c, SaveCustomerRequest r, bool isNew, CancellationToken ct)
    {
        var phone = string.IsNullOrWhiteSpace(r.Phone) ? null : NormalizePhone(r.Phone);
        if (phone is not null && await db.Customers.AnyAsync(x => x.Phone == phone && x.Id != c.Id, ct))
            throw new ConflictException($"Another customer already uses {phone}.");
        var code = string.IsNullOrWhiteSpace(r.Code) ? null : r.Code.Trim().ToUpperInvariant();
        if (code is not null && await db.Customers.AnyAsync(x => x.Code == code && x.Id != c.Id, ct))
            throw new ConflictException($"Customer code {code} already exists.");

        c.Code = code;
        c.Name = r.Name.Trim();
        c.Phone = phone;
        c.Email = r.Email;
        c.Address = r.Address;
        c.City = r.City;
        c.Tags = r.Tags;
        c.CustomerGroup = string.IsNullOrWhiteSpace(r.CustomerGroup) ? null : r.CustomerGroup.Trim();
        c.CreditLimit = r.CreditLimit;
        c.IsTaxExempt = r.IsTaxExempt;
        c.IsActive = r.IsActive;
        c.Notes = r.Notes;
        c.CustomFields = await fields.ValidateAndMergeAsync(CustomFieldEntity.Customer, c.Id, isNew, r.CustomFields, c.CustomFields,
            new Dictionary<string, object?> { ["name"] = c.Name, ["phone"] = c.Phone, ["customerGroup"] = c.CustomerGroup, ["city"] = c.City, ["isActive"] = c.IsActive },
            ct: ct);
    }

    public static CustomerDto ToDto(Customer c, ICustomFieldReader reader) => new(
        c.Id, c.Code, c.Name, c.Phone, c.Email, c.Address, c.City, c.Tags, c.CustomerGroup, c.CreditLimit, c.Balance, c.StoreCredit,
        c.LoyaltyPoints, c.IsTaxExempt, c.IsActive, c.Notes, c.LastPurchaseAt, reader.Read(c.CustomFields));

    private static LedgerEntryDto ToLedgerDto(CustomerLedgerEntry l) => new(l.Id, l.Date, l.Type, l.Debit, l.Credit, l.BalanceAfter,
        l.ReferenceType, l.ReferenceId, l.ReferenceNumber, l.PaymentMethod, l.Notes, l.DueDate);
}
