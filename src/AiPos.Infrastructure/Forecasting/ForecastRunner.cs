using System.Globalization;
using System.Text;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.Forecasting;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Ai;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Purchasing;
using AiPos.Infrastructure.Reporting;
using AiPos.Infrastructure.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Forecasting;

/// <summary>
/// One forecasting run (6.1–6.3): per store, loads daily sales, marks stock-out days, removes event effects, fits a
/// model per item, stores the forecast, works out reorder point and order-up-to level, and raises reorder suggestions.
/// Optionally drafts (and submits) purchase orders with source = AI, which then go through the PO approval workflows.
/// </summary>
public sealed class ForecastRunner(
    AppDbContext db,
    ICurrentUser me,
    ReportEngine engine,
    PurchasingService purchasing,
    NotificationService notifications,
    AiGateway ai,
    ILogger<ForecastRunner> log)
{
    private static readonly SaleStatus[] Sold = [SaleStatus.Completed, SaleStatus.PartiallyReturned, SaleStatus.Returned];
    private static readonly PurchaseOrderStatus[] OpenPo = [PurchaseOrderStatus.PendingApproval, PurchaseOrderStatus.Approved, PurchaseOrderStatus.Sent, PurchaseOrderStatus.PartiallyReceived];
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record ItemInfo(Guid VariantId, string Sku, string Name, Guid? CategoryId, decimal CostPrice, decimal SalePrice);
    private sealed record Supply(Guid? SupplierId, int LeadTime, string Source, decimal MinOrder, decimal PackSize, decimal? Cost);

    // ================================================================== settings
    public async Task<ForecastSettings> SettingsAsync(CancellationToken ct)
    {
        var s = await db.TenantForecastSettings.FirstOrDefaultAsync(ct);
        if (s is not null) return s;
        s = new ForecastSettings { Id = Guid.NewGuid() };
        db.TenantForecastSettings.Add(s);
        await db.SaveChangesAsync(ct);
        return s;
    }

    public async Task<ForecastRun> QueueAsync(Guid? storeId, string triggeredBy, CancellationToken ct)
    {
        if (await db.ForecastRuns.AnyAsync(r => r.Status == ForecastRunStatus.Queued || r.Status == ForecastRunStatus.Running, ct))
            throw new ConflictException("A forecast run is already queued or running. Try again when it finishes.");
        var run = new ForecastRun { Id = Guid.NewGuid(), Status = ForecastRunStatus.Queued, StoreId = storeId, TriggeredBy = triggeredBy };
        db.ForecastRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return run;
    }

    // ================================================================== run
    public async Task ExecuteAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.ForecastRuns.FirstAsync(r => r.Id == runId, ct);
        run.Status = ForecastRunStatus.Running;
        run.StartedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        try
        {
            var settings = await SettingsAsync(ct);
            var (offset, _) = await engine.TenantOffsetAsync(ct);
            var today = ReportEngine.LocalToday(offset);
            var stores = await db.Stores.AsNoTracking().Where(s => s.IsActive && (run.StoreId == null || s.Id == run.StoreId))
                .Select(s => new { s.Id, s.Name }).ToListAsync(ct);
            var leadTimes = await LearnedLeadTimesAsync(ct);
            var suppliers = await db.Suppliers.AsNoTracking().Where(s => s.IsActive).ToDictionaryAsync(s => s.Id, s => (s.Name, s.LeadTimeDays), ct);
            var events = await db.ForecastEvents.AsNoTracking().Where(e => e.EndDate >= today.AddDays(-settings.HistoryDays)).ToListAsync(ct);

            int items = 0, suggestions = 0, critical = 0;
            double wapeSum = 0, realizedAbs = 0, realizedActual = 0, realizedErr = 0;
            int wapeCount = 0, realizedDays = 0;

            foreach (var store in stores)
            {
                var r = await StoreAsync(run.Id, store.Id, settings, today, offset, leadTimes, suppliers, events, ct);
                items += r.Items; suggestions += r.Suggestions; critical += r.Critical;
                wapeSum += r.WapeSum; wapeCount += r.WapeCount;
                realizedAbs += r.RealizedAbs; realizedActual += r.RealizedActual; realizedErr += r.RealizedErr; realizedDays = Math.Max(realizedDays, r.RealizedDays);
                db.ChangeTracker.Clear(); // keep memory flat on big catalogs
            }

            run = await db.ForecastRuns.FirstAsync(x => x.Id == runId, ct);
            settings = await db.TenantForecastSettings.FirstAsync(ct);
            run.Items = items;
            run.Suggestions = suggestions;
            run.CriticalSuggestions = critical;
            run.BacktestWapePercent = wapeCount == 0 ? null : Math.Round((decimal)(wapeSum / wapeCount), 1);
            if (realizedActual > 0)
            {
                run.RealizedWapePercent = Math.Round((decimal)(realizedAbs / realizedActual * 100), 1);
                run.RealizedBiasPercent = Math.Round((decimal)(realizedErr / realizedActual * 100), 1);
                run.RealizedDays = realizedDays;
            }
            settings.LastRunAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            if (settings.AutoDraftPurchaseOrders)
            {
                var ids = await db.ReorderSuggestions.Where(s => s.RunId == runId && s.Status == ReorderStatus.Open && s.SupplierId != null
                        && (s.Urgency == ReorderUrgency.Critical || s.Urgency == ReorderUrgency.High))
                    .Select(s => s.Id).ToListAsync(ct);
                if (ids.Count > 0)
                {
                    var created = await CreateOrdersAsync(ids, settings.AutoSubmitDrafts, "Drafted automatically by the nightly AI forecast.", ct);
                    run.DraftOrders = created.Orders.Count;
                }
            }

            run.Status = ForecastRunStatus.Completed;
            run.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await AlertAsync(run, today, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Forecast run {Run} failed", runId);
            db.ChangeTracker.Clear();
            var failed = await db.ForecastRuns.FirstAsync(r => r.Id == runId, CancellationToken.None);
            failed.Status = ForecastRunStatus.Failed;
            failed.CompletedAt = DateTime.UtcNow;
            failed.Error = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    private sealed record StoreResult(int Items, int Suggestions, int Critical, double WapeSum, int WapeCount,
        double RealizedAbs, double RealizedActual, double RealizedErr, int RealizedDays);

    private async Task<StoreResult> StoreAsync(Guid runId, Guid storeId, ForecastSettings settings, DateOnly today, int offset,
        Dictionary<Guid, (decimal Days, int Count)> learned, Dictionary<Guid, (string Name, int LeadTimeDays)> suppliers,
        List<ForecastEvent> allEvents, CancellationToken ct)
    {
        var firstDay = today.AddDays(-settings.HistoryDays);
        var days = settings.HistoryDays; // history = firstDay .. yesterday
        var fromUtc = firstDay.ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
        var toUtc = today.ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);

        // ---- daily units sold per item (local dates)
        var sales = await db.SaleLines.AsNoTracking()
            .Join(db.Sales.Where(s => s.StoreId == storeId && Sold.Contains(s.Status) && s.CompletedAt >= fromUtc && s.CompletedAt < toUtc),
                l => l.SaleId, s => s.Id, (l, s) => new { l.VariantId, l.Quantity, l.NetTotal, Day = s.CompletedAt!.Value.AddMinutes(offset).Date })
            .GroupBy(x => new { x.VariantId, x.Day })
            .Select(g => new { g.Key.VariantId, g.Key.Day, Qty = g.Sum(x => x.Quantity), Revenue = g.Sum(x => x.NetTotal) })
            .ToListAsync(ct);
        var history = new Dictionary<Guid, double[]>();
        var revenue90 = new Dictionary<Guid, decimal>();
        var cutoff90 = today.AddDays(-90);
        foreach (var s in sales)
        {
            var i = DateOnly.FromDateTime(s.Day).DayNumber - firstDay.DayNumber;
            if (i < 0 || i >= days) continue;
            if (!history.TryGetValue(s.VariantId, out var arr)) history[s.VariantId] = arr = new double[days];
            arr[i] += (double)s.Qty;
            if (DateOnly.FromDateTime(s.Day) >= cutoff90) revenue90[s.VariantId] = revenue90.GetValueOrDefault(s.VariantId) + s.Revenue;
        }

        // ---- items: everything stocked here or sold here (stock-tracked, active)
        var levels = await db.StockLevels.AsNoTracking().Where(l => l.StoreId == storeId).ToDictionaryAsync(l => l.VariantId, ct);
        var ids = levels.Keys.Union(history.Keys).ToList();
        var info = new Dictionary<Guid, ItemInfo>();
        foreach (var chunk in ids.Chunk(1000))
            foreach (var v in await db.ProductVariants.AsNoTracking().Where(v => chunk.Contains(v.Id) && v.IsActive && v.Product.IsActive && v.Product.TrackStock)
                         .Select(v => new ItemInfo(v.Id, v.Sku, v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name, v.Product.CategoryId, v.CostPrice, v.SalePrice))
                         .ToListAsync(ct))
                info[v.VariantId] = v;

        // ---- stock-out days (end-of-day balance <= 0) from stock movements
        var censored = await StockoutDaysAsync(storeId, firstDay, days, fromUtc, toUtc, offset, ct);

        // ---- on order (open purchase orders)
        var onOrder = await db.PurchaseOrderLines.AsNoTracking()
            .Join(db.PurchaseOrders.Where(p => p.StoreId == storeId && OpenPo.Contains(p.Status)), l => l.PurchaseOrderId, p => p.Id, (l, p) => l)
            .GroupBy(l => l.VariantId).Select(g => new { g.Key, Qty = g.Sum(l => l.Quantity - l.ReceivedQuantity) })
            .ToDictionaryAsync(x => x.Key, x => Math.Max(0, x.Qty), ct);

        // ---- supplier terms: item-level first, then the last supplier who delivered
        var terms = await db.ProductSuppliers.AsNoTracking().Where(p => ids.Contains(p.VariantId))
            .OrderByDescending(p => p.IsPreferred).ToListAsync(ct);
        var lastSupplier = await db.GoodsReceiptLines.AsNoTracking()
            .Join(db.GoodsReceipts, l => l.ReceiptId, g => g.Id, (l, g) => new { l.VariantId, g.SupplierId, g.ReceivedAt })
            .GroupBy(x => x.VariantId)
            .Select(g => new { g.Key, SupplierId = g.OrderByDescending(x => x.ReceivedAt).Select(x => x.SupplierId).First() })
            .ToDictionaryAsync(x => x.Key, x => x.SupplierId, ct);

        // ---- ABC by revenue (last 90 days)
        var abc = new Dictionary<Guid, string>();
        var totalRevenue = revenue90.Values.Where(v => v > 0).Sum();
        decimal running = 0;
        foreach (var (vid, rev) in revenue90.Where(x => x.Value > 0).OrderByDescending(x => x.Value))
        {
            running += rev;
            abc[vid] = running <= totalRevenue * 0.8m || running == rev ? "A" : running <= totalRevenue * 0.95m ? "B" : "C";
        }

        var existing = await db.ItemForecasts.Where(f => f.StoreId == storeId).ToDictionaryAsync(f => f.VariantId, ct);
        await db.ReorderSuggestions.Where(s => s.StoreId == storeId && s.Status == ReorderStatus.Open)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, ReorderStatus.Expired), ct);

        var z = ForecastMath.NormalInverse((double)settings.ServiceLevelPercent / 100);
        var h = settings.HorizonDays;
        int count = 0, nSuggestions = 0, nCritical = 0, wapeCount = 0, realizedDays = 0;
        double wapeSum = 0, rAbs = 0, rActual = 0, rErr = 0;

        foreach (var item in info.Values)
        {
            var hist = history.GetValueOrDefault(item.VariantId) ?? new double[days];
            var cens = censored.GetValueOrDefault(item.VariantId) ?? new bool[days];

            // How did the previous forecast do on the days that have passed since?
            if (existing.TryGetValue(item.VariantId, out var prev))
            {
                var prevDaily = JsonSerializer.Deserialize<double[]>(prev.DailyJson) ?? [];
                for (var k = 0; k < prevDaily.Length; k++)
                {
                    var i = prev.StartDate.AddDays(k).DayNumber - firstDay.DayNumber;
                    if (i < 0 || i >= days) continue;
                    if (cens[i]) continue;
                    rAbs += Math.Abs(hist[i] - prevDaily[k]);
                    rActual += hist[i];
                    rErr += prevDaily[k] - hist[i];
                    realizedDays = Math.Max(realizedDays, k + 1);
                }
            }

            var (pastMult, futureMult) = Multipliers(allEvents, storeId, item.CategoryId, firstDay, days, today, h);
            var output = ForecastMath.Forecast(new ForecastInput(hist, cens, firstDay, h, pastMult, futureMult));
            if (output.WapePercent is double w) { wapeSum += w; wapeCount++; }

            var onHand = levels.TryGetValue(item.VariantId, out var level) ? level.Quantity : 0;
            var ordered = onOrder.GetValueOrDefault(item.VariantId);
            var supply = SupplyFor(item.VariantId, terms, lastSupplier, suppliers, learned, settings.DefaultLeadTimeDays);

            // Replenishment: reorder point covers the lead time; order-up-to covers lead time + review period.
            var lt = supply.LeadTime;
            var cycle = lt + settings.ReviewPeriodDays;
            var demand = Extend(output.Daily, cycle);
            var dL = demand.Take(lt).Sum();
            var dLR = demand.Take(cycle).Sum();
            var ss = z * output.DailyStdDev * Math.Sqrt(cycle);
            var rop = dL + z * output.DailyStdDev * Math.Sqrt(lt);
            var upTo = dLR + ss;
            var avg = output.Daily.Average();
            var stockoutIn = ForecastMath.DaysUntilStockout((double)onHand, output.Daily);

            var f = prev ?? new ItemForecast { Id = Guid.NewGuid(), StoreId = storeId, VariantId = item.VariantId };
            if (prev is null) db.ItemForecasts.Add(f);
            f.RunId = runId;
            f.GeneratedAt = DateTime.UtcNow;
            f.StartDate = today;
            f.Method = output.Method;
            f.HistoryDays = output.HistoryDays;
            f.StockoutDaysExcluded = output.CensoredDays;
            f.DailyJson = Serialize(output.Daily);
            f.LowJson = Serialize(output.Low);
            f.HighJson = Serialize(output.High);
            f.DailyAverage = D(avg);
            f.DailyStdDev = D(output.DailyStdDev);
            f.Next7 = D(output.Daily.Take(7).Sum());
            f.Next28 = D(output.Daily.Take(28).Sum());
            f.TrendPercent = Math.Round((decimal)output.TrendPercent, 1);
            f.WapePercent = output.WapePercent is double wp ? Math.Round((decimal)wp, 1) : null;
            f.BiasPercent = output.BiasPercent is double bp ? Math.Round((decimal)bp, 1) : null;
            f.IsIntermittent = output.Intermittent;
            f.LowConfidence = output.LowConfidence;
            f.AbcClass = abc.GetValueOrDefault(item.VariantId, "C");
            f.OnHand = onHand;
            f.OnOrder = ordered;
            f.DaysOfCover = avg > 0 ? Math.Round(onHand / (decimal)avg, 1) : null;
            f.StockoutDate = stockoutIn is int sd ? today.AddDays(sd) : null;
            f.SupplierId = supply.SupplierId;
            f.LeadTimeDays = lt;
            f.SafetyStock = D(ss);
            f.ReorderPoint = D(rop);
            f.OrderUpTo = D(upTo);
            count++;

            // Suggest an order when stock + on order is at or below the reorder point.
            var position = (double)(onHand + ordered);
            if (avg > 0 && position <= rop)
            {
                var qty = ForecastMath.RoundOrder(upTo - position, (double)supply.MinOrder, (double)supply.PackSize);
                if (qty > 0)
                {
                    var urgency = onHand <= 0 || stockoutIn is int a && a < lt ? ReorderUrgency.Critical
                        : stockoutIn is int b && b < cycle ? ReorderUrgency.High : ReorderUrgency.Normal;
                    db.ReorderSuggestions.Add(new ReorderSuggestion
                    {
                        Id = Guid.NewGuid(), RunId = runId, StoreId = storeId, VariantId = item.VariantId, SupplierId = supply.SupplierId,
                        OnHand = onHand, OnOrder = ordered, LeadTimeDays = lt, LeadTimeSource = supply.Source, DemandDuringLeadTime = D(dL),
                        SafetyStock = D(ss), ReorderPoint = D(rop), OrderUpTo = D(upTo), SuggestedQuantity = D(qty),
                        UnitCost = supply.Cost ?? item.CostPrice, StockoutDate = f.StockoutDate, Urgency = urgency, Status = ReorderStatus.Open,
                        Reason = Reason(item, output, onHand, ordered, lt, supply, settings, qty, ss, cycle, stockoutIn, suppliers)
                    });
                    nSuggestions++;
                    if (urgency == ReorderUrgency.Critical) nCritical++;
                }
            }

            if (count % 500 == 0) await db.SaveChangesAsync(ct);
        }

        // Items no longer stocked or sold here: drop their old forecasts.
        foreach (var stale in existing.Values.Where(e => !info.ContainsKey(e.VariantId))) stale.IsDeleted = true;
        await db.SaveChangesAsync(ct);
        return new StoreResult(count, nSuggestions, nCritical, wapeSum, wapeCount, rAbs, rActual, rErr, realizedDays);
    }

    // ================================================================== helpers for a run
    /// <summary>Per item: true for each history day that ended with no stock (so demand was not observable).</summary>
    private async Task<Dictionary<Guid, bool[]>> StockoutDaysAsync(Guid storeId, DateOnly firstDay, int days, DateTime fromUtc, DateTime toUtc, int offset, CancellationToken ct)
    {
        var result = new Dictionary<Guid, bool[]>();
        var hitZero = await db.StockMovements.AsNoTracking()
            .Where(m => m.StoreId == storeId && m.Date >= fromUtc && m.Date < toUtc && m.BalanceAfter <= 0)
            .Select(m => m.VariantId).Distinct().ToListAsync(ct);
        // Items already at zero when the window starts count too.
        var zeroNow = await db.StockLevels.AsNoTracking().Where(l => l.StoreId == storeId && l.Quantity <= 0).Select(l => l.VariantId).ToListAsync(ct);
        var ids = hitZero.Union(zeroNow).ToList();

        foreach (var chunk in ids.Chunk(500))
        {
            var moves = await db.StockMovements.AsNoTracking()
                .Where(m => m.StoreId == storeId && chunk.Contains(m.VariantId) && m.Date >= fromUtc && m.Date < toUtc)
                .OrderBy(m => m.Date).Select(m => new { m.VariantId, m.Date, m.Quantity, m.BalanceAfter }).ToListAsync(ct);
            var current = await db.StockLevels.AsNoTracking().Where(l => l.StoreId == storeId && chunk.Contains(l.VariantId))
                .ToDictionaryAsync(l => l.VariantId, l => l.Quantity, ct);

            foreach (var vid in chunk)
            {
                var list = moves.Where(m => m.VariantId == vid).ToList();
                var flags = new bool[days];
                // Balance at the start of the window: before the first movement, or the current level if nothing moved.
                var balance = list.Count > 0 ? list[0].BalanceAfter - list[0].Quantity : current.GetValueOrDefault(vid);
                var mi = 0;
                for (var d = 0; d < days; d++)
                {
                    var dayEnd = firstDay.AddDays(d + 1).ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
                    while (mi < list.Count && list[mi].Date < dayEnd) balance = list[mi++].BalanceAfter;
                    flags[d] = balance <= 0;
                }
                result[vid] = flags;
            }
        }
        return result;
    }

    private static (double[]? Past, double[]? Future) Multipliers(List<ForecastEvent> events, Guid storeId, Guid? categoryId,
        DateOnly firstDay, int days, DateOnly today, int horizon)
    {
        var relevant = events.Where(e => (e.StoreId == null || e.StoreId == storeId) && (e.CategoryId == null || e.CategoryId == categoryId)).ToList();
        if (relevant.Count == 0) return (null, null);
        double Factor(DateOnly d)
        {
            var f = 1.0;
            foreach (var e in relevant) if (d >= e.StartDate && d <= e.EndDate) f *= 1 + (double)e.UpliftPercent / 100;
            return Math.Max(0.05, f);
        }
        return (Enumerable.Range(0, days).Select(i => Factor(firstDay.AddDays(i))).ToArray(),
                Enumerable.Range(0, horizon).Select(i => Factor(today.AddDays(i))).ToArray());
    }

    private static Supply SupplyFor(Guid variantId, List<ProductSupplier> terms, Dictionary<Guid, Guid> lastSupplier,
        Dictionary<Guid, (string Name, int LeadTimeDays)> suppliers, Dictionary<Guid, (decimal Days, int Count)> learned, int defaultLead)
    {
        var t = terms.FirstOrDefault(x => x.VariantId == variantId && suppliers.ContainsKey(x.SupplierId));
        Guid? supplierId = t?.SupplierId ?? (lastSupplier.TryGetValue(variantId, out var ls) && suppliers.ContainsKey(ls) ? ls : null);

        int lead; string source;
        if (t?.LeadTimeDays is int own) { lead = own; source = "item"; }
        else if (supplierId is Guid s && learned.TryGetValue(s, out var l) && l.Count >= 3) { lead = (int)Math.Ceiling(l.Days); source = "learned"; }
        else if (supplierId is Guid s2) { lead = suppliers[s2].LeadTimeDays; source = "supplier"; }
        else { lead = defaultLead; source = "default"; }

        return new Supply(supplierId, Math.Max(1, lead), source, t?.MinOrderQuantity ?? 0, t?.PackSize is > 0 ? t.PackSize : 1, t?.LastCost);
    }

    /// <summary>Average days from ordering (sent, else approved, else order date) to first delivery, last 10 orders per supplier.</summary>
    public async Task<Dictionary<Guid, (decimal Days, int Count)>> LearnedLeadTimesAsync(CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddDays(-365);
        var rows = await db.GoodsReceipts.AsNoTracking().Where(g => g.PurchaseOrderId != null && g.ReceivedAt >= since)
            .Join(db.PurchaseOrders, g => g.PurchaseOrderId!.Value, p => p.Id, (g, p) => new { p.Id, p.SupplierId, Ordered = p.SentAt ?? p.ApprovedAt ?? p.OrderDate, g.ReceivedAt })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.Id).Select(g => new { g.First().SupplierId, Days = (g.Min(x => x.ReceivedAt) - g.First().Ordered).TotalDays, Ordered = g.First().Ordered })
            .Where(x => x.Days >= 0)
            .GroupBy(x => x.SupplierId)
            .ToDictionary(g => g.Key, g =>
            {
                var last = g.OrderByDescending(x => x.Ordered).Take(10).ToList();
                return ((decimal)Math.Round(last.Average(x => x.Days), 1), last.Count);
            });
    }

    private static double[] Extend(double[] daily, int days)
    {
        if (daily.Length >= days) return daily;
        var tail = daily.Skip(Math.Max(0, daily.Length - 7)).DefaultIfEmpty(0).Average();
        return daily.Concat(Enumerable.Repeat(tail, days - daily.Length)).ToArray();
    }

    private static string Reason(ItemInfo item, ForecastOutput o, decimal onHand, decimal onOrder, int lead, Supply supply, ForecastSettings s,
        double qty, double ss, int cycle, int? stockoutIn, Dictionary<Guid, (string Name, int LeadTimeDays)> suppliers)
    {
        var avg = o.Daily.Average();
        var sb = new StringBuilder();
        sb.Append($"Sells about {avg.ToString("0.#", CultureInfo.InvariantCulture)} a day");
        if (Math.Abs(o.TrendPercent) >= 15) sb.Append(o.TrendPercent > 0 ? $", up {o.TrendPercent:0}% vs last month" : $", down {-o.TrendPercent:0}% vs last month");
        sb.Append($". {onHand:0.##} in stock");
        if (onOrder > 0) sb.Append($" + {onOrder:0.##} on order");
        sb.Append(stockoutIn is int d ? d == 0 ? " — out of stock now." : $" lasts about {d} day{(d == 1 ? "" : "s")}." : ".");
        var supplierName = supply.SupplierId is Guid sid && suppliers.TryGetValue(sid, out var sp) ? sp.Name : "the supplier";
        sb.Append($" {supplierName} takes {lead} day{(lead == 1 ? "" : "s")}");
        sb.Append(supply.Source switch { "learned" => " (from past deliveries)", "item" => " (item setting)", "default" => " (default)", _ => "" });
        sb.Append($". Ordering {qty:0.##} covers {cycle} days with {ss:0.#} safety stock for {s.ServiceLevelPercent:0.#}% availability.");
        if (supply.PackSize > 1) sb.Append($" Rounded to packs of {supply.PackSize:0.##}.");
        if (o.LowConfidence) sb.Append(" Little sales history: check the quantity.");
        if (o.CensoredDays > 0) sb.Append($" {o.CensoredDays} out-of-stock days were left out of the history.");
        return sb.Length > 1000 ? sb.ToString(0, 1000) : sb.ToString();
    }

    private static string Serialize(double[] values) => JsonSerializer.Serialize(values.Select(v => Math.Round(v, 3)).ToArray());
    private static decimal D(double v) => double.IsFinite(v) ? Math.Round((decimal)v, 3) : 0;

    // ================================================================== orders from suggestions (AI-drafted POs)
    /// <summary>One draft PO per supplier + store, source = AI. Submit sends each into the PO approval workflows.</summary>
    public async Task<Application.DTOs.CreatedOrdersDto> CreateOrdersAsync(List<Guid> suggestionIds, bool submit, string? notes, CancellationToken ct)
    {
        var list = await db.ReorderSuggestions.Where(s => suggestionIds.Contains(s.Id)).ToListAsync(ct);
        var skipped = new List<string>();
        foreach (var missing in suggestionIds.Except(list.Select(s => s.Id))) skipped.Add($"Suggestion {missing} was not found.");
        foreach (var s in list.Where(s => s.Status != ReorderStatus.Open)) skipped.Add($"A suggestion is already {s.Status}.");
        foreach (var s in list.Where(s => s.Status == ReorderStatus.Open && s.SupplierId is null)) skipped.Add("An item has no supplier yet: set one on the suggestion or in supplier terms.");

        var orders = new List<Application.DTOs.CreatedOrderDto>();
        var usable = list.Where(s => s.Status == ReorderStatus.Open && s.SupplierId is not null && (s.ApprovedQuantity ?? s.SuggestedQuantity) > 0).ToList();
        var useAi = (await SettingsAsync(ct)).UseAiExplanations && await ai.IsAvailableAsync(ct);

        foreach (var group in usable.GroupBy(s => (Supplier: s.SupplierId!.Value, s.StoreId)))
        {
            var lines = group.Select(s => new Application.DTOs.PoLineInput(s.VariantId, s.ApprovedQuantity ?? s.SuggestedQuantity, s.UnitCost > 0 ? s.UnitCost : null)).ToList();
            var leadTime = group.Max(s => s.LeadTimeDays);
            var note = await PoNoteAsync(group.ToList(), notes, useAi, ct);
            var po = await purchasing.CreatePoAsync(new Application.DTOs.SavePurchaseOrderRequest(group.Key.Supplier, group.Key.StoreId,
                DateTime.UtcNow.AddDays(leadTime), note, lines), PurchaseOrderSource.Ai, ct);
            if (submit)
            {
                try { po = await purchasing.SubmitPoAsync(po.Id, ct); }
                catch (BadRequestException ex) { skipped.Add($"{po.Number} was created but not submitted: {ex.Message}"); }
            }

            foreach (var s in group)
            {
                s.Status = ReorderStatus.Ordered;
                s.PurchaseOrderId = po.Id;
                s.DecidedAt = DateTime.UtcNow;
                s.DecidedByName = me.UserName ?? "AI forecast";
            }
            await db.SaveChangesAsync(ct);
            orders.Add(new Application.DTOs.CreatedOrderDto(po.Id, po.Number, po.SupplierName, po.StoreId, po.Lines.Count, po.Total, po.Status));
        }
        return new Application.DTOs.CreatedOrdersDto(orders, skipped);
    }

    private async Task<string> PoNoteAsync(List<ReorderSuggestion> group, string? extra, bool useAi, CancellationToken ct)
    {
        var critical = group.Count(s => s.Urgency == ReorderUrgency.Critical);
        var plain = $"AI forecast order: {group.Count} item{(group.Count == 1 ? "" : "s")}" +
                    (critical > 0 ? $", {critical} at risk of running out before delivery" : "") + ".";
        if (useAi)
        {
            try
            {
                var variantIds = group.Select(g => g.VariantId).ToList();
                var names = await db.ProductVariants.AsNoTracking().Where(v => variantIds.Contains(v.Id))
                    .ToDictionaryAsync(v => v.Id, v => v.Sku, ct);
                var facts = string.Join("\n", group.Take(15).Select(s =>
                    $"{names.GetValueOrDefault(s.VariantId)}: order {s.ApprovedQuantity ?? s.SuggestedQuantity:0.##}, stock {s.OnHand:0.##}, " +
                    $"runs out {(s.StockoutDate is DateOnly d ? d.ToString("dd MMM", CultureInfo.InvariantCulture) : "not soon")}, lead time {s.LeadTimeDays} days, {s.Urgency}"));
                var reply = await ai.CompleteAsync("po-note",
                    "Write a 1-2 sentence note for a purchase order explaining why it is needed, for the approving manager. Plain text, no markdown, use only the facts.",
                    [new AiMessage("user", facts)], json: false, maxTokens: 120, ct);
                if (!string.IsNullOrWhiteSpace(reply.Text)) plain = reply.Text.Trim();
            }
            catch (BadRequestException) { /* plain note */ }
        }
        var note = string.IsNullOrWhiteSpace(extra) ? plain : $"{extra.Trim()} {plain}";
        return note.Length > 500 ? note[..500] : note;
    }

    // ================================================================== alerts after a run
    private async Task AlertAsync(ForecastRun run, DateOnly today, CancellationToken ct)
    {
        if (run.CriticalSuggestions == 0) return;
        var key = $"stockout-risk:{run.StoreId?.ToString() ?? "all"}:{today:yyyy-MM-dd}";
        if (!await db.Insights.AnyAsync(i => i.Key == key, ct))
        {
            db.Insights.Add(new Insight
            {
                Id = Guid.NewGuid(), Type = InsightType.StockRisk, Severity = InsightSeverity.Warning, Key = key, Date = today, StoreId = run.StoreId,
                Title = $"{run.CriticalSuggestions} item{(run.CriticalSuggestions == 1 ? "" : "s")} will run out before a new order can arrive",
                Body = $"The forecast found {run.CriticalSuggestions} items that will sell out within their supplier lead time, and {run.Suggestions} items to reorder in total." +
                       (run.DraftOrders > 0 ? $" {run.DraftOrders} draft purchase orders were prepared." : " Review the reorder suggestions."),
                Entity = "ForecastRun", RecordId = run.Id, Link = "/forecasts/reorder"
            });
            await db.SaveChangesAsync(ct);
        }
        var users = await notifications.ResolveUsersAsync([DefaultRoles.Owner, DefaultRoles.StoreManager, DefaultRoles.InventoryClerk], null, null, ct);
        await notifications.SendAsync(users, [NotificationChannel.InApp], "Items about to run out",
            $"{run.CriticalSuggestions} items will run out before a new order arrives. {run.Suggestions} reorder suggestions are ready." +
            (run.DraftOrders > 0 ? $" {run.DraftOrders} draft POs created." : ""), "ForecastRun", run.Id, ct, "/forecasts/reorder");
    }
}
