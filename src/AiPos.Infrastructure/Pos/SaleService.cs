using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Application.Pos;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Pos;

/// <summary>Register sales: calculate, hold/recall, complete, void (POS-01..10, PAY-01..06).</summary>
public sealed class SaleService(
    AppDbContext db,
    ICurrentUser me,
    IStoreAccess storeAccess,
    IPricingService pricing,
    ICustomFieldService fields,
    ApprovalService approvals,
    PosAtomic atomic,
    Workflows.WorkflowEngine workflows)
{
    private const decimal Cent = 0.005m;

    /// <summary>Everything worked out for a request before anything is saved.</summary>
    private sealed class Draft
    {
        public required Tenant Tenant { get; init; }
        public required Register Register { get; init; }
        public required string StoreCode { get; init; }
        public Shift? Shift { get; init; }
        public Customer? Customer { get; init; }
        public LoyaltyProgram? Loyalty { get; init; }
        public Coupon? Coupon { get; init; }
        public required CalcResult Calc { get; init; }
        public required List<VariantInfo> Variants { get; init; }
        public List<string> ApprovalReasons { get; } = [];
        public List<string> Warnings { get; } = [];
        public decimal MaxManualDiscountPercent { get; set; }
        public bool NeedsPriceOverride { get; set; }
    }

    private sealed record VariantInfo(Guid Id, Guid ProductId, Guid? CategoryId, string Sku, string Name, decimal SalePrice,
        decimal CostPrice, decimal TaxRate, bool TrackStock, bool IsActive, bool TrackBatches);

    // ------------------------------------------------------------------ calculate (no save)
    public async Task<SaleCalculationDto> CalculateAsync(SaleRequest r, CancellationToken ct)
    {
        var d = await BuildDraftAsync(r, offline: false, requireShift: false, ct);
        var stock = await StockOnHandAsync(d.Register.StoreId, d.Variants.Select(v => v.Id), ct);
        var lines = d.Calc.Lines.Select(l => ToCalcLineDto(l, stock.GetValueOrDefault(l.Line.VariantId))).ToList();
        var (earn, maxRedeem) = LoyaltyPreview(d);
        var warnings = d.Warnings.Concat(d.Calc.Warnings).ToList();
        foreach (var l in d.Calc.Lines.Where(l => stock.TryGetValue(l.Line.VariantId, out var q) && q < l.Line.Quantity))
            warnings.Add($"Low stock for {l.Line.Sku}: {stock[l.Line.VariantId]:0.###} on hand.");

        return new SaleCalculationDto(lines, d.Calc.Subtotal, d.Calc.LineDiscountTotal, d.Calc.BillDiscount, d.Calc.CouponDiscount,
            d.Calc.TaxTotal, d.Calc.Rounding, d.Calc.Total, earn, maxRedeem,
            d.ApprovalReasons.Count > 0, d.ApprovalReasons, warnings, d.Calc.AppliedPromotions);
    }

    // ------------------------------------------------------------------ hold / recall (POS-06)
    public async Task<SaleDto> HoldAsync(SaleRequest r, CancellationToken ct)
    {
        var id = r.Id ?? Guid.NewGuid();
        var existing = await db.Sales.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (existing is not null && existing.Status != SaleStatus.Held)
            throw new ConflictException("This sale is already completed.");

        var d = await BuildDraftAsync(r, offline: false, requireShift: false, ct);
        var sale = NewSaleEntity(id, r, d, SaleStatus.Held);
        await AttachCustomFieldsAsync(sale, r, d, isNew: existing is null, ct);

        await atomic.RunInTransactionAsync(async () =>
        {
            if (existing is not null) await DeleteSaleRowsAsync(id, ct);
            db.Sales.Add(sale);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<IReadOnlyList<SaleListItemDto>> HeldAsync(Guid registerId, CancellationToken ct)
        => await ListItems(db.Sales.Where(s => s.RegisterId == registerId && s.Status == SaleStatus.Held).OrderByDescending(s => s.CreatedAt), ct);

    public async Task DeleteHeldAsync(Guid id, CancellationToken ct)
    {
        var sale = await db.Sales.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Sale", id);
        if (sale.Status != SaleStatus.Held) throw new BadRequestException("Only held sales can be discarded. Use void or return.");
        await atomic.RunInTransactionAsync(async () => { await DeleteSaleRowsAsync(id, ct); return true; }, ct);
    }

    // ------------------------------------------------------------------ complete
    /// <summary>Completes a sale. Idempotent by Id: re-sending a completed sale returns it unchanged.</summary>
    public async Task<(SaleDto Sale, bool Duplicate)> CompleteAsync(SaleRequest r, bool offline, CancellationToken ct)
    {
        var id = r.Id ?? Guid.NewGuid();
        var existing = await db.Sales.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (existing is not null && existing.Status != SaleStatus.Held)
            return (await GetAsync(id, ct), true);

        if (r.Payments is not { Count: > 0 }) throw new BadRequestException("Add at least one payment.");

        var d = await BuildDraftAsync(r, offline, requireShift: true, ct);
        var total = d.Calc.Total;

        // ---- payments (PAY-01..03)
        var payments = r.Payments.Select(p => p with { Amount = SaleCalculator.R(p.Amount) }).ToList();
        decimal loyaltyPoints = 0, loyaltyAmount = 0, creditAmount = 0, storeCreditAmount = 0;

        foreach (var p in payments)
        {
            switch (p.Method)
            {
                case PaymentMethod.Loyalty:
                    if (d.Loyalty is not { IsEnabled: true }) throw new BadRequestException("Loyalty program is not enabled.");
                    if (d.Customer is null) throw new BadRequestException("Select a customer to redeem points.");
                    if (d.Loyalty.PointValue <= 0) throw new BadRequestException("Loyalty point value is not set.");
                    var points = p.LoyaltyPoints ?? Math.Ceiling(p.Amount / d.Loyalty.PointValue);
                    if (points < d.Loyalty.MinRedeemPoints) throw new BadRequestException($"Minimum {d.Loyalty.MinRedeemPoints:0} points to redeem.");
                    loyaltyPoints += points;
                    loyaltyAmount += p.Amount;
                    break;
                case PaymentMethod.OnCredit:
                    if (d.Customer is null) throw new BadRequestException("Select a customer for a credit (udhaar) sale.");
                    creditAmount += p.Amount;
                    break;
                case PaymentMethod.StoreCredit:
                    if (d.Customer is null) throw new BadRequestException("Select a customer to use store credit.");
                    storeCreditAmount += p.Amount;
                    break;
                case PaymentMethod.GiftCard:
                    d.Warnings.Add("Gift card balances are not tracked yet; reference recorded only.");
                    break;
            }
        }

        if (loyaltyAmount > 0)
        {
            var maxByPercent = SaleCalculator.R(total * d.Loyalty!.MaxRedeemPercent / 100m);
            if (loyaltyAmount > maxByPercent) throw new BadRequestException($"Points can pay at most {maxByPercent:N2} of this bill.");
            if (loyaltyAmount > SaleCalculator.R(loyaltyPoints * d.Loyalty.PointValue) + Cent)
                throw new BadRequestException("Loyalty amount is more than the points are worth.");
        }

        var paid = payments.Sum(p => p.Amount);
        if (paid < total - Cent) throw new BadRequestException($"Payment is short by {total - paid:N2}.");

        var overpay = SaleCalculator.R(paid - total);
        var cashTotal = payments.Where(p => p.Method == PaymentMethod.Cash).Sum(p => p.Amount);
        if (overpay > Cent && overpay > cashTotal + Cent)
            throw new BadRequestException("Only cash payments can be more than the bill (change).");

        // ---- credit limit (pre-check; re-checked atomically below)
        if (creditAmount > 0 && d.Customer!.Balance + creditAmount > d.Customer.CreditLimit)
            d.ApprovalReasons.Add($"Credit limit {d.Customer.CreditLimit:N0} exceeded (balance would be {d.Customer.Balance + creditAmount:N0}).");
        if (storeCreditAmount > d.Customer?.StoreCredit + Cent)
            throw new BadRequestException($"Customer has only {d.Customer!.StoreCredit:N2} store credit.");

        // ---- approvals (one manager PIN covers all reasons)
        var approvalRecords = new List<ApprovalRecord>();
        if (d.ApprovalReasons.Count > 0)
        {
            var needed = new List<string> { "Sales.Approve" };
            if (d.NeedsPriceOverride) needed.Add(Perms.SalesPriceOverride);
            var reason = string.Join(" ", d.ApprovalReasons);
            var approver = await approvals.VerifyAsync(r.Approval, needed,
                limits => limits.MaxDiscountPercent >= d.MaxManualDiscountPercent, reason, ct);
            approvalRecords.AddRange(d.ApprovalReasons.Select(x => new ApprovalRecord(x, approver.UserId, approver.UserName, DateTime.UtcNow)));
        }
        var creditApproved = approvalRecords.Any(a => a.Reason.StartsWith("Credit limit", StringComparison.Ordinal));

        // ---- workflow rules that can stop the sale ("Completing" trigger, e.g. large sale without customer)
        var ruleContext = new Dictionary<string, object?>
        {
            ["total"] = total, ["subtotal"] = d.Calc.Subtotal, ["discountTotal"] = d.Calc.LineDiscountTotal + d.Calc.BillDiscount,
            ["customerId"] = d.Customer?.Id.ToString(), ["customerName"] = d.Customer?.Name, ["customerBalance"] = d.Customer?.Balance,
            ["creditAmount"] = creditAmount, ["itemCount"] = r.Lines.Count, ["storeId"] = d.Register.StoreId.ToString(),
            ["storeName"] = d.Register.Store.Name, ["paymentMethods"] = string.Join(",", payments.Select(p => p.Method).Distinct()),
            ["couponCode"] = d.Coupon?.Code, ["userName"] = me.UserName
        };
        if (!offline)
        {
            var blocks = await workflows.CheckBlockingAsync("Sale", ruleContext, ct);
            if (blocks.Count > 0) throw new BadRequestException(string.Join(" ", blocks));
        }

        // ---- build entities
        var sale = NewSaleEntity(id, r, d, SaleStatus.Completed);
        sale.IsOffline = offline;
        sale.CompletedAt = offline && r.DeviceCreatedAt is DateTime dev ? dev : DateTime.UtcNow;
        sale.ApprovalsJson = approvalRecords.Count > 0 ? JsonSerializer.Serialize(approvalRecords) : null;
        sale.LoyaltyRedeemed = loyaltyPoints;

        var remainingChange = overpay > Cent ? overpay : 0;
        foreach (var p in payments.AsEnumerable().Reverse())
        {
            var applied = p.Amount;
            decimal change = 0;
            if (p.Method == PaymentMethod.Cash && remainingChange > 0)
            {
                change = Math.Min(remainingChange, p.Amount);
                applied -= change;
                remainingChange -= change;
            }
            sale.Payments.Add(new SalePayment
            {
                SaleId = id, Method = p.Method, Amount = applied, Tendered = p.Tendered ?? p.Amount, Change = change,
                Reference = p.Reference, LoyaltyPoints = p.Method == PaymentMethod.Loyalty ? p.LoyaltyPoints ?? Math.Ceiling(p.Amount / d.Loyalty!.PointValue) : null,
                Date = sale.CompletedAt.Value
            });
        }
        sale.PaidTotal = sale.Payments.Sum(p => p.Amount);
        sale.ChangeDue = overpay > Cent ? overpay : 0;

        // Points earned on what was paid with money (not with points or store credit).
        if (d.Loyalty is { IsEnabled: true } && d.Customer is not null)
            sale.LoyaltyEarned = Math.Max(0, Math.Floor((total - loyaltyAmount - storeCreditAmount) / d.Loyalty.SpendPerPoint));

        await AttachCustomFieldsAsync(sale, r, d, isNew: existing is null, ct);

        var tenantId = d.Tenant.Id;
        await atomic.RunInTransactionAsync(async () =>
        {
            if (existing is not null) await DeleteSaleRowsAsync(id, ct);

            sale.Number = await atomic.NextNumberAsync(tenantId, d.Register.StoreId, d.StoreCode, DocumentType.Sale, ct);

            if (d.Coupon is not null && !await atomic.UseCouponAsync(d.Coupon.Id, ct))
                throw new BadRequestException($"Coupon {d.Coupon.Code} has reached its usage limit.");

            // Stock (POS lines are in base units)
            foreach (var line in sale.Lines.Where(l => l.TrackStock))
            {
                var after = await atomic.MoveStockAsync(tenantId, sale.StoreId, line.VariantId, -line.Quantity, StockMovementType.Sale,
                    line.UnitCost, nameof(Sale), sale.Id, sale.Number, null, ct);
                if (after < 0)
                {
                    if (!d.Tenant.AllowNegativeStock && !offline)
                        throw new BadRequestException($"Not enough stock for {line.Sku} ({after + line.Quantity:0.###} on hand).");
                    sale.StockWarning = true;
                }
                if (d.Variants.First(v => v.Id == line.VariantId).TrackBatches)
                    await atomic.ConsumeFefoAsync(sale.StoreId, line.VariantId, line.Quantity, ct);
            }

            if (d.Customer is Customer c)
            {
                if (creditAmount > 0)
                {
                    var balance = await atomic.AdjustCustomerBalanceAsync(c.Id, creditAmount, ct);
                    if (balance > c.CreditLimit && !creditApproved && !offline)
                        throw new ForbiddenException($"Credit limit {c.CreditLimit:N0} exceeded. Manager approval required.");
                    db.CustomerLedger.Add(Ledger(tenantId, c.Id, LedgerEntryType.CreditSale, creditAmount, 0, balance, sale, PaymentMethod.OnCredit, null));
                }
                if (storeCreditAmount > 0)
                {
                    var left = await atomic.AdjustStoreCreditAsync(c.Id, -storeCreditAmount, ct);
                    if (left < -Cent) throw new BadRequestException("Not enough store credit.");
                    db.CustomerLedger.Add(Ledger(tenantId, c.Id, LedgerEntryType.StoreCreditUsed, storeCreditAmount, 0, left, sale, PaymentMethod.StoreCredit,
                        "Store credit used (balance shown is store credit)"));
                }
                if (loyaltyPoints > 0)
                {
                    var left = await atomic.AdjustLoyaltyPointsAsync(c.Id, -loyaltyPoints, ct);
                    if (left < 0) throw new BadRequestException("Customer does not have enough points.");
                    db.LoyaltyTransactions.Add(new LoyaltyTransaction { TenantId = tenantId, CustomerId = c.Id, Type = LoyaltyTransactionType.Redeem, Points = -loyaltyPoints, SaleId = sale.Id });
                }
                if (sale.LoyaltyEarned > 0)
                {
                    await atomic.AdjustLoyaltyPointsAsync(c.Id, sale.LoyaltyEarned, ct);
                    db.LoyaltyTransactions.Add(new LoyaltyTransaction
                    {
                        TenantId = tenantId, CustomerId = c.Id, Type = LoyaltyTransactionType.Earn, Points = sale.LoyaltyEarned, SaleId = sale.Id,
                        ExpiresAt = d.Loyalty?.ExpiryDays is int days ? DateTime.UtcNow.AddDays(days) : null
                    });
                }
                await atomic.TouchCustomerAsync(c.Id, sale.CompletedAt!.Value, ct);
            }

            db.Sales.Add(sale);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

        ruleContext["number"] = sale.Number;
        ruleContext["loyaltyEarned"] = sale.LoyaltyEarned;
        await workflows.TriggerSafelyAsync("Sale", WorkflowTrigger.Completed, sale.Id, sale.Number, ruleContext, ct);
        return (await GetAsync(id, ct), false);
    }

    // ------------------------------------------------------------------ void (RET-05)
    public async Task<SaleDto> VoidAsync(Guid id, VoidSaleRequest r, CancellationToken ct)
    {
        var sale = await db.Sales.Include(s => s.Lines).Include(s => s.Payments).FirstOrDefaultAsync(s => s.Id == id, ct)
                   ?? throw new NotFoundException("Sale", id);
        if (sale.Status != SaleStatus.Completed) throw new BadRequestException($"A {sale.Status} sale cannot be voided.");
        if (sale.ReturnedTotal > 0) throw new BadRequestException("Items were already returned; use a return instead.");

        var shiftOpen = sale.ShiftId is Guid sid && await db.Shifts.AnyAsync(s => s.Id == sid && s.Status == ShiftStatus.Open, ct);
        if (!shiftOpen) throw new BadRequestException("Only sales from the current open shift can be voided. Use a return.");

        Approver? approver = null;
        if (!await approvals.HasAsync(Perms.SalesVoid, ct))
            approver = await approvals.VerifyAsync(r.Approval, [Perms.SalesVoid], _ => true, $"Void sale {sale.Number}: {r.Reason}", ct);

        var tenantId = sale.TenantId;
        await atomic.RunInTransactionAsync(async () =>
        {
            foreach (var line in sale.Lines.Where(l => l.TrackStock))
                await atomic.MoveStockAsync(tenantId, sale.StoreId, line.VariantId, line.Quantity, StockMovementType.SaleVoid,
                    line.UnitCost, nameof(Sale), sale.Id, sale.Number, "Void", ct);

            if (sale.CouponId is Guid couponId) await atomic.ReleaseCouponAsync(couponId, ct);

            if (sale.CustomerId is Guid cid)
            {
                var credit = sale.Payments.Where(p => p.Method == PaymentMethod.OnCredit).Sum(p => p.Amount);
                if (credit > 0)
                {
                    var balance = await atomic.AdjustCustomerBalanceAsync(cid, -credit, ct);
                    db.CustomerLedger.Add(Ledger(tenantId, cid, LedgerEntryType.Adjustment, 0, credit, balance, sale, null, $"Void of {sale.Number}"));
                }
                var storeCredit = sale.Payments.Where(p => p.Method == PaymentMethod.StoreCredit).Sum(p => p.Amount);
                if (storeCredit > 0)
                {
                    var left = await atomic.AdjustStoreCreditAsync(cid, storeCredit, ct);
                    db.CustomerLedger.Add(Ledger(tenantId, cid, LedgerEntryType.StoreCreditIssued, 0, storeCredit, left, sale, PaymentMethod.StoreCredit, $"Void of {sale.Number}"));
                }
                var pointsDelta = sale.LoyaltyRedeemed - sale.LoyaltyEarned;
                if (pointsDelta != 0)
                {
                    await atomic.AdjustLoyaltyPointsAsync(cid, pointsDelta, ct);
                    db.LoyaltyTransactions.Add(new LoyaltyTransaction { TenantId = tenantId, CustomerId = cid, Type = LoyaltyTransactionType.Reverse, Points = pointsDelta, SaleId = sale.Id, Notes = "Void" });
                }
            }

            sale.Status = SaleStatus.Voided;
            sale.VoidedAt = DateTime.UtcNow;
            sale.VoidedBy = approver?.UserId ?? me.UserId;
            sale.VoidReason = r.Reason;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ read
    public async Task<SaleDto> GetAsync(Guid id, CancellationToken ct)
    {
        var s = await db.Sales.AsNoTracking().Include(x => x.Customer).Include(x => x.Lines).Include(x => x.Payments)
                    .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Sale", id);
        var reader = await fields.GetReaderAsync(CustomFieldEntity.Sale, ct);
        return new SaleDto(s.Id, s.Number, s.ClientNumber, s.Status, s.StoreId, s.RegisterId, s.ShiftId, s.CashierName,
            s.CustomerId, s.Customer?.Name, s.Subtotal, s.LineDiscountTotal, s.BillDiscount, s.TaxTotal, s.Rounding, s.Total,
            s.PaidTotal, s.ChangeDue, s.CouponCode, s.LoyaltyEarned, s.LoyaltyRedeemed, s.ReturnedTotal, s.Notes, s.CreatedAt, s.CompletedAt,
            s.Lines.OrderBy(l => l.LineNo).Select(l => new SaleLineDto(l.Id, l.LineNo, l.ProductId, l.VariantId, l.Sku, l.Name, l.Quantity,
                l.UnitPrice, l.DiscountAmount, l.PromotionDiscount, l.BillDiscountShare, l.TaxRate, l.TaxAmount, l.NetTotal,
                l.ReturnedQuantity, l.Note)).ToList(),
            s.Payments.Select(p => new SalePaymentDto(p.Method, p.Amount, p.Tendered, p.Change, p.Reference)).ToList(),
            reader.Read(s.CustomFields));
    }

    public async Task<PagedResult<SaleListItemDto>> SearchAsync(Guid? storeId, Guid? registerId, Guid? shiftId, Guid? customerId,
        SaleStatus? status, DateTime? from, DateTime? to, string? number, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.Sales.AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(s => allowed.Contains(s.StoreId));
        if (storeId is Guid st) q = q.Where(s => s.StoreId == st);
        if (registerId is Guid rg) q = q.Where(s => s.RegisterId == rg);
        if (shiftId is Guid sh) q = q.Where(s => s.ShiftId == sh);
        if (customerId is Guid cu) q = q.Where(s => s.CustomerId == cu);
        if (status is SaleStatus ss) q = q.Where(s => s.Status == ss);
        else q = q.Where(s => s.Status != SaleStatus.Held);
        if (from is DateTime f) q = q.Where(s => s.CompletedAt >= f);
        if (to is DateTime t) q = q.Where(s => s.CompletedAt <= t);
        if (!string.IsNullOrWhiteSpace(number)) q = q.Where(s => s.Number!.Contains(number) || s.ClientNumber!.Contains(number));

        var total = await q.CountAsync(ct);
        var items = await ListItems(q.OrderByDescending(s => s.CompletedAt ?? s.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize), ct);
        return new PagedResult<SaleListItemDto>(items, page, pageSize, total);
    }

    private static Task<List<SaleListItemDto>> ListItems(IQueryable<Sale> q, CancellationToken ct)
        => q.AsNoTracking().Select(s => new SaleListItemDto(s.Id, s.Number, s.Status, s.CreatedAt, s.CompletedAt,
            s.Customer != null ? s.Customer.Name : null, s.CashierName, s.Lines.Count(), s.Total, s.PaidTotal, s.ReturnedTotal)).ToListAsync(ct);

    // ------------------------------------------------------------------ draft building
    private async Task<Draft> BuildDraftAsync(SaleRequest r, bool offline, bool requireShift, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == me.TenantId, ct);
        var register = await db.Registers.AsNoTracking().Include(x => x.Store).FirstOrDefaultAsync(x => x.Id == r.RegisterId, ct)
                       ?? throw new NotFoundException("Register", r.RegisterId);
        if (!register.IsActive && !offline) throw new BadRequestException("This register is disabled.");
        await storeAccess.EnsureCanAccessAsync(register.StoreId, ct);

        Shift? shift = null;
        if (r.ShiftId is Guid sid)
        {
            shift = await db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid && s.RegisterId == register.Id, ct)
                    ?? throw new NotFoundException("Shift", sid);
            if (shift.Status != ShiftStatus.Open && !offline) throw new BadRequestException("This shift is closed. Open a new shift.");
        }
        else
        {
            shift = await db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.RegisterId == register.Id && s.Status == ShiftStatus.Open, ct);
        }
        if (requireShift && shift is null) throw new BadRequestException("Open a shift on this register first.");

        Customer? customer = null;
        if (r.CustomerId is Guid cid)
        {
            customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw new NotFoundException("Customer", cid);
            if (!customer.IsActive && !offline) throw new BadRequestException("This customer is inactive.");
        }

        // ---- variants and prices
        var ids = r.Lines.Select(l => l.VariantId).Distinct().ToList();
        var variants = await db.ProductVariants.AsNoTracking().Where(v => ids.Contains(v.Id))
            .Select(v => new VariantInfo(v.Id, v.ProductId, v.Product.CategoryId, v.Sku,
                v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name,
                v.SalePrice, v.CostPrice, v.Product.TaxGroup == null ? 0 : v.Product.TaxGroup.RatePercent,
                v.Product.TrackStock && v.Product.Type != ProductType.Service, v.IsActive && v.Product.IsActive, v.Product.TrackBatches))
            .ToListAsync(ct);
        foreach (var missing in ids.Where(i => variants.All(v => v.Id != i)))
            throw new NotFoundException("Product variant", missing);

        var when = offline && r.DeviceCreatedAt is DateTime dev ? dev : DateTime.UtcNow;
        var canOverride = await approvals.HasAsync(Perms.SalesPriceOverride, ct);
        var canDiscount = await approvals.HasAsync(Perms.SalesDiscount, ct);
        var limits = await approvals.GetMyLimitsAsync(ct);

        var calcLines = new List<CalcLine>();
        var reasons = new List<string>();
        var warnings = new List<string>();
        decimal maxManualPct = 0;
        var needsOverride = false;

        for (var i = 0; i < r.Lines.Count; i++)
        {
            var input = r.Lines[i];
            var v = variants.First(x => x.Id == input.VariantId);
            if (!v.IsActive)
            {
                if (!offline) throw new BadRequestException($"{v.Sku} is inactive and cannot be sold.");
                warnings.Add($"{v.Sku} was inactive when synced.");
            }

            var resolved = await pricing.ResolveAsync(v.Id, register.StoreId, customer?.CustomerGroup, when, ct);
            var unitPrice = resolved.Price;
            if (input.UnitPrice is decimal overridePrice && Math.Abs(overridePrice - resolved.Price) > Cent)
            {
                if (string.IsNullOrWhiteSpace(input.OverrideReason))
                    throw new BadRequestException($"Give a reason for changing the price of {v.Sku}.");
                if (!canOverride)
                {
                    reasons.Add($"Price of {v.Sku} changed from {resolved.Price:N2} to {overridePrice:N2}.");
                    needsOverride = true;
                }
                unitPrice = overridePrice;
            }

            var gross = unitPrice * input.Quantity;
            if (input.DiscountPercent > 0 || input.DiscountAmount > 0)
            {
                var pct = gross > 0 ? (gross * input.DiscountPercent / 100m + input.DiscountAmount) / gross * 100m : 0;
                maxManualPct = Math.Max(maxManualPct, pct);
                if (!canDiscount || pct > limits.MaxDiscountPercent + 0.001m)
                    reasons.Add($"Discount {pct:0.#}% on {v.Sku} is above your limit of {(canDiscount ? limits.MaxDiscountPercent : 0):0.#}%.");
            }

            calcLines.Add(new CalcLine(i + 1, v.Id, v.ProductId, v.CategoryId, v.Sku, v.Name, input.Quantity,
                resolved.Price, unitPrice, input.DiscountPercent, input.DiscountAmount,
                customer?.IsTaxExempt == true ? 0 : v.TaxRate, v.CostPrice));
        }

        // ---- coupon
        Coupon? coupon = null;
        CouponRule? couponRule = null;
        if (!string.IsNullOrWhiteSpace(r.CouponCode))
        {
            var code = r.CouponCode.Trim().ToUpperInvariant();
            coupon = await db.Coupons.AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, ct)
                     ?? throw new BadRequestException($"Coupon {code} not found.");
            if (!coupon.IsActive || (coupon.ValidFrom is DateTime vf && when < vf) || (coupon.ValidTo is DateTime vt && when > vt))
                throw new BadRequestException($"Coupon {code} is not valid now.");
            if (coupon.UsageLimit is int limit && coupon.UsedCount >= limit)
                throw new BadRequestException($"Coupon {code} has been fully used.");
            couponRule = new CouponRule(coupon.Id, coupon.Code, coupon.DiscountType, coupon.Value, coupon.MinSubtotal, coupon.MaxDiscount);
        }

        var promotions = await ActivePromotionsAsync(register.StoreId, when, ct);
        var calc = SaleCalculator.Calculate(calcLines, promotions, r.BillDiscountPercent, r.BillDiscountAmount, couponRule,
            tenant.PricesIncludeTax, tenant.CashRoundingStep);

        // Bill-level manual discount counts toward the discount limit too.
        if (r.BillDiscountPercent > 0 || r.BillDiscountAmount > 0)
        {
            var baseAmount = calc.Subtotal - calc.LineDiscountTotal;
            var pct = baseAmount > 0 ? (baseAmount * r.BillDiscountPercent / 100m + r.BillDiscountAmount) / baseAmount * 100m : 0;
            maxManualPct = Math.Max(maxManualPct, pct);
            if (!canDiscount || pct > limits.MaxDiscountPercent + 0.001m)
                reasons.Add($"Bill discount {pct:0.#}% is above your limit of {(canDiscount ? limits.MaxDiscountPercent : 0):0.#}%.");
        }

        var loyalty = await db.LoyaltyPrograms.AsNoTracking().FirstOrDefaultAsync(ct);
        var draft = new Draft
        {
            Tenant = tenant, Register = register, StoreCode = register.Store.Code, Shift = shift, Customer = customer,
            Loyalty = loyalty, Coupon = coupon, Calc = calc, Variants = variants,
            MaxManualDiscountPercent = maxManualPct, NeedsPriceOverride = needsOverride
        };
        draft.ApprovalReasons.AddRange(reasons);
        draft.Warnings.AddRange(warnings);
        return draft;
    }

    public async Task<List<PromotionRule>> ActivePromotionsAsync(Guid storeId, DateTime when, CancellationToken ct)
    {
        var list = await db.Promotions.AsNoTracking()
            .Where(p => p.IsActive && (p.StoreId == null || p.StoreId == storeId)
                        && (p.ValidFrom == null || p.ValidFrom <= when) && (p.ValidTo == null || p.ValidTo >= when))
            .ToListAsync(ct);

        var day = when.DayOfWeek.ToString()[..3];
        var time = TimeOnly.FromDateTime(when);
        return list
            .Where(p => string.IsNullOrWhiteSpace(p.DaysOfWeek) || p.DaysOfWeek.Contains(day, StringComparison.OrdinalIgnoreCase))
            .Where(p => p.StartTime is null || p.EndTime is null ||
                        (p.StartTime <= p.EndTime ? time >= p.StartTime && time <= p.EndTime : time >= p.StartTime || time <= p.EndTime))
            .Select(p => new PromotionRule(p.Id, p.Name, p.Type, p.Value, p.BuyQuantity, p.GetQuantity, p.CategoryId,
                (string.IsNullOrWhiteSpace(p.VariantIdsJson) ? [] : JsonSerializer.Deserialize<List<Guid>>(p.VariantIdsJson) ?? []).ToHashSet(),
                p.MinSubtotal, p.Priority))
            .ToList();
    }

    // ------------------------------------------------------------------ helpers
    private Sale NewSaleEntity(Guid id, SaleRequest r, Draft d, SaleStatus status)
    {
        var c = d.Calc;
        var sale = new Sale
        {
            Id = id, TenantId = d.Tenant.Id, StoreId = d.Register.StoreId, RegisterId = d.Register.Id, ShiftId = d.Shift?.Id,
            CashierId = me.UserId!.Value, CashierName = me.UserName ?? "", CustomerId = d.Customer?.Id,
            ClientNumber = r.ClientNumber, Status = status, Subtotal = c.Subtotal, LineDiscountTotal = c.LineDiscountTotal,
            BillDiscount = c.BillDiscount, TaxTotal = c.TaxTotal, Rounding = c.Rounding, Total = c.Total, CostTotal = c.CostTotal,
            CouponCode = d.Coupon?.Code, CouponId = d.Coupon?.Id, Notes = r.Notes, DeviceCreatedAt = r.DeviceCreatedAt
        };
        foreach (var l in c.Lines)
        {
            var input = r.Lines[l.Line.LineNo - 1];
            var v = d.Variants.First(x => x.Id == l.Line.VariantId);
            sale.Lines.Add(new SaleLine
            {
                TenantId = d.Tenant.Id, SaleId = id, LineNo = l.Line.LineNo, ProductId = l.Line.ProductId, VariantId = l.Line.VariantId,
                Sku = l.Line.Sku, Name = l.Line.Name, Quantity = l.Line.Quantity, BasePrice = l.Line.BasePrice, UnitPrice = l.Line.UnitPrice,
                PriceOverridden = Math.Abs(l.Line.UnitPrice - l.Line.BasePrice) > Cent, OverrideReason = input.OverrideReason,
                DiscountPercent = l.Line.DiscountPercent, DiscountAmount = l.ManualDiscount, PromotionDiscount = l.PromotionDiscount,
                PromotionId = l.Promotion?.Id, BillDiscountShare = l.BillDiscountShare, TaxRate = l.Line.TaxRate, TaxAmount = l.TaxAmount,
                NetTotal = l.NetTotal, UnitCost = l.Line.UnitCost, TrackStock = v.TrackStock, Note = input.Note
            });
        }
        return sale;
    }

    private async Task AttachCustomFieldsAsync(Sale sale, SaleRequest r, Draft d, bool isNew, CancellationToken ct)
    {
        sale.CustomFields = await fields.ValidateAndMergeAsync(CustomFieldEntity.Sale, sale.Id, isNew, r.CustomFields, null,
            new Dictionary<string, object?> { ["total"] = sale.Total, ["customerId"] = sale.CustomerId?.ToString(), ["storeId"] = sale.StoreId.ToString() },
            ct: ct);
        foreach (var line in sale.Lines)
        {
            var input = r.Lines[line.LineNo - 1];
            line.CustomFields = await fields.ValidateAndMergeAsync(CustomFieldEntity.SaleLine, line.Id, true, input.CustomFields, null,
                new Dictionary<string, object?> { ["sku"] = line.Sku, ["quantity"] = line.Quantity, ["unitPrice"] = line.UnitPrice },
                $"lines[{line.LineNo - 1}].customFields", ct);
        }
    }

    private async Task DeleteSaleRowsAsync(Guid saleId, CancellationToken ct)
    {
        await db.SalePayments.IgnoreQueryFilters().Where(p => p.SaleId == saleId).ExecuteDeleteAsync(ct);
        await db.SaleLines.IgnoreQueryFilters().Where(l => l.SaleId == saleId).ExecuteDeleteAsync(ct);
        await db.Sales.Where(s => s.Id == saleId && s.Status == SaleStatus.Held).ExecuteDeleteAsync(ct);
    }

    private async Task<Dictionary<Guid, decimal>> StockOnHandAsync(Guid storeId, IEnumerable<Guid> variantIds, CancellationToken ct)
    {
        var ids = variantIds.ToList();
        return await db.StockLevels.AsNoTracking().Where(s => s.StoreId == storeId && ids.Contains(s.VariantId))
            .ToDictionaryAsync(s => s.VariantId, s => s.Quantity, ct);
    }

    private static (decimal Earn, decimal MaxRedeem) LoyaltyPreview(Draft d)
    {
        if (d.Loyalty is not { IsEnabled: true } || d.Customer is null) return (0, 0);
        var earn = Math.Floor(d.Calc.Total / d.Loyalty.SpendPerPoint);
        var maxAmount = d.Calc.Total * d.Loyalty.MaxRedeemPercent / 100m;
        var maxPoints = d.Loyalty.PointValue > 0 ? Math.Floor(Math.Min(d.Customer.LoyaltyPoints, maxAmount / d.Loyalty.PointValue)) : 0;
        return (earn, maxPoints >= d.Loyalty.MinRedeemPoints ? maxPoints : 0);
    }

    private static CalculatedLineDto ToCalcLineDto(CalcLineResult l, decimal? stock) => new(
        l.Line.LineNo, l.Line.VariantId, l.Line.ProductId, l.Line.Sku, l.Line.Name, l.Line.Quantity, l.Line.BasePrice,
        l.Line.UnitPrice, l.ManualDiscount, l.PromotionDiscount, l.Promotion?.Name, l.BillDiscountShare, l.Line.TaxRate,
        l.TaxAmount, l.NetTotal, stock);

    internal static CustomerLedgerEntry Ledger(Guid tenantId, Guid customerId, LedgerEntryType type, decimal debit, decimal credit,
        decimal balanceAfter, Sale sale, PaymentMethod? method, string? notes) => new()
    {
        TenantId = tenantId, CustomerId = customerId, Date = DateTime.UtcNow, Type = type, Debit = debit, Credit = credit,
        BalanceAfter = balanceAfter, ReferenceType = nameof(Sale), ReferenceId = sale.Id, ReferenceNumber = sale.Number,
        PaymentMethod = method, Notes = notes, ShiftId = sale.ShiftId
    };
}
