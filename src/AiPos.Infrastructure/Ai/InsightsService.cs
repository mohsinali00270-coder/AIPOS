using System.Globalization;
using System.Text;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Reporting;
using AiPos.Infrastructure.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Ai;

/// <summary>
/// Proactive insights (7.5): daily briefing, anomalies (voids, discounts, cash shortages, sales drops), margin leaks,
/// basket analysis with POS upsell, RFM customer segments and price suggestions. Statistics run in code; the AI only
/// writes the briefing narrative, so everything still works without an AI key.
/// </summary>
public sealed class InsightsService(
    AppDbContext db,
    ICurrentUser me,
    ReportEngine engine,
    AiGateway ai,
    NotificationService notifications,
    IPermissionService permissions,
    IStoreAccess storeAccess,
    IMemoryCache cache,
    ILogger<InsightsService> log)
{
    private static readonly SaleStatus[] Sold = [SaleStatus.Completed, SaleStatus.PartiallyReturned, SaleStatus.Returned];
    private static readonly string[] AlertRoles = [DefaultRoles.Owner, DefaultRoles.StoreManager];

    // ================================================================== list / dismiss
    public async Task<IReadOnlyList<InsightDto>> ListAsync(InsightType? type, bool includeDismissed, int days, CancellationToken ct)
    {
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var since = ReportEngine.LocalToday(offset).AddDays(-Math.Clamp(days, 1, 365));
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        var q = db.Insights.AsNoTracking().Where(i => i.Date >= since);
        if (type is not null) q = q.Where(i => i.Type == type);
        if (!includeDismissed) q = q.Where(i => !i.IsDismissed);
        if (allowed is not null) q = q.Where(i => i.StoreId == null || allowed.Contains(i.StoreId.Value));
        return await q.OrderByDescending(i => i.Date).ThenByDescending(i => i.Severity).ThenByDescending(i => i.CreatedAt).Take(200)
            .Select(i => new InsightDto(i.Id, i.Type, i.Severity, i.Title, i.Body, i.StoreId, i.Entity, i.RecordId, i.Link, i.Date, i.IsDismissed, i.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task DismissAsync(Guid id, bool dismissed, CancellationToken ct)
    {
        var i = await db.Insights.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Insight", id);
        i.IsDismissed = dismissed;
        await db.SaveChangesAsync(ct);
    }

    // ================================================================== daily briefing
    public async Task<BriefingDto> BriefingAsync(DateOnly? date, bool useAi, bool save, CancellationToken ct)
    {
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var day = date ?? ReportEngine.LocalToday(offset).AddDays(-1);
        var canCost = await HasAsync(Perms.ProductsViewCost, ct);

        QuerySpec Spec(List<string> m, List<string>? d, DateOnly f, DateOnly t, int limit = 100, List<SortSpec>? sort = null)
            => new("sales", m, d, null, null, new TimeRangeSpec(null, f, t), null, sort, limit, null);

        var measures = new List<string> { "netSales", "transactions", "averageBasket" };
        if (canCost) measures.Add("profit");
        var totals = (await engine.RunAsync(Spec(measures, null, day, day), "Day", ct)).Totals;
        var netSales = ReportEngine.ToDecimal(totals["netSales"]) ?? 0;
        var bills = (int)(ReportEngine.ToDecimal(totals["transactions"]) ?? 0);
        var avg = ReportEngine.ToDecimal(totals["averageBasket"]) ?? 0;
        decimal? profit = canCost ? ReportEngine.ToDecimal(totals["profit"]) ?? 0 : null;

        // "Usual" = average of the same weekday over the previous 4 weeks
        var history = await engine.RunAsync(Spec(["netSales"], ["date"], day.AddDays(-28), day.AddDays(-7)), "History", ct);
        var sameDays = history.Rows.Where(r => DateOnly.TryParse(Convert.ToString(r[0], CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, out var d) && d.DayOfWeek == day.DayOfWeek)
            .Select(r => ReportEngine.ToDecimal(r[1]) ?? 0).ToList();
        var usual = sameDays.Count == 0 ? 0 : Math.Round(sameDays.Average(), 2);
        decimal? change = usual == 0 ? null : Math.Round((netSales - usual) / usual * 100, 1);

        var top = await engine.RunAsync(Spec(["quantity", "netSales"], ["sku", "item"], day, day, 5, [new SortSpec("netSales", true)]), "Top", ct);
        var topItems = top.Rows.Select(r => new TopMoverDto(Convert.ToString(r[0]) ?? "", Convert.ToString(r[1]) ?? "",
            ReportEngine.ToDecimal(r[2]) ?? 0, ReportEngine.ToDecimal(r[3]) ?? 0)).ToList();

        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        var levels = db.StockLevels.AsNoTracking();
        if (allowed is not null) levels = levels.Where(l => allowed.Contains(l.StoreId));
        var low = await levels.CountAsync(l => l.ReorderLevel > 0 && l.Quantity <= l.ReorderLevel, ct);
        var week = day.AddDays(8);
        var batches = db.StockBatches.AsNoTracking().Where(b => b.Quantity > 0 && b.ExpiryDate != null && b.ExpiryDate <= week);
        if (allowed is not null) batches = batches.Where(b => allowed.Contains(b.StoreId));
        var expiring = await batches.CountAsync(ct);
        var anomalies = await db.Insights.CountAsync(i => !i.IsDismissed && i.Date >= day.AddDays(-1) && i.Type != InsightType.Briefing, ct);
        var approvals = await db.ApprovalRequests.CountAsync(a => a.Status == ApprovalStatus.Pending, ct);
        var receivables = await db.Customers.Where(c => c.Balance > 0).SumAsync(c => c.Balance, ct);

        var facts = new StringBuilder();
        facts.Append($"{day:dddd dd MMM}: sales {Money(netSales)} from {bills} bills (average {Money(avg)}).");
        if (change is not null) facts.Append($" That is {Math.Abs(change.Value)}% {(change >= 0 ? "above" : "below")} a usual {day.DayOfWeek} ({Money(usual)}).");
        if (profit is not null) facts.Append($" Gross profit {Money(profit.Value)}.");
        if (topItems.Count > 0) facts.Append($" Best seller: {topItems[0].Name} ({Money(topItems[0].NetSales)}).");
        if (low > 0) facts.Append($" {low} items are at or below reorder level.");
        if (expiring > 0) facts.Append($" {expiring} batches expire within 7 days.");
        if (anomalies > 0) facts.Append($" {anomalies} alerts need a look.");
        if (approvals > 0) facts.Append($" {approvals} approvals are waiting.");
        if (receivables > 0) facts.Append($" Customers owe {Money(receivables)} in total.");

        var narrative = facts.ToString();
        var byAi = false;
        if (useAi && await ai.IsAvailableAsync(ct))
        {
            try
            {
                var language = await db.Tenants.Where(t => t.Id == me.TenantId).Select(t => t.DefaultLanguage).FirstOrDefaultAsync(ct);
                var reply = await ai.CompleteAsync("briefing",
                    "You write a shop owner's morning briefing. 3-5 short sentences, friendly and practical: what happened, what stands out, " +
                    "and what to do today. Use only the facts given, keep all numbers exact. No markdown. " +
                    (language == "ur" ? "Write in simple Urdu (Urdu script)." : "Write in simple English."),
                    [new AiMessage("user", narrative)], json: false, maxTokens: 300, ct);
                if (!string.IsNullOrWhiteSpace(reply.Text)) { narrative = reply.Text.Trim(); byAi = true; }
            }
            catch (BadRequestException ex) { log.LogInformation("Briefing narrative skipped: {Reason}", ex.Message); }
        }

        var dto = new BriefingDto(day, netSales, bills, avg, usual, change, topItems, low, expiring, anomalies, approvals, receivables, profit, narrative, byAi);
        if (save)
        {
            await UpsertAsync(InsightType.Briefing, InsightSeverity.Info, $"briefing:{day:yyyy-MM-dd}", $"Daily briefing — {day:dd MMM}", narrative,
                day, null, null, null, "/dashboard", dto, replace: true, ct);
            await db.SaveChangesAsync(ct);
        }
        return dto;
    }

    // ================================================================== anomaly + margin-leak scan
    /// <summary>Runs every detector for a local date (default: yesterday). New warnings are sent to owners and managers.</summary>
    public async Task<int> ScanAsync(DateOnly? date, CancellationToken ct)
    {
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var day = date ?? ReportEngine.LocalToday(offset).AddDays(-1);
        var added = new List<Insight>();
        await PreloadKeysAsync(day, ct);

        // Each detector is independent: one failing (or not permitted for the caller) does not stop the others.
        async Task Run(string name, Func<Task> detector)
        {
            try { await detector(); }
            catch (Exception ex) when (ex is ForbiddenException or BadRequestException) { log.LogInformation("Insight detector {Name} skipped: {Reason}", name, ex.Message); }
        }
        await Run("cashier", () => CashierBehaviourAsync(day, added, ct));
        await Run("cash", () => CashShortagesAsync(day, offset, added, ct));
        await Run("sales-drop", () => SalesDropAsync(day, added, ct));
        await Run("margin", () => MarginLeaksAsync(day, added, ct));
        await Run("expiry", () => ExpiryRiskAsync(day, added, ct));
        await db.SaveChangesAsync(ct);

        var urgent = added.Where(i => i.Severity >= InsightSeverity.Warning).ToList();
        if (urgent.Count > 0)
        {
            var users = await notifications.ResolveUsersAsync(AlertRoles, null, null, ct);
            var body = string.Join("\n", urgent.Take(8).Select(i => "• " + i.Title)) + (urgent.Count > 8 ? $"\n…and {urgent.Count - 8} more." : "");
            await notifications.SendAsync(users, [NotificationChannel.InApp], $"{urgent.Count} new alert{(urgent.Count == 1 ? "" : "s")}", body,
                "Insight", null, ct, "/insights");
        }
        return added.Count;
    }

    /// <summary>Cashiers whose void rate or discount rate on the day is far above normal (z-score over 30 days of cashier-days).</summary>
    private async Task CashierBehaviourAsync(DateOnly day, List<Insight> added, CancellationToken ct)
    {
        var spec = new QuerySpec("bills", ["bills", "voids", "lineDiscounts", "billDiscounts", "netSales"], ["cashier", "date"], null, null,
            new TimeRangeSpec(null, day.AddDays(-30), day), null, null, 1000, null);
        var rows = (await engine.RunAsync(spec, "Cashier days", ct)).Rows
            .Select(r => new CashierDay(
                Convert.ToString(r[0]) ?? "",
                DateOnly.Parse(Convert.ToString(r[1], CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
                ReportEngine.ToDecimal(r[2]) ?? 0,
                ReportEngine.ToDecimal(r[3]) ?? 0,
                (ReportEngine.ToDecimal(r[4]) ?? 0) + (ReportEngine.ToDecimal(r[5]) ?? 0),
                ReportEngine.ToDecimal(r[6]) ?? 0))
            .Where(x => x.Bills >= 5).ToList();
        if (rows.Count < 8) return; // not enough history to judge

        void Check(string metric, Func<CashierDay, double> value, double floor, string label)
        {
            var values = rows.Select(r => value(r)).ToList();
            var mean = values.Average();
            var sd = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Count);
            if (sd < 0.0001) return;
            foreach (var r in rows.Where(r => r.Date == day))
            {
                var v = value(r);
                var z = (v - mean) / sd;
                if (z < 2.5 || v < floor) continue;
                var sev = z >= 4 ? InsightSeverity.Critical : InsightSeverity.Warning;
                added.AddIfNotNull(Stage(InsightType.Anomaly, sev, $"{metric}:{r.Cashier}:{day:yyyy-MM-dd}",
                    $"High {label} for {r.Cashier} on {day:dd MMM}",
                    $"{r.Cashier}'s {label} was {v:0.#}% across {r.Bills:0} bills, against a usual {mean:0.#}% (z-score {z:0.0}). Worth a quick review.",
                    day, null, "Cashier", null, "/reports/standard/discounts-and-voids", new { r.Cashier, value = v, mean, z }));
            }
        }

        Check("void-rate", r => (double)(r.Voids / r.Bills * 100), 3, "void rate");
        Check("discount-rate", r => r.Sales + r.Discounts == 0 ? 0 : (double)(r.Discounts / (r.Sales + r.Discounts) * 100), 5, "discount rate");
    }

    private sealed record CashierDay(string Cashier, DateOnly Date, decimal Bills, decimal Voids, decimal Discounts, decimal Sales);

    private async Task CashShortagesAsync(DateOnly day, int offset, List<Insight> added, CancellationToken ct)
    {
        var from = day.ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
        var to = from.AddDays(1);
        var shifts = await db.Shifts.AsNoTracking().Where(s => s.ClosedAt >= from && s.ClosedAt < to && s.OverShort != null && s.OverShort <= -500)
            .Select(s => new { s.Id, s.StoreId, s.UserName, s.OverShort, Register = s.Register.Name }).ToListAsync(ct);
        foreach (var s in shifts)
            added.AddIfNotNull(Stage(InsightType.Anomaly, s.OverShort <= -5000 ? InsightSeverity.Critical : InsightSeverity.Warning,
                $"cash-short:{s.Id}", $"Cash short {Money(-s.OverShort!.Value)} — {s.UserName}",
                $"The shift on {s.Register} closed {Money(-s.OverShort!.Value)} short of the expected cash.", day, s.StoreId, "Shift", s.Id,
                $"/shifts/{s.Id}", new { s.OverShort }));
    }

    /// <summary>A store whose sales on the day are 30%+ below its usual for that weekday.</summary>
    private async Task SalesDropAsync(DateOnly day, List<Insight> added, CancellationToken ct)
    {
        var spec = new QuerySpec("sales", ["netSales"], ["store", "date"], null, null, new TimeRangeSpec(null, day.AddDays(-28), day), null, null, 1000, null);
        var rows = (await engine.RunAsync(spec, "Store days", ct)).Rows
            .Select(r => new { Store = Convert.ToString(r[0]) ?? "", Date = DateOnly.Parse(Convert.ToString(r[1], CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture), Sales = ReportEngine.ToDecimal(r[2]) ?? 0 })
            .ToList();
        var storeIds = await db.Stores.AsNoTracking().ToDictionaryAsync(s => s.Name, s => s.Id, ct);
        foreach (var g in rows.GroupBy(r => r.Store))
        {
            var usual = g.Where(r => r.Date < day && r.Date.DayOfWeek == day.DayOfWeek).Select(r => r.Sales).ToList();
            if (usual.Count < 2) continue;
            var avg = usual.Average();
            var today = g.FirstOrDefault(r => r.Date == day)?.Sales ?? 0;
            if (avg <= 0 || today >= avg * 0.7m) continue;
            var drop = Math.Round((avg - today) / avg * 100, 0);
            added.AddIfNotNull(Stage(InsightType.SalesDrop, drop >= 60 ? InsightSeverity.Critical : InsightSeverity.Warning,
                $"sales-drop:{g.Key}:{day:yyyy-MM-dd}", $"{g.Key}: sales {drop}% below a usual {day.DayOfWeek}",
                $"{g.Key} sold {Money(today)} on {day:dd MMM}, against a usual {Money(avg)} for a {day.DayOfWeek}. Check staffing, stock-outs or a closed register.",
                day, storeIds.TryGetValue(g.Key, out var sid) ? sid : null, "Store", null, "/reports/standard/sales-by-store", new { today, usual = avg }));
        }
    }

    /// <summary>Items sold below cost this week, catalog prices below cost, and categories whose margin fell 5+ points.</summary>
    private async Task MarginLeaksAsync(DateOnly day, List<Insight> added, CancellationToken ct)
    {
        var weekStart = day.AddDays(-6);
        var below = await engine.RunAsync(new QuerySpec("sales", ["profit", "revenueExTax", "quantity"], ["sku", "item"], null,
            [new FilterSpec("profit", "lt", "0", null)], new TimeRangeSpec(null, weekStart, day), null, [new SortSpec("profit", false)], 10, null), "Below cost", ct);
        foreach (var r in below.Rows)
        {
            var loss = -(ReportEngine.ToDecimal(r[2]) ?? 0);
            if (loss < 100) continue;
            added.AddIfNotNull(Stage(InsightType.MarginLeak, loss >= 5000 ? InsightSeverity.Critical : InsightSeverity.Warning,
                $"below-cost:{r[0]}:{weekStart:yyyy-MM-dd}", $"{r[1]} sold below cost",
                $"In the last 7 days {r[1]} ({r[0]}) sold {ReportEngine.ToDecimal(r[4]):0.##} units at a loss of {Money(loss)}. Check its price, discounts and promotions.",
                day, null, "Product", null, "/reports/standard/profit-by-item", new { sku = r[0], loss }));
        }

        var underPriced = await db.ProductVariants.AsNoTracking().CountAsync(v => v.IsActive && v.CostPrice > 0 && v.SalePrice <= v.CostPrice, ct);
        if (underPriced > 0)
            added.AddIfNotNull(Stage(InsightType.MarginLeak, InsightSeverity.Warning, $"price-below-cost:{weekStart:yyyy-MM-dd}",
                $"{underPriced} items are priced at or below cost", "Their sale price is not above the cost price. See price suggestions.",
                day, null, "Product", null, "/insights/prices", new { underPriced }));

        var margins = await engine.RunAsync(new QuerySpec("sales", ["marginPercent", "revenueExTax"], ["category"], null, null,
            new TimeRangeSpec(null, day.AddDays(-29), day), null, null, 200, "previousPeriod"), "Category margins", ct);
        // columns: category, margin, revenue, margin_prev, margin_change, revenue_prev, revenue_change
        foreach (var r in margins.Rows)
        {
            var now = ReportEngine.ToDecimal(r[1]);
            var prev = ReportEngine.ToDecimal(r[3]);
            var revenue = ReportEngine.ToDecimal(r[2]) ?? 0;
            if (now is null || prev is null || revenue < 10000 || prev - now < 5) continue;
            added.AddIfNotNull(Stage(InsightType.MarginLeak, prev - now >= 10 ? InsightSeverity.Critical : InsightSeverity.Warning,
                $"margin-drop:{r[0]}:{day:yyyy-MM}", $"{r[0]}: margin down {prev - now:0.#} points",
                $"{r[0]} margin is {now:0.#}% over the last 30 days, down from {prev:0.#}% the 30 days before. Check discounts and recent cost increases.",
                day, null, "Category", null, "/reports/standard/profit-by-category", new { now, prev }));
        }
    }

    private async Task ExpiryRiskAsync(DateOnly day, List<Insight> added, CancellationToken ct)
    {
        var limit = day.AddDays(14);
        var batches = await db.StockBatches.AsNoTracking().Where(b => b.Quantity > 0 && b.ExpiryDate != null && b.ExpiryDate <= limit)
            .GroupBy(b => b.StoreId).Select(g => new { StoreId = g.Key, Count = g.Count(), Value = g.Sum(b => b.Quantity * b.UnitCost) }).ToListAsync(ct);
        foreach (var b in batches.Where(b => b.Value >= 1000))
            added.AddIfNotNull(Stage(InsightType.StockRisk, b.Value >= 20000 ? InsightSeverity.Warning : InsightSeverity.Info,
                $"expiry:{b.StoreId}:{day:yyyy-MM-dd}", $"{b.Count} batches expire within 14 days",
                $"Stock worth {Money(b.Value)} at cost expires in the next 14 days. Consider a markdown or a supplier return.",
                day, b.StoreId, "StockBatch", null, "/inventory/expiry", new { b.Count, b.Value }));
    }

    // ================================================================== basket analysis + upsell
    public async Task<IReadOnlyList<BasketPairDto>> BasketPairsAsync(int days, int take, CancellationToken ct)
        => (await PairsAsync(days, ct)).Take(Math.Clamp(take, 1, 200)).ToList();

    private async Task<List<BasketPairDto>> PairsAsync(int days, CancellationToken ct)
    {
        days = Math.Clamp(days, 7, 365);
        return (await cache.GetOrCreateAsync($"basket:{me.TenantId}:{days}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6);
            var since = DateTime.UtcNow.AddDays(-days);
            var recentSales = db.Sales.AsNoTracking().Where(s => Sold.Contains(s.Status) && s.CompletedAt >= since)
                .OrderByDescending(s => s.CompletedAt).Take(50000).Select(s => s.Id);
            var lines = await db.SaleLines.AsNoTracking().Where(l => recentSales.Contains(l.SaleId) && l.Quantity > 0)
                .Select(l => new { l.SaleId, l.VariantId }).ToListAsync(ct);

            var baskets = lines.GroupBy(l => l.SaleId).Select(g => g.Select(x => x.VariantId).Distinct().OrderBy(x => x).ToArray())
                .Where(b => b.Length is >= 2 and <= 40).ToList();
            var billCount = lines.Select(l => l.SaleId).Distinct().Count();
            if (billCount == 0) return new List<BasketPairDto>();

            var single = lines.GroupBy(l => l.VariantId).ToDictionary(g => g.Key, g => g.Select(x => x.SaleId).Distinct().Count());
            var pairs = new Dictionary<(Guid, Guid), int>();
            foreach (var b in baskets)
                for (var i = 0; i < b.Length; i++)
                    for (var j = i + 1; j < b.Length; j++)
                        pairs[(b[i], b[j])] = pairs.GetValueOrDefault((b[i], b[j])) + 1;

            var strong = pairs.Where(p => p.Value >= 3).ToList();
            var ids = strong.SelectMany(p => new[] { p.Key.Item1, p.Key.Item2 }).Distinct().ToList();
            var names = new Dictionary<Guid, (string Sku, string Name)>();
            foreach (var chunk in ids.Chunk(1000))
                foreach (var v in await db.ProductVariants.AsNoTracking().Where(v => chunk.Contains(v.Id))
                             .Select(v => new { v.Id, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name }).ToListAsync(ct))
                    names[v.Id] = (v.Sku, v.Name);

            var result = new List<BasketPairDto>();
            foreach (var p in strong)
            {
                var (a, b) = p.Key;
                if (!names.ContainsKey(a) || !names.ContainsKey(b)) continue;
                // Emit both directions; confidence differs (A→B vs B→A).
                foreach (var (x, y) in new[] { (a, b), (b, a) })
                {
                    var support = (decimal)p.Value / billCount;
                    var confidence = (decimal)p.Value / single[x];
                    var lift = confidence / ((decimal)single[y] / billCount);
                    if (lift < 1.2m) continue;
                    result.Add(new BasketPairDto(x, names[x].Sku, names[x].Name, y, names[y].Sku, names[y].Name, p.Value,
                        Math.Round(support * 100, 2), Math.Round(confidence * 100, 1), Math.Round(lift, 2)));
                }
            }
            return result.OrderByDescending(r => r.Lift * r.Confidence).ThenByDescending(r => r.Together).ToList();
        }))!;
    }

    /// <summary>POS "customers also buy" (7.5): items often bought with what is in the cart, in stock at this store.</summary>
    public async Task<IReadOnlyList<UpsellSuggestionDto>> UpsellAsync(UpsellRequest r, CancellationToken ct)
    {
        var cart = r.VariantIds.ToHashSet();
        var candidates = (await PairsAsync(90, ct)).Where(p => cart.Contains(p.VariantA) && !cart.Contains(p.VariantB))
            .GroupBy(p => p.VariantB).Select(g => g.OrderByDescending(p => p.Confidence).First())
            .OrderByDescending(p => p.Confidence * p.Lift).Take(30).ToList();
        if (candidates.Count == 0) return [];

        var ids = candidates.Select(c => c.VariantB).ToList();
        var prices = await db.ProductVariants.AsNoTracking().Where(v => ids.Contains(v.Id) && v.IsActive).ToDictionaryAsync(v => v.Id, v => v.SalePrice, ct);
        HashSet<Guid>? inStock = null;
        if (r.StoreId is Guid store)
        {
            await storeAccess.EnsureCanAccessAsync(store, ct);
            inStock = (await db.StockLevels.AsNoTracking().Where(l => l.StoreId == store && ids.Contains(l.VariantId) && l.Quantity > 0)
                .Select(l => l.VariantId).ToListAsync(ct)).ToHashSet();
        }
        return candidates.Where(c => prices.ContainsKey(c.VariantB) && (inStock is null || inStock.Contains(c.VariantB)))
            .Take(r.Take ?? 3)
            .Select(c => new UpsellSuggestionDto(c.VariantB, c.SkuB, c.NameB, prices[c.VariantB], c.Confidence, c.NameA))
            .ToList();
    }

    // ================================================================== RFM segments
    public async Task<IReadOnlyList<CustomerSegmentDto>> SegmentsAsync(int perSegment, CancellationToken ct)
    {
        await RequireAsync("Customers.View", ct);
        var since = DateTime.UtcNow.AddDays(-365);
        var stats = await db.Sales.AsNoTracking().Where(s => s.CustomerId != null && Sold.Contains(s.Status) && s.CompletedAt >= since)
            .GroupBy(s => s.CustomerId!.Value)
            .Select(g => new { CustomerId = g.Key, Last = g.Max(s => s.CompletedAt), Bills = g.Count(), Spent = g.Sum(s => s.Total - s.ReturnedTotal) })
            .ToListAsync(ct);
        if (stats.Count == 0) return [];

        var now = DateTime.UtcNow;
        // Quintile scores 1..5 by rank (1 = worst). Recency: oldest purchase gets 1.
        Dictionary<Guid, int> Scores(IEnumerable<Guid> ordered)
        {
            var list = ordered.ToList();
            return list.Select((id, i) => (id, score: 1 + (int)Math.Floor(4.999 * i / Math.Max(1, list.Count - 1)))).ToDictionary(x => x.id, x => x.score);
        }
        var rScore = Scores(stats.OrderBy(s => s.Last ?? DateTime.MinValue).Select(s => s.CustomerId));
        var fScore = Scores(stats.OrderBy(s => s.Bills).Select(s => s.CustomerId));
        var mScore = Scores(stats.OrderBy(s => s.Spent).Select(s => s.CustomerId));

        var scored = stats.Select(s => new
        {
            s.CustomerId, Recency = (int)(now - (s.Last ?? now)).TotalDays, s.Bills, s.Spent,
            R = rScore[s.CustomerId], F = fScore[s.CustomerId], M = mScore[s.CustomerId]
        }).ToList();

        string Segment(int r, int f, int m) => (r, f, m) switch
        {
            _ when r >= 4 && f >= 4 && m >= 4 => "Champions",
            _ when f >= 4 && r >= 3 => "Loyal",
            _ when r >= 4 && f <= 2 => "New or occasional",
            _ when r <= 2 && f >= 3 => "At risk",
            _ when r == 1 && f <= 2 => "Lost",
            _ => "Needs attention"
        };
        var descriptions = new Dictionary<string, string>
        {
            ["Champions"] = "Bought recently, often and spend the most. Reward them.",
            ["Loyal"] = "Buy often. Offer loyalty points and early access.",
            ["New or occasional"] = "Bought recently but rarely. A welcome-back offer can build the habit.",
            ["At risk"] = "Used to buy often but have not come back lately. Reach out with a personal offer.",
            ["Lost"] = "Have not bought for a long time. A strong win-back offer or let go.",
            ["Needs attention"] = "Average customers. Keep in touch with regular offers."
        };

        var ids = scored.Select(s => s.CustomerId).ToList();
        var people = new Dictionary<Guid, (string Name, string? Phone)>();
        foreach (var chunk in ids.Chunk(1000))
            foreach (var c in await db.Customers.AsNoTracking().Where(c => chunk.Contains(c.Id)).Select(c => new { c.Id, c.Name, c.Phone }).ToListAsync(ct))
                people[c.Id] = (c.Name, c.Phone);

        return scored.Where(s => people.ContainsKey(s.CustomerId))
            .GroupBy(s => Segment(s.R, s.F, s.M))
            .Select(g => new CustomerSegmentDto(g.Key, descriptions[g.Key], g.Count(),
                g.OrderByDescending(s => s.Spent).Take(Math.Clamp(perSegment, 1, 500))
                    .Select(s => new SegmentMemberDto(s.CustomerId, people[s.CustomerId].Name, people[s.CustomerId].Phone, s.Recency, s.Bills, Math.Round(s.Spent, 2)))
                    .ToList()))
            .OrderBy(s => Array.IndexOf(new[] { "Champions", "Loyal", "At risk", "New or occasional", "Needs attention", "Lost" }, s.Segment))
            .ToList();
    }

    // ================================================================== price suggestions
    /// <summary>Selling items whose margin is under the target, with a price that reaches it (rounded up to 5).</summary>
    public async Task<IReadOnlyList<PriceSuggestionDto>> PriceSuggestionsAsync(decimal targetMarginPercent, int take, CancellationToken ct)
    {
        await RequireAsync(Perms.ProductsViewCost, ct);
        if (targetMarginPercent is <= 0 or >= 90) throw new BadRequestException("Target margin must be between 0 and 90%.");
        var since = DateTime.UtcNow.AddDays(-30);
        var sold = await db.SaleLines.AsNoTracking()
            .Join(db.Sales.Where(s => Sold.Contains(s.Status) && s.CompletedAt >= since), l => l.SaleId, s => s.Id, (l, s) => l)
            .GroupBy(l => l.VariantId).Select(g => new { VariantId = g.Key, Qty = g.Sum(l => l.Quantity) }).ToDictionaryAsync(x => x.VariantId, x => x.Qty, ct);

        var target = targetMarginPercent / 100m;
        var variants = await db.ProductVariants.AsNoTracking().Where(v => v.IsActive && v.CostPrice > 0)
            .Where(v => v.SalePrice <= 0 || v.SalePrice - v.CostPrice < (target + 0.3m) * v.SalePrice) // loose pre-filter; exact ex-tax check below
            .Select(v => new { v.Id, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name, v.CostPrice, v.SalePrice, v.Mrp, Tax = v.Product.TaxGroup != null ? v.Product.TaxGroup.RatePercent : 0 })
            .Take(2000).ToListAsync(ct);

        return variants
            .Select(v =>
            {
                // Prices are assumed tax-inclusive (default). Margin is on the ex-tax price.
                var exTax = 1 + v.Tax / 100m;
                var currentMargin = v.SalePrice <= 0 ? (decimal?)null : Math.Round((v.SalePrice / exTax - v.CostPrice) / (v.SalePrice / exTax) * 100, 1);
                var suggested = Math.Ceiling(v.CostPrice / (1 - target) * exTax / 5) * 5;
                if (v.Mrp is decimal mrp && mrp > 0 && suggested > mrp) suggested = mrp; // never above the printed price (MRP)
                var newMargin = Math.Round((suggested / exTax - v.CostPrice) / (suggested / exTax) * 100, 1);
                return new PriceSuggestionDto(v.Id, v.Sku, v.Name, v.CostPrice, v.SalePrice, currentMargin, suggested, newMargin, sold.GetValueOrDefault(v.Id));
            })
            .Where(p => p.SuggestedPrice > p.Price && (p.CurrentMarginPercent is null || p.CurrentMarginPercent < targetMarginPercent))
            .OrderByDescending(p => p.SoldLast30Days * (p.SuggestedPrice - p.Price))
            .Take(Math.Clamp(take, 1, 500)).ToList();
    }

    // ================================================================== helpers
    private Insight? Stage(InsightType type, InsightSeverity severity, string key, string title, string body, DateOnly date, Guid? storeId,
        string? entity, Guid? recordId, string? link, object? data)
    {
        // The unique (TenantId, Key) index means each finding is raised once and stays dismissed once dismissed.
        if (db.Insights.Local.Any(i => i.Key == key)) return null;
        var insight = new Insight
        {
            Id = Guid.NewGuid(), Type = type, Severity = severity, Key = key.Length > 200 ? key[..200] : key, Title = title.Length > 200 ? title[..197] + "..." : title, Body = body.Length > 2000 ? body[..2000] : body, Date = date,
            StoreId = storeId, Entity = entity, RecordId = recordId, Link = link, DataJson = data is null ? null : JsonSerializer.Serialize(data)
        };
        db.Insights.Add(insight);
        return insight;
    }

    private async Task UpsertAsync(InsightType type, InsightSeverity severity, string key, string title, string body, DateOnly date,
        Guid? storeId, string? entity, Guid? recordId, string? link, object? data, bool replace, CancellationToken ct)
    {
        var existing = await db.Insights.FirstOrDefaultAsync(i => i.Key == key, ct);
        if (existing is null) { Stage(type, severity, key, title, body, date, storeId, entity, recordId, link, data); return; }
        if (!replace) return;
        existing.Title = title;
        existing.Body = body;
        existing.DataJson = data is null ? null : JsonSerializer.Serialize(data);
    }

    /// <summary>Loads which keys already exist, so staging skips them (called before a scan).</summary>
    public async Task PreloadKeysAsync(DateOnly since, CancellationToken ct)
        => await db.Insights.Where(i => i.Date >= since.AddDays(-35)).LoadAsync(ct);

    private async Task<bool> HasAsync(string permission, CancellationToken ct)
        => me.UserId is Guid uid ? await permissions.HasPermissionAsync(uid, permission, ct) : me.TenantId is not null;

    private async Task RequireAsync(string permission, CancellationToken ct)
    {
        if (!await HasAsync(permission, ct)) throw new ForbiddenException($"This needs {permission}.");
    }

    private static string Money(decimal v) => "Rs " + v.ToString("N0", CultureInfo.InvariantCulture);
}

internal static class InsightListExtensions
{
    public static void AddIfNotNull(this List<Insight> list, Insight? item)
    {
        if (item is not null) list.Add(item);
    }
}
