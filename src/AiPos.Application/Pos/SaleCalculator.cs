using AiPos.Domain.Enums;

namespace AiPos.Application.Pos;

public sealed record CalcLine(
    int LineNo, Guid VariantId, Guid ProductId, Guid? CategoryId, string Sku, string Name,
    decimal Quantity, decimal BasePrice, decimal UnitPrice, decimal DiscountPercent, decimal DiscountAmount,
    decimal TaxRate, decimal UnitCost);

public sealed record PromotionRule(
    Guid Id, string Name, PromotionType Type, decimal Value, decimal BuyQuantity, decimal GetQuantity,
    Guid? CategoryId, IReadOnlySet<Guid> VariantIds, decimal MinSubtotal, int Priority);

public sealed record CouponRule(Guid Id, string Code, DiscountType Type, decimal Value, decimal MinSubtotal, decimal? MaxDiscount);

public sealed record CalcLineResult(
    CalcLine Line, decimal Gross, decimal ManualDiscount, decimal PromotionDiscount, PromotionRule? Promotion,
    decimal BillDiscountShare, decimal TaxAmount, decimal NetTotal);

public sealed record CalcResult(
    IReadOnlyList<CalcLineResult> Lines,
    decimal Subtotal, decimal LineDiscountTotal, decimal BillDiscount, decimal CouponDiscount,
    decimal TaxTotal, decimal Rounding, decimal Total, decimal CostTotal,
    IReadOnlyList<string> AppliedPromotions, IReadOnlyList<string> Warnings);

/// <summary>
/// Pure, deterministic bill calculation: line discounts → best promotion per line → bill discount, bill promotion
/// and coupon (allocated to lines by value) → tax (inclusive or exclusive) → cash rounding.
/// Same code runs for preview, completion and offline sync, so totals always match.
/// </summary>
public static class SaleCalculator
{
    public static CalcResult Calculate(
        IReadOnlyList<CalcLine> lines,
        IReadOnlyList<PromotionRule> promotions,
        decimal billDiscountPercent,
        decimal billDiscountAmount,
        CouponRule? coupon,
        bool pricesIncludeTax,
        decimal roundingStep)
    {
        var warnings = new List<string>();
        var applied = new List<string>();

        var gross = lines.Select(l => R(l.UnitPrice * l.Quantity)).ToList();
        var cartGross = gross.Sum();

        // 1. Manual line discounts
        var manual = new List<decimal>();
        for (var i = 0; i < lines.Count; i++)
        {
            var d = R(gross[i] * lines[i].DiscountPercent / 100m) + lines[i].DiscountAmount;
            manual.Add(Math.Min(d, gross[i]));
        }

        // 2. Best line promotion per line
        var promoDiscount = new decimal[lines.Count];
        var promoUsed = new PromotionRule?[lines.Count];
        var linePromos = promotions.Where(p => p.Type is PromotionType.PercentOff or PromotionType.BuyXGetYFree && cartGross >= p.MinSubtotal).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var remaining = gross[i] - manual[i];
            foreach (var p in linePromos.Where(p => Matches(p, line)))
            {
                var d = p.Type switch
                {
                    PromotionType.PercentOff => R(remaining * p.Value / 100m),
                    PromotionType.BuyXGetYFree when p.BuyQuantity > 0 && p.GetQuantity > 0 =>
                        R(Math.Floor(line.Quantity / (p.BuyQuantity + p.GetQuantity)) * p.GetQuantity * line.UnitPrice),
                    _ => 0m
                };
                d = Math.Min(d, remaining);
                if (d > promoDiscount[i] || (d == promoDiscount[i] && d > 0 && p.Priority > (promoUsed[i]?.Priority ?? int.MinValue)))
                {
                    promoDiscount[i] = d;
                    promoUsed[i] = p;
                }
            }
            if (promoUsed[i] is { } used && !applied.Contains(used.Name)) applied.Add(used.Name);
        }

        var afterLine = lines.Select((_, i) => gross[i] - manual[i] - promoDiscount[i]).ToList();
        var billBase = afterLine.Sum();

        // 3. Bill-level discounts
        var billDiscount = R(billBase * billDiscountPercent / 100m) + billDiscountAmount;

        var billPromo = promotions.Where(p => p.Type == PromotionType.AmountOffBill && billBase >= p.MinSubtotal)
            .OrderByDescending(p => p.Value).ThenByDescending(p => p.Priority).FirstOrDefault();
        if (billPromo is not null)
        {
            billDiscount += billPromo.Value;
            applied.Add(billPromo.Name);
        }

        decimal couponDiscount = 0;
        if (coupon is not null)
        {
            if (billBase < coupon.MinSubtotal)
                warnings.Add($"Coupon {coupon.Code} needs a minimum bill of {coupon.MinSubtotal:N0}.");
            else
            {
                couponDiscount = coupon.Type == DiscountType.Percent ? R(billBase * coupon.Value / 100m) : coupon.Value;
                if (coupon.MaxDiscount is decimal max) couponDiscount = Math.Min(couponDiscount, max);
            }
        }

        billDiscount = Math.Min(billDiscount + couponDiscount, billBase);
        couponDiscount = Math.Min(couponDiscount, billDiscount);

        // 4. Allocate bill discount to lines by value (last line takes the remainder)
        var share = new decimal[lines.Count];
        if (billDiscount > 0 && billBase > 0)
        {
            decimal allocated = 0;
            var lastIndex = afterLine.FindLastIndex(a => a > 0);
            for (var i = 0; i < lines.Count; i++)
            {
                if (afterLine[i] <= 0) continue;
                share[i] = i == lastIndex ? billDiscount - allocated : R(billDiscount * afterLine[i] / billBase);
                allocated += share[i];
            }
        }

        // 5. Tax and net per line
        var results = new List<CalcLineResult>();
        for (var i = 0; i < lines.Count; i++)
        {
            var amount = afterLine[i] - share[i];
            var rate = lines[i].TaxRate;
            decimal tax, net;
            if (pricesIncludeTax)
            {
                tax = rate > 0 ? R(amount * rate / (100m + rate)) : 0;
                net = amount;
            }
            else
            {
                tax = R(amount * rate / 100m);
                net = amount + tax;
            }
            results.Add(new CalcLineResult(lines[i], gross[i], manual[i], promoDiscount[i], promoUsed[i], share[i], tax, net));
        }

        // 6. Cash rounding
        var beforeRounding = results.Sum(r => r.NetTotal);
        var total = roundingStep > 0
            ? Math.Round(beforeRounding / roundingStep, MidpointRounding.AwayFromZero) * roundingStep
            : beforeRounding;

        return new CalcResult(
            results,
            Subtotal: cartGross,
            LineDiscountTotal: manual.Sum() + promoDiscount.Sum(),
            BillDiscount: billDiscount,
            CouponDiscount: couponDiscount,
            TaxTotal: results.Sum(r => r.TaxAmount),
            Rounding: total - beforeRounding,
            Total: total,
            CostTotal: R(lines.Sum(l => l.UnitCost * l.Quantity)),
            applied,
            warnings);
    }

    private static bool Matches(PromotionRule p, CalcLine line)
    {
        if (p.VariantIds.Count > 0) return p.VariantIds.Contains(line.VariantId);
        if (p.CategoryId is Guid cat) return line.CategoryId == cat;
        return true;
    }

    public static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}
