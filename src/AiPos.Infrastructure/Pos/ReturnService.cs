using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Application.Pos;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Pos;

/// <summary>Returns and exchanges (RET-01..04): partial returns by receipt, no-receipt returns with approval.</summary>
public sealed class ReturnService(
    AppDbContext db,
    ICurrentUser me,
    IStoreAccess storeAccess,
    ApprovalService approvals,
    PosAtomic atomic,
    Workflows.WorkflowEngine workflows)
{
    public async Task<(ReturnDto Return, bool Duplicate)> CreateAsync(ReturnRequest r, bool offline, CancellationToken ct)
    {
        var id = r.Id ?? Guid.NewGuid();
        if (await db.SaleReturns.AnyAsync(x => x.Id == id, ct)) return (await GetAsync(id, ct), true);

        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == me.TenantId, ct);
        var register = await db.Registers.AsNoTracking().Include(x => x.Store).FirstOrDefaultAsync(x => x.Id == r.RegisterId, ct)
                       ?? throw new NotFoundException("Register", r.RegisterId);
        await storeAccess.EnsureCanAccessAsync(register.StoreId, ct);

        var shift = r.ShiftId is Guid sid
            ? await db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid && s.RegisterId == register.Id, ct)
            : await db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.RegisterId == register.Id && s.Status == ShiftStatus.Open, ct);
        if (!offline && shift is not { Status: ShiftStatus.Open })
            throw new BadRequestException("Open a shift on this register first.");

        var reasons = new List<string>();
        var ret = new SaleReturn
        {
            Id = id, TenantId = tenant.Id, StoreId = register.StoreId, RegisterId = register.Id, ShiftId = shift?.Id,
            OriginalSaleId = r.OriginalSaleId, ClientNumber = r.ClientNumber, ProcessedBy = me.UserId!.Value,
            ProcessedByName = me.UserName ?? "", Reason = r.Reason.Trim(), RefundReference = r.RefundReference,
            Date = offline && r.DeviceCreatedAt is DateTime dev ? dev : DateTime.UtcNow, IsOffline = offline
        };

        Sale? sale = null;
        // Applied to the tracked sale only after approval, so a failed PIN check saves nothing from this return.
        var pendingReturned = new Dictionary<Guid, decimal>();
        if (r.OriginalSaleId is Guid saleId)
        {
            // ---- return against a receipt (RET-01)
            sale = await db.Sales.Include(s => s.Lines).Include(s => s.Payments).FirstOrDefaultAsync(s => s.Id == saleId, ct)
                   ?? throw new NotFoundException("Sale", saleId);
            if (sale.Status is not (SaleStatus.Completed or SaleStatus.PartiallyReturned))
                throw new BadRequestException($"A {sale.Status} sale cannot be returned.");
            if (tenant.ReturnDaysLimit > 0 && sale.CompletedAt is DateTime done && done.AddDays(tenant.ReturnDaysLimit) < ret.Date)
                reasons.Add($"Sale is older than {tenant.ReturnDaysLimit} days.");

            ret.CustomerId = r.CustomerId ?? sale.CustomerId;
            foreach (var input in r.Lines)
            {
                var line = sale.Lines.FirstOrDefault(l => l.Id == input.SaleLineId)
                           ?? throw new BadRequestException("Each returned line must reference a line of the original sale.");
                var left = line.Quantity - line.ReturnedQuantity - pendingReturned.GetValueOrDefault(line.Id);
                if (input.Quantity > left + 0.0001m)
                    throw new BadRequestException($"{line.Sku}: only {left:0.###} left to return.");

                // Refund what the customer actually paid per unit (after every discount, incl. tax).
                var lineTotal = SaleCalculator.R(line.NetTotal / line.Quantity * input.Quantity);
                ret.Lines.Add(new SaleReturnLine
                {
                    TenantId = tenant.Id, ReturnId = id, SaleLineId = line.Id, ProductId = line.ProductId, VariantId = line.VariantId,
                    Sku = line.Sku, Name = line.Name, Quantity = input.Quantity, UnitRefund = SaleCalculator.R(line.NetTotal / line.Quantity),
                    TaxAmount = SaleCalculator.R(line.TaxAmount / line.Quantity * input.Quantity), LineTotal = lineTotal,
                    UnitCost = line.UnitCost, Disposition = input.Disposition
                });
                pendingReturned[line.Id] = pendingReturned.GetValueOrDefault(line.Id) + input.Quantity;
            }
        }
        else
        {
            // ---- return without a receipt (RET-03) always needs a manager
            reasons.Add("Return without a receipt.");
            ret.CustomerId = r.CustomerId;
            var ids = r.Lines.Select(l => l.VariantId ?? throw new BadRequestException("Choose the item being returned.")).Distinct().ToList();
            var variants = await db.ProductVariants.AsNoTracking().Where(v => ids.Contains(v.Id))
                .Select(v => new { v.Id, v.ProductId, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name, v.SalePrice, v.CostPrice,
                    Rate = v.Product.TaxGroup == null ? 0 : v.Product.TaxGroup.RatePercent })
                .ToListAsync(ct);
            foreach (var input in r.Lines)
            {
                var v = variants.FirstOrDefault(x => x.Id == input.VariantId) ?? throw new NotFoundException("Product variant", input.VariantId!);
                var unit = input.UnitPrice ?? v.SalePrice;
                var total = SaleCalculator.R(unit * input.Quantity);
                var tax = tenant.PricesIncludeTax ? SaleCalculator.R(total * v.Rate / (100 + v.Rate)) : SaleCalculator.R(total * v.Rate / 100);
                if (!tenant.PricesIncludeTax) total += tax;
                ret.Lines.Add(new SaleReturnLine
                {
                    TenantId = tenant.Id, ReturnId = id, ProductId = v.ProductId, VariantId = v.Id, Sku = v.Sku, Name = v.Name,
                    Quantity = input.Quantity, UnitRefund = SaleCalculator.R(total / input.Quantity), TaxAmount = tax, LineTotal = total,
                    UnitCost = v.CostPrice, Disposition = input.Disposition
                });
            }
        }

        ret.RefundTotal = ret.Lines.Sum(l => l.LineTotal);
        ret.TaxTotal = ret.Lines.Sum(l => l.TaxAmount);

        // ---- refund method
        (ret.RefundMethod, ret.RefundPaymentMethod) = ResolveRefundMethod(r.RefundMethod, sale);
        if (ret.RefundPaymentMethod is PaymentMethod.StoreCredit or PaymentMethod.OnCredit && ret.CustomerId is null)
            throw new BadRequestException("Select a customer for a store-credit or account refund.");

        // ---- limits (RBAC-04)
        var canRefund = await approvals.HasAsync(Perms.SalesRefund, ct);
        var limits = await approvals.GetMyLimitsAsync(ct);
        if (!canRefund || (limits.MaxRefundAmount is decimal max && ret.RefundTotal > max))
            reasons.Add($"Refund of {ret.RefundTotal:N2} is above your limit.");

        if (reasons.Count > 0)
        {
            var approver = await approvals.VerifyAsync(r.Approval, ["Returns.Approve", Perms.SalesRefund],
                l => l.MaxRefundAmount is null || l.MaxRefundAmount >= ret.RefundTotal, string.Join(" ", reasons), ct);
            ret.ApprovedBy = approver.UserId;
        }

        // Changes to the tracked sale are made once, outside the (retryable) transaction body.
        if (sale is not null)
        {
            foreach (var line in sale.Lines) line.ReturnedQuantity += pendingReturned.GetValueOrDefault(line.Id);
            sale.ReturnedTotal += ret.RefundTotal;
            sale.Status = sale.Lines.All(l => l.ReturnedQuantity >= l.Quantity) ? SaleStatus.Returned : SaleStatus.PartiallyReturned;
        }

        var tenantId = tenant.Id;
        await atomic.RunInTransactionAsync(async () =>
        {
            ret.Number = await atomic.NextNumberAsync(tenantId, register.StoreId, register.Store.Code, DocumentType.Return, ct);

            // Stock: sellable items go back on the shelf; damaged/quarantine are logged in and straight out.
            foreach (var line in ret.Lines)
            {
                await atomic.MoveStockAsync(tenantId, ret.StoreId, line.VariantId, line.Quantity, StockMovementType.Return,
                    line.UnitCost, nameof(SaleReturn), id, ret.Number, line.Disposition.ToString(), ct);
                if (line.Disposition != ReturnDisposition.Sellable)
                    await atomic.MoveStockAsync(tenantId, ret.StoreId, line.VariantId, -line.Quantity, StockMovementType.Damage,
                        line.UnitCost, nameof(SaleReturn), id, ret.Number, line.Disposition.ToString(), ct);
            }

            if (ret.CustomerId is Guid cid)
            {
                if (ret.RefundPaymentMethod == PaymentMethod.StoreCredit)
                {
                    var left = await atomic.AdjustStoreCreditAsync(cid, ret.RefundTotal, ct);
                    db.CustomerLedger.Add(Ledger(tenantId, cid, LedgerEntryType.StoreCreditIssued, 0, ret.RefundTotal, left, ret, "Store credit issued (balance shown is store credit)"));
                }
                else if (ret.RefundPaymentMethod == PaymentMethod.OnCredit)
                {
                    var balance = await atomic.AdjustCustomerBalanceAsync(cid, -ret.RefundTotal, ct);
                    db.CustomerLedger.Add(Ledger(tenantId, cid, LedgerEntryType.Return, 0, ret.RefundTotal, balance, ret, null));
                }

                // Take back points earned on the returned part.
                if (sale is { LoyaltyEarned: > 0, Total: > 0 })
                {
                    var points = Math.Floor(sale.LoyaltyEarned * ret.RefundTotal / sale.Total);
                    if (points > 0)
                    {
                        await atomic.AdjustLoyaltyPointsAsync(cid, -points, ct);
                        ret.LoyaltyReversed = points;
                        db.LoyaltyTransactions.Add(new LoyaltyTransaction { TenantId = tenantId, CustomerId = cid, Type = LoyaltyTransactionType.Reverse, Points = -points, SaleId = sale.Id, ReturnId = id, Notes = "Return" });
                    }
                }
            }

            db.SaleReturns.Add(ret);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

        await workflows.TriggerSafelyAsync("Return", WorkflowTrigger.Created, ret.Id, ret.Number, new Dictionary<string, object?>
        {
            ["number"] = ret.Number, ["refundTotal"] = ret.RefundTotal, ["reason"] = ret.Reason, ["refundMethod"] = ret.RefundPaymentMethod.ToString(),
            ["originalSaleNumber"] = sale?.Number, ["withoutReceipt"] = sale is null, ["storeName"] = register.Store.Name,
            ["customerId"] = ret.CustomerId?.ToString(), ["userName"] = me.UserName, ["approved"] = ret.ApprovedBy is not null
        }, ct);
        return (await GetAsync(id, ct), false);
    }

    public async Task<ReturnDto> GetAsync(Guid id, CancellationToken ct)
    {
        var r = await db.SaleReturns.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("Return", id);
        var saleNumber = r.OriginalSaleId is Guid sid ? await db.Sales.Where(s => s.Id == sid).Select(s => s.Number).FirstOrDefaultAsync(ct) : null;
        return new ReturnDto(r.Id, r.Number, r.OriginalSaleId, saleNumber, r.CustomerId, r.Reason, r.RefundMethod, r.RefundPaymentMethod,
            r.TaxTotal, r.RefundTotal, r.LoyaltyReversed, r.Date, r.ProcessedByName, r.IsVoid,
            r.Lines.Select(l => new ReturnLineDto(l.VariantId, l.Sku, l.Name, l.Quantity, l.UnitRefund, l.TaxAmount, l.LineTotal, l.Disposition)).ToList());
    }

    public async Task<PagedResult<ReturnDto>> SearchAsync(Guid? storeId, Guid? shiftId, Guid? saleId, DateTime? from, DateTime? to,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.SaleReturns.AsNoTracking().Include(x => x.Lines).AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(x => allowed.Contains(x.StoreId));
        if (storeId is Guid st) q = q.Where(x => x.StoreId == st);
        if (shiftId is Guid sh) q = q.Where(x => x.ShiftId == sh);
        if (saleId is Guid sa) q = q.Where(x => x.OriginalSaleId == sa);
        if (from is DateTime f) q = q.Where(x => x.Date >= f);
        if (to is DateTime t) q = q.Where(x => x.Date <= t);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(x => x.Date).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<ReturnDto>(rows.Select(r => new ReturnDto(r.Id, r.Number, r.OriginalSaleId, null, r.CustomerId, r.Reason,
            r.RefundMethod, r.RefundPaymentMethod, r.TaxTotal, r.RefundTotal, r.LoyaltyReversed, r.Date, r.ProcessedByName, r.IsVoid,
            r.Lines.Select(l => new ReturnLineDto(l.VariantId, l.Sku, l.Name, l.Quantity, l.UnitRefund, l.TaxAmount, l.LineTotal, l.Disposition)).ToList())).ToList(),
            page, pageSize, total);
    }

    /// <summary>"Original" refunds to the tender that paid most of the sale (points → store credit).</summary>
    private static (RefundMethod, PaymentMethod) ResolveRefundMethod(RefundMethod requested, Sale? sale)
    {
        if (requested != RefundMethod.Original)
            return (requested, requested switch
            {
                RefundMethod.Cash => PaymentMethod.Cash,
                RefundMethod.Card => PaymentMethod.Card,
                RefundMethod.MobileWallet => PaymentMethod.MobileWallet,
                RefundMethod.StoreCredit => PaymentMethod.StoreCredit,
                RefundMethod.OnCredit => PaymentMethod.OnCredit,
                _ => PaymentMethod.Cash
            });

        var main = sale?.Payments.OrderByDescending(p => p.Amount).Select(p => (PaymentMethod?)p.Method).FirstOrDefault();
        return main switch
        {
            PaymentMethod.Card => (RefundMethod.Original, PaymentMethod.Card),
            PaymentMethod.MobileWallet => (RefundMethod.Original, PaymentMethod.MobileWallet),
            PaymentMethod.BankTransfer => (RefundMethod.Original, PaymentMethod.BankTransfer),
            PaymentMethod.OnCredit => (RefundMethod.Original, PaymentMethod.OnCredit),
            PaymentMethod.StoreCredit or PaymentMethod.Loyalty or PaymentMethod.GiftCard => (RefundMethod.Original, PaymentMethod.StoreCredit),
            _ => (RefundMethod.Original, PaymentMethod.Cash)
        };
    }

    private static CustomerLedgerEntry Ledger(Guid tenantId, Guid customerId, LedgerEntryType type, decimal debit, decimal credit,
        decimal balanceAfter, SaleReturn ret, string? notes) => new()
    {
        TenantId = tenantId, CustomerId = customerId, Date = DateTime.UtcNow, Type = type, Debit = debit, Credit = credit,
        BalanceAfter = balanceAfter, ReferenceType = nameof(SaleReturn), ReferenceId = ret.Id, ReferenceNumber = ret.Number,
        PaymentMethod = ret.RefundPaymentMethod, Notes = notes, ShiftId = ret.ShiftId
    };
}
