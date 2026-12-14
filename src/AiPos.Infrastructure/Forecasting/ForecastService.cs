using System.Globalization;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Forecasting;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Ai;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Reporting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Forecasting;

/// <summary>Reading forecasts, risks and suggestions, and managing settings, events, supplier terms and suggestions (Phase 6).</summary>
public sealed class ForecastService(
    AppDbContext db,
    ICurrentUser me,
    IStoreAccess storeAccess,
    IPermissionService permissions,
    ReportEngine engine,
    ForecastRunner runner,
    AiGateway ai,
    ILogger<ForecastService> log)
{
    // ================================================================== settings
    public async Task<ForecastSettingsDto> GetSettingsAsync(CancellationToken ct) => ToDto(await runner.SettingsAsync(ct));

    public async Task<ForecastSettingsDto> SaveSettingsAsync(SaveForecastSettingsRequest r, CancellationToken ct)
    {
        if (r.AutoSubmitDrafts && !r.AutoDraftPurchaseOrders) throw new BadRequestException("Turn on automatic drafts before automatic submission.");
        var s = await runner.SettingsAsync(ct);
        s.ServiceLevelPercent = r.ServiceLevelPercent;
        s.ReviewPeriodDays = r.ReviewPeriodDays;
        s.HorizonDays = r.HorizonDays;
        s.HistoryDays = r.HistoryDays;
        s.DefaultLeadTimeDays = r.DefaultLeadTimeDays;
        s.OverstockDays = r.OverstockDays;
        s.RunTime = r.RunTime;
        s.AutoDraftPurchaseOrders = r.AutoDraftPurchaseOrders;
        s.AutoSubmitDrafts = r.AutoSubmitDrafts;
        s.UseAiExplanations = r.UseAiExplanations;
        await db.SaveChangesAsync(ct);
        return ToDto(s);
    }

    private static ForecastSettingsDto ToDto(ForecastSettings s) => new(s.ServiceLevelPercent, s.ReviewPeriodDays, s.HorizonDays, s.HistoryDays,
        s.DefaultLeadTimeDays, s.OverstockDays, s.RunTime, s.AutoDraftPurchaseOrders, s.AutoSubmitDrafts, s.UseAiExplanations, s.LastRunAt);

    // ================================================================== events (Ramadan, Eid, school season...)
    public async Task<IReadOnlyList<ForecastEventDto>> EventsAsync(CancellationToken ct)
        => await db.ForecastEvents.AsNoTracking().OrderByDescending(e => e.StartDate)
            .Select(e => new ForecastEventDto(e.Id, e.Name, e.StartDate, e.EndDate, e.UpliftPercent, e.CategoryId,
                e.CategoryId == null ? null : db.Categories.Where(c => c.Id == e.CategoryId).Select(c => c.Name).FirstOrDefault(), e.StoreId))
            .ToListAsync(ct);

    public async Task<ForecastEventDto> SaveEventAsync(Guid? id, SaveForecastEventRequest r, CancellationToken ct)
    {
        if (r.EndDate < r.StartDate) throw new BadRequestException("The end date is before the start date.");
        if (r.EndDate.DayNumber - r.StartDate.DayNumber > 120) throw new BadRequestException("An event can last at most 120 days.");
        if (r.StoreId is Guid sid) await storeAccess.EnsureCanAccessAsync(sid, ct);
        if (r.CategoryId is Guid cid && !await db.Categories.AnyAsync(c => c.Id == cid, ct)) throw new NotFoundException("Category", cid);

        var e = id is Guid eid ? await db.ForecastEvents.FirstOrDefaultAsync(x => x.Id == eid, ct) ?? throw new NotFoundException("Event", eid) : null;
        if (e is null) db.ForecastEvents.Add(e = new ForecastEvent { Id = Guid.NewGuid() });
        e.Name = r.Name.Trim();
        e.StartDate = r.StartDate;
        e.EndDate = r.EndDate;
        e.UpliftPercent = r.UpliftPercent;
        e.CategoryId = r.CategoryId;
        e.StoreId = r.StoreId;
        await db.SaveChangesAsync(ct);
        return (await EventsAsync(ct)).First(x => x.Id == e.Id);
    }

    public async Task DeleteEventAsync(Guid id, CancellationToken ct)
    {
        var e = await db.ForecastEvents.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Event", id);
        e.IsDeleted = true;
        await db.SaveChangesAsync(ct);
    }

    // ================================================================== supplier terms per item
    public async Task<IReadOnlyList<ProductSupplierDto>> ProductSuppliersAsync(Guid? variantId, Guid? supplierId, CancellationToken ct)
    {
        var q = db.ProductSuppliers.AsNoTracking().AsQueryable();
        if (variantId is Guid v) q = q.Where(x => x.VariantId == v);
        if (supplierId is Guid s) q = q.Where(x => x.SupplierId == s);
        return await q.Join(db.ProductVariants, x => x.VariantId, v => v.Id, (x, v) => new { x, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name })
            .OrderBy(x => x.Name).Take(1000)
            .Select(x => new ProductSupplierDto(x.x.Id, x.x.VariantId, x.Sku, x.Name, x.x.SupplierId, x.x.Supplier.Name, x.x.IsPreferred, x.x.SupplierSku,
                x.x.LastCost, x.x.MinOrderQuantity, x.x.PackSize, x.x.LeadTimeDays))
            .ToListAsync(ct);
    }

    public async Task<ProductSupplierDto> SaveProductSupplierAsync(SaveProductSupplierRequest r, CancellationToken ct)
    {
        if (!await db.ProductVariants.AnyAsync(v => v.Id == r.VariantId, ct)) throw new NotFoundException("Item", r.VariantId);
        if (!await db.Suppliers.AnyAsync(s => s.Id == r.SupplierId, ct)) throw new NotFoundException("Supplier", r.SupplierId);

        var e = await db.ProductSuppliers.FirstOrDefaultAsync(x => x.VariantId == r.VariantId && x.SupplierId == r.SupplierId, ct);
        if (e is null) db.ProductSuppliers.Add(e = new ProductSupplier { Id = Guid.NewGuid(), VariantId = r.VariantId, SupplierId = r.SupplierId });
        if (r.IsPreferred)
            await db.ProductSuppliers.Where(x => x.VariantId == r.VariantId && x.SupplierId != r.SupplierId && x.IsPreferred)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.IsPreferred, false), ct);
        e.IsPreferred = r.IsPreferred;
        e.SupplierSku = r.SupplierSku?.Trim();
        e.LastCost = r.LastCost;
        e.MinOrderQuantity = r.MinOrderQuantity;
        e.PackSize = r.PackSize;
        e.LeadTimeDays = r.LeadTimeDays;
        await db.SaveChangesAsync(ct);
        return (await ProductSuppliersAsync(r.VariantId, r.SupplierId, ct)).First();
    }

    public async Task DeleteProductSupplierAsync(Guid id, CancellationToken ct)
    {
        var e = await db.ProductSuppliers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Supplier term", id);
        e.IsDeleted = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Configured vs actual lead time per supplier, and how often deliveries arrived by the expected date.</summary>
    public async Task<IReadOnlyList<SupplierLeadTimeDto>> SupplierLeadTimesAsync(CancellationToken ct)
    {
        var learned = await runner.LearnedLeadTimesAsync(ct);
        var since = DateTime.UtcNow.AddDays(-365);
        var onTime = await db.GoodsReceipts.AsNoTracking().Where(g => g.PurchaseOrderId != null && g.ReceivedAt >= since)
            .Join(db.PurchaseOrders.Where(p => p.ExpectedDate != null), g => g.PurchaseOrderId!.Value, p => p.Id, (g, p) => new { p.Id, p.SupplierId, p.ExpectedDate, g.ReceivedAt })
            .ToListAsync(ct);
        var onTimeBySupplier = onTime.GroupBy(x => x.Id).Select(g => new { g.First().SupplierId, OnTime = g.Min(x => x.ReceivedAt) <= g.First().ExpectedDate!.Value.Date.AddDays(1) })
            .GroupBy(x => x.SupplierId).ToDictionary(g => g.Key, g => Math.Round(g.Count(x => x.OnTime) * 100m / g.Count(), 0));

        return (await db.Suppliers.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, s.LeadTimeDays }).ToListAsync(ct))
            .Select(s => new SupplierLeadTimeDto(s.Id, s.Name, s.LeadTimeDays,
                learned.TryGetValue(s.Id, out var l) ? l.Days : null, learned.TryGetValue(s.Id, out var l2) ? l2.Count : 0,
                onTimeBySupplier.TryGetValue(s.Id, out var ot) ? ot : null))
            .ToList();
    }

    // ================================================================== runs
    public async Task<ForecastRunDto> StartRunAsync(StartForecastRunRequest r, CancellationToken ct)
    {
        if (r.StoreId is Guid sid) await storeAccess.EnsureCanAccessAsync(sid, ct);
        else if (await storeAccess.GetAllowedStoreIdsAsync(ct) is not null)
            throw new ForbiddenException("Choose one of your stores; only owners can forecast all stores at once.");
        var run = await runner.QueueAsync(r.StoreId, me.UserName ?? "user", ct);
        return ToDto(run);
    }

    public async Task<IReadOnlyList<ForecastRunDto>> RunsAsync(int take, CancellationToken ct)
        => (await db.ForecastRuns.AsNoTracking().OrderByDescending(r => r.CreatedAt).Take(Math.Clamp(take, 1, 100)).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<ForecastRunDto> RunAsync(Guid id, CancellationToken ct)
        => ToDto(await db.ForecastRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Forecast run", id));

    private static ForecastRunDto ToDto(ForecastRun r) => new(r.Id, r.Status, r.StoreId, r.TriggeredBy, r.CreatedAt, r.StartedAt, r.CompletedAt, r.Items,
        r.Suggestions, r.CriticalSuggestions, r.DraftOrders, r.BacktestWapePercent, r.RealizedWapePercent, r.RealizedBiasPercent, r.RealizedDays, r.Error);

    // ================================================================== forecasts
    private async Task<IQueryable<ItemForecast>> ScopedForecastsAsync(Guid? storeId, CancellationToken ct)
    {
        var q = db.ItemForecasts.AsNoTracking();
        if (storeId is Guid s) { await storeAccess.EnsureCanAccessAsync(s, ct); return q.Where(f => f.StoreId == s); }
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        return allowed is null ? q : q.Where(f => allowed.Contains(f.StoreId));
    }

    /// <summary>risk: stockout (runs out within lead time + review) | overstock | lowConfidence | trendingUp | trendingDown.</summary>
    public async Task<PagedResult<ForecastListItemDto>> ListAsync(Guid? storeId, Guid? categoryId, string? search, string? abc, string? risk,
        string? sort, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var settings = await runner.SettingsAsync(ct);
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var today = ReportEngine.LocalToday(offset);

        var q = await ScopedForecastsAsync(storeId, ct);
        var rows = q.Join(db.ProductVariants, f => f.VariantId, v => v.Id, (f, v) => new { f, v });
        if (categoryId is Guid c) rows = rows.Where(x => x.v.Product.CategoryId == c);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            rows = rows.Where(x => x.v.Sku.Contains(term) || x.v.Product.Name.Contains(term) || (x.v.Name != null && x.v.Name.Contains(term)));
        }
        if (abc is "A" or "B" or "C") rows = rows.Where(x => x.f.AbcClass == abc);
        rows = risk switch
        {
            "stockout" => rows.Where(x => x.f.StockoutDate != null && x.f.StockoutDate <= today.AddDays(x.f.LeadTimeDays + settings.ReviewPeriodDays)),
            "overstock" => rows.Where(x => x.f.DaysOfCover > settings.OverstockDays),
            "lowConfidence" => rows.Where(x => x.f.LowConfidence),
            "trendingUp" => rows.Where(x => x.f.TrendPercent >= 20 && x.f.DailyAverage > 0),
            "trendingDown" => rows.Where(x => x.f.TrendPercent <= -20),
            null or "" => rows,
            _ => throw new BadRequestException("risk must be stockout, overstock, lowConfidence, trendingUp or trendingDown.")
        };
        rows = sort switch
        {
            "stockout" => rows.OrderBy(x => x.f.StockoutDate == null).ThenBy(x => x.f.StockoutDate),
            "cover" => rows.OrderBy(x => x.f.DaysOfCover == null).ThenBy(x => x.f.DaysOfCover),
            "trend" => rows.OrderByDescending(x => x.f.TrendPercent),
            "error" => rows.OrderByDescending(x => x.f.WapePercent),
            _ => rows.OrderByDescending(x => x.f.Next28)
        };

        var total = await rows.CountAsync(ct);
        var items = await rows.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new ForecastListItemDto(x.f.StoreId, db.Stores.Where(s => s.Id == x.f.StoreId).Select(s => s.Name).FirstOrDefault() ?? "",
                x.f.VariantId, x.v.Sku, x.v.Name == null ? x.v.Product.Name : x.v.Product.Name + " " + x.v.Name,
                x.v.Product.Category != null ? x.v.Product.Category.Name : null, x.f.AbcClass, x.f.Method, x.f.DailyAverage, x.f.Next7, x.f.Next28,
                x.f.TrendPercent, x.f.OnHand, x.f.OnOrder, x.f.DaysOfCover, x.f.StockoutDate, x.f.WapePercent, x.f.LowConfidence, x.f.IsIntermittent, x.f.GeneratedAt))
            .ToListAsync(ct);
        return new PagedResult<ForecastListItemDto>(items, page, pageSize, total);
    }

    /// <summary>Last 90 days of actual sales (with stock-out days marked) followed by the forecast and its 80% band.</summary>
    public async Task<ForecastDetailDto> DetailAsync(Guid storeId, Guid variantId, CancellationToken ct)
    {
        await storeAccess.EnsureCanAccessAsync(storeId, ct);
        var f = await db.ItemForecasts.AsNoTracking().FirstOrDefaultAsync(x => x.StoreId == storeId && x.VariantId == variantId, ct)
                ?? throw new NotFoundException("Forecast", $"{storeId}/{variantId}");
        var summary = await SummaryAsync(f, ct);
        var (offset, _) = await engine.TenantOffsetAsync(ct);

        // Actuals: last 90 days before the forecast start
        var from = f.StartDate.AddDays(-90);
        var fromUtc = from.ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
        var toUtc = f.StartDate.ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
        SaleStatus[] sold = [SaleStatus.Completed, SaleStatus.PartiallyReturned, SaleStatus.Returned];
        var actual = (await db.SaleLines.AsNoTracking().Where(l => l.VariantId == variantId)
                .Join(db.Sales.Where(s => s.StoreId == storeId && sold.Contains(s.Status) && s.CompletedAt >= fromUtc && s.CompletedAt < toUtc),
                    l => l.SaleId, s => s.Id, (l, s) => new { l.Quantity, Day = s.CompletedAt!.Value.AddMinutes(offset).Date })
                .GroupBy(x => x.Day).Select(g => new { g.Key, Qty = g.Sum(x => x.Quantity) }).ToListAsync(ct))
            .ToDictionary(x => DateOnly.FromDateTime(x.Key), x => x.Qty);

        var balances = await db.StockMovements.AsNoTracking().Where(m => m.StoreId == storeId && m.VariantId == variantId && m.Date >= fromUtc && m.Date < toUtc)
            .OrderBy(m => m.Date).Select(m => new { m.Date, m.Quantity, m.BalanceAfter }).ToListAsync(ct);
        var events = await db.ForecastEvents.AsNoTracking().Where(e => e.EndDate >= from && (e.StoreId == null || e.StoreId == storeId)).ToListAsync(ct);
        var category = await db.ProductVariants.Where(v => v.Id == variantId).Select(v => v.Product.CategoryId).FirstOrDefaultAsync(ct);
        string? EventOn(DateOnly d) => events.FirstOrDefault(e => d >= e.StartDate && d <= e.EndDate && (e.CategoryId == null || e.CategoryId == category))?.Name;

        var points = new List<ForecastPointDto>();
        var balance = balances.Count > 0 ? balances[0].BalanceAfter - balances[0].Quantity : (decimal?)null;
        var bi = 0;
        for (var d = from; d < f.StartDate; d = d.AddDays(1))
        {
            var dayEnd = d.AddDays(1).ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
            while (bi < balances.Count && balances[bi].Date < dayEnd) balance = balances[bi++].BalanceAfter;
            points.Add(new ForecastPointDto(d, actual.GetValueOrDefault(d), null, null, null, balance <= 0 && actual.GetValueOrDefault(d) == 0, EventOn(d)));
        }
        var daily = JsonSerializer.Deserialize<double[]>(f.DailyJson) ?? [];
        var low = JsonSerializer.Deserialize<double[]>(f.LowJson) ?? [];
        var high = JsonSerializer.Deserialize<double[]>(f.HighJson) ?? [];
        for (var i = 0; i < daily.Length; i++)
        {
            var d = f.StartDate.AddDays(i);
            points.Add(new ForecastPointDto(d, null, R(daily[i]), R(low.ElementAtOrDefault(i)), R(high.ElementAtOrDefault(i)), false, EventOn(d)));
        }

        var suggestion = (await SuggestionsAsync(storeId, null, ReorderStatus.Open, null, 1, 200, ct)).Items.FirstOrDefault(s => s.VariantId == variantId);
        return new ForecastDetailDto(summary, points, f.DailyStdDev, f.BiasPercent, f.HistoryDays, f.StockoutDaysExcluded, Explain(f, summary), suggestion);
    }

    private async Task<ForecastListItemDto> SummaryAsync(ItemForecast f, CancellationToken ct)
    {
        var v = await db.ProductVariants.AsNoTracking().Where(x => x.Id == f.VariantId)
            .Select(x => new { x.Sku, Name = x.Name == null ? x.Product.Name : x.Product.Name + " " + x.Name, Category = x.Product.Category != null ? x.Product.Category.Name : null })
            .FirstAsync(ct);
        var store = await db.Stores.AsNoTracking().Where(s => s.Id == f.StoreId).Select(s => s.Name).FirstAsync(ct);
        return new ForecastListItemDto(f.StoreId, store, f.VariantId, v.Sku, v.Name, v.Category, f.AbcClass, f.Method, f.DailyAverage, f.Next7, f.Next28,
            f.TrendPercent, f.OnHand, f.OnOrder, f.DaysOfCover, f.StockoutDate, f.WapePercent, f.LowConfidence, f.IsIntermittent, f.GeneratedAt);
    }

    private static decimal R(double v) => Math.Round((decimal)v, 2);

    /// <summary>Plain-language "how this forecast was made".</summary>
    private static List<string> Explain(ItemForecast f, ForecastListItemDto s)
    {
        var lines = new List<string>
        {
            f.Method switch
            {
                "seasonal" => "Method: recent level with a day-of-week pattern (chosen because it predicted the last 2 weeks best).",
                "holt" => "Method: recent level and trend with a day-of-week pattern (chosen because it predicted the last 2 weeks best).",
                "croston" => "Method: for items that sell on few days — average size of a sale divided by the usual gap between sales.",
                "moving-average" => "Method: average of the last 4 weeks.",
                _ => "No sales history yet, so no forecast."
            },
            $"Based on {f.HistoryDays} days of sales history" + (f.StockoutDaysExcluded > 0 ? $"; {f.StockoutDaysExcluded} out-of-stock days were filled in so they do not count as zero demand." : ".")
        };
        if (f.WapePercent is decimal w) lines.Add($"On the last 2 weeks of history it was off by {w:0.#}% on average" + (f.BiasPercent is decimal b && Math.Abs(b) >= 10 ? $" and tended to be {(b > 0 ? "too high" : "too low")}." : "."));
        if (Math.Abs(f.TrendPercent) >= 10) lines.Add($"The last 4 weeks sold {Math.Abs(f.TrendPercent):0}% {(f.TrendPercent > 0 ? "more" : "less")} than the 4 weeks before.");
        lines.Add($"Expected sales: {f.Next7:0.#} in the next 7 days, {f.Next28:0.#} in the next 28 days (the shaded band is the 80% range).");
        if (f.StockoutDate is DateOnly d) lines.Add($"At this rate the current stock of {f.OnHand:0.##} runs out around {d:dd MMM}.");
        lines.Add($"Reorder point {f.ReorderPoint:0.#} (demand during the {f.LeadTimeDays}-day lead time plus a buffer); order up to {f.OrderUpTo:0.#}.");
        if (f.LowConfidence) lines.Add("Low confidence: little or very uneven history. Check suggestions by hand.");
        lines.Add($"Class {s.AbcClass}: " + s.AbcClass switch { "A" => "top sellers by revenue (80% of sales).", "B" => "middle sellers.", _ => "slow or low-value sellers." });
        return lines;
    }

    /// <summary>Short AI explanation of one item's forecast and what to do (plain text when AI is not set up).</summary>
    public async Task<ExplanationDto> ExplainAsync(Guid storeId, Guid variantId, string? language, CancellationToken ct)
    {
        var detail = await DetailAsync(storeId, variantId, ct);
        var plain = string.Join(" ", detail.Explanation);
        if (!await ai.IsAvailableAsync(ct)) return new ExplanationDto(plain, false);
        var s = detail.Summary;
        var facts = $"Item {s.Name} ({s.Sku}) at {s.StoreName}. Class {s.AbcClass}. Average {s.DailyAverage:0.##}/day, next 7 days {s.Next7:0.#}, next 28 days {s.Next28:0.#}, " +
                    $"trend {s.TrendPercent:0}%. Stock {s.OnHand:0.##}, on order {s.OnOrder:0.##}, days of cover {s.DaysOfCover?.ToString("0.#") ?? "n/a"}, " +
                    $"runs out {s.StockoutDate?.ToString("yyyy-MM-dd") ?? "not within the horizon"}. Back-test error {s.WapePercent?.ToString("0.#") ?? "n/a"}%. " +
                    (detail.Suggestion is { } sg ? $"Suggested order {sg.SuggestedQuantity:0.##} from {sg.SupplierName ?? "no supplier"} ({sg.Urgency}). " : "No order suggested. ") +
                    "Notes: " + plain;
        try
        {
            var reply = await ai.CompleteAsync("forecast-explain",
                "Explain an item's sales forecast to a shop owner in 3-4 short sentences: what is expected, why, and what to do. Use only the facts given. No markdown. " +
                (language == "ur" ? "Write in simple Urdu (Urdu script)." : "Write in simple English."),
                [new AiMessage("user", facts)], json: false, maxTokens: 250, ct);
            return string.IsNullOrWhiteSpace(reply.Text) ? new ExplanationDto(plain, false) : new ExplanationDto(reply.Text.Trim(), true);
        }
        catch (BadRequestException ex)
        {
            log.LogInformation("Forecast explanation fell back to text: {Reason}", ex.Message);
            return new ExplanationDto(plain, false);
        }
    }

    // ================================================================== suggestions
    public async Task<PagedResult<ReorderSuggestionDto>> SuggestionsAsync(Guid? storeId, Guid? supplierId, ReorderStatus? status, ReorderUrgency? urgency,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var q = db.ReorderSuggestions.AsNoTracking().AsQueryable();
        if (storeId is Guid s) { await storeAccess.EnsureCanAccessAsync(s, ct); q = q.Where(x => x.StoreId == s); }
        else if (await storeAccess.GetAllowedStoreIdsAsync(ct) is { } allowed) q = q.Where(x => allowed.Contains(x.StoreId));
        if (supplierId is Guid sup) q = q.Where(x => x.SupplierId == sup);
        q = q.Where(x => x.Status == (status ?? ReorderStatus.Open));
        if (urgency is ReorderUrgency u) q = q.Where(x => x.Urgency == u);

        var canCost = me.UserId is Guid uid && await permissions.HasPermissionAsync(uid, Perms.ProductsViewCost, ct);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(x => x.Urgency).ThenBy(x => x.StockoutDate == null).ThenBy(x => x.StockoutDate)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Join(db.ProductVariants, x => x.VariantId, v => v.Id, (x, v) => new
            {
                x, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name,
                Store = db.Stores.Where(st => st.Id == x.StoreId).Select(st => st.Name).FirstOrDefault(),
                Supplier = db.Suppliers.Where(sp => sp.Id == x.SupplierId).Select(sp => sp.Name).FirstOrDefault(),
                Po = db.PurchaseOrders.Where(p => p.Id == x.PurchaseOrderId).Select(p => p.Number).FirstOrDefault()
            })
            .ToListAsync(ct);
        rows = rows.OrderByDescending(r => r.x.Urgency).ThenBy(r => r.x.StockoutDate == null).ThenBy(r => r.x.StockoutDate).ToList();
        return new PagedResult<ReorderSuggestionDto>(rows.Select(r =>
        {
            var x = r.x;
            var qty = x.ApprovedQuantity ?? x.SuggestedQuantity;
            return new ReorderSuggestionDto(x.Id, x.StoreId, r.Store ?? "", x.VariantId, r.Sku, r.Name, x.SupplierId, r.Supplier, x.OnHand, x.OnOrder,
                x.LeadTimeDays, x.LeadTimeSource, x.DemandDuringLeadTime, x.SafetyStock, x.ReorderPoint, x.OrderUpTo, x.SuggestedQuantity, x.ApprovedQuantity,
                canCost ? x.UnitCost : 0, canCost ? Math.Round(qty * x.UnitCost, 2) : 0, x.StockoutDate, x.Urgency, x.Status, x.Reason, x.PurchaseOrderId, r.Po,
                x.CreatedAt);
        }).ToList(), page, pageSize, total);
    }

    public async Task<ReorderSuggestionDto> UpdateSuggestionAsync(Guid id, UpdateSuggestionRequest r, CancellationToken ct)
    {
        var s = await OpenSuggestionAsync(id, ct);
        if (r.SupplierId is Guid sup)
        {
            if (!await db.Suppliers.AnyAsync(x => x.Id == sup && x.IsActive, ct)) throw new NotFoundException("Supplier", sup);
            s.SupplierId = sup;
        }
        s.ApprovedQuantity = r.ApprovedQuantity;
        await db.SaveChangesAsync(ct);
        return (await SuggestionsAsync(s.StoreId, null, ReorderStatus.Open, null, 1, 500, ct)).Items.First(x => x.Id == id);
    }

    public async Task<int> DismissAsync(DismissSuggestionsRequest r, CancellationToken ct)
    {
        var list = await db.ReorderSuggestions.Where(s => r.Ids.Contains(s.Id) && s.Status == ReorderStatus.Open).ToListAsync(ct);
        foreach (var s in list)
        {
            await storeAccess.EnsureCanAccessAsync(s.StoreId, ct);
            s.Status = ReorderStatus.Dismissed;
            s.DismissReason = r.Reason;
            s.DecidedAt = DateTime.UtcNow;
            s.DecidedByName = me.UserName;
        }
        await db.SaveChangesAsync(ct);
        return list.Count;
    }

    public async Task<CreatedOrdersDto> CreateOrdersAsync(CreateOrdersFromSuggestionsRequest r, CancellationToken ct)
    {
        var stores = await db.ReorderSuggestions.AsNoTracking().Where(s => r.SuggestionIds.Contains(s.Id)).Select(s => s.StoreId).Distinct().ToListAsync(ct);
        foreach (var st in stores) await storeAccess.EnsureCanAccessAsync(st, ct);
        return await runner.CreateOrdersAsync(r.SuggestionIds, r.Submit, r.Notes, ct);
    }

    private async Task<ReorderSuggestion> OpenSuggestionAsync(Guid id, CancellationToken ct)
    {
        var s = await db.ReorderSuggestions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Suggestion", id);
        await storeAccess.EnsureCanAccessAsync(s.StoreId, ct);
        if (s.Status != ReorderStatus.Open) throw new BadRequestException($"This suggestion is already {s.Status}.");
        return s;
    }

    /// <summary>Copies forecast reorder points into StockLevels, so the Phase 4 low-stock alerts and workflows follow demand.</summary>
    public async Task<ApplyReorderLevelsResultDto> ApplyReorderLevelsAsync(ApplyReorderLevelsRequest r, CancellationToken ct)
    {
        var q = await ScopedForecastsAsync(r.StoreId, ct);
        if (r.VariantIds is { Count: > 0 }) q = q.Where(f => r.VariantIds.Contains(f.VariantId));
        if (r.OnlyAbcA) q = q.Where(f => f.AbcClass == "A");
        var forecasts = await q.Where(f => f.DailyAverage > 0 && !f.LowConfidence).ToListAsync(ct);

        var terms = (await db.ProductSuppliers.AsNoTracking().Where(p => p.IsPreferred).ToListAsync(ct))
            .GroupBy(p => p.VariantId).ToDictionary(g => g.Key, g => g.First());
        int updated = 0, skipped = 0;
        foreach (var chunk in forecasts.Chunk(500))
        {
            var keys = chunk.Select(f => f.VariantId).ToList();
            var levels = await db.StockLevels.Where(l => keys.Contains(l.VariantId)).ToListAsync(ct);
            foreach (var f in chunk)
            {
                var level = levels.FirstOrDefault(l => l.StoreId == f.StoreId && l.VariantId == f.VariantId);
                if (level is null) { skipped++; continue; }
                var t = terms.GetValueOrDefault(f.VariantId);
                level.ReorderLevel = Math.Ceiling(f.ReorderPoint);
                level.ReorderQuantity = (decimal)ForecastMath.RoundOrder((double)(f.OrderUpTo - f.ReorderPoint), (double)(t?.MinOrderQuantity ?? 0), (double)(t?.PackSize ?? 1));
                updated++;
            }
            await db.SaveChangesAsync(ct);
        }
        return new ApplyReorderLevelsResultDto(updated, skipped + await q.CountAsync(f => f.DailyAverage <= 0 || f.LowConfidence, ct));
    }

    // ================================================================== risks
    public async Task<IReadOnlyList<StockoutRiskDto>> StockoutRisksAsync(Guid? storeId, int withinDays, CancellationToken ct)
    {
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var today = ReportEngine.LocalToday(offset);
        var until = today.AddDays(Math.Clamp(withinDays, 1, 90));
        var q = await ScopedForecastsAsync(storeId, ct);
        var rows = await q.Where(f => f.StockoutDate != null && f.StockoutDate <= until && f.DailyAverage > 0)
            .Join(db.ProductVariants, f => f.VariantId, v => v.Id, (f, v) => new
            {
                f, v.Sku, v.SalePrice, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name,
                Store = db.Stores.Where(s => s.Id == f.StoreId).Select(s => s.Name).FirstOrDefault()
            })
            .OrderBy(x => x.f.StockoutDate).ThenBy(x => x.f.AbcClass).Take(500).ToListAsync(ct);
        return rows.Select(x =>
        {
            var daysLeft = x.f.StockoutDate!.Value.DayNumber - today.DayNumber;
            var gap = Math.Max(0, x.f.LeadTimeDays - daysLeft);
            var inTime = x.f.OnOrder > 0 || daysLeft >= x.f.LeadTimeDays;
            return new StockoutRiskDto(x.f.StoreId, x.Store ?? "", x.f.VariantId, x.Sku, x.Name, x.f.AbcClass, x.f.OnHand, x.f.OnOrder, x.f.DailyAverage,
                x.f.StockoutDate.Value, daysLeft, x.f.LeadTimeDays, inTime, inTime ? 0 : Math.Round(gap * x.f.DailyAverage * x.SalePrice, 0));
        }).ToList();
    }

    /// <summary>Batches that will not sell before expiry at the forecast rate (first-expiry-first-out).</summary>
    public async Task<IReadOnlyList<ExpiryRiskDto>> ExpiryRisksAsync(Guid? storeId, int withinDays, CancellationToken ct)
    {
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var today = ReportEngine.LocalToday(offset);
        var until = today.AddDays(Math.Clamp(withinDays, 1, 365));
        IReadOnlyList<Guid>? allowed = storeId is Guid sid ? [sid] : await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (storeId is Guid s1) await storeAccess.EnsureCanAccessAsync(s1, ct);

        var bq = db.StockBatches.AsNoTracking().Where(b => b.Quantity > 0 && b.ExpiryDate != null);
        if (allowed is not null) bq = bq.Where(b => allowed.Contains(b.StoreId));
        var expiringKeys = await bq.Where(b => b.ExpiryDate <= until).Select(b => new { b.StoreId, b.VariantId }).Distinct().ToListAsync(ct);
        if (expiringKeys.Count == 0) return [];
        var variantIds = expiringKeys.Select(k => k.VariantId).Distinct().ToList();

        var batches = await bq.Where(b => variantIds.Contains(b.VariantId)).OrderBy(b => b.ExpiryDate).ToListAsync(ct);
        var forecasts = await db.ItemForecasts.AsNoTracking().Where(f => variantIds.Contains(f.VariantId)).ToListAsync(ct);
        var names = await db.ProductVariants.AsNoTracking().Where(v => variantIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => new { v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name }, ct);
        var stores = await db.Stores.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        var result = new List<ExpiryRiskDto>();
        foreach (var key in expiringKeys)
        {
            var f = forecasts.FirstOrDefault(x => x.StoreId == key.StoreId && x.VariantId == key.VariantId);
            double[] daily = f is null ? [] : JsonSerializer.Deserialize<double[]>(f.DailyJson) ?? [];
            var avg = f is null ? 0 : (double)f.DailyAverage;
            double Demand(int fromDay, int toDay) // [fromDay, toDay)
            {
                var sum = 0.0;
                for (var d = Math.Max(0, fromDay); d < toDay; d++) sum += d < daily.Length ? daily[d] : avg;
                return sum;
            }

            var consumed = 0.0; // demand already taken by earlier-expiring batches
            foreach (var b in batches.Where(x => x.StoreId == key.StoreId && x.VariantId == key.VariantId))
            {
                var daysLeft = b.ExpiryDate!.Value.DayNumber - today.DayNumber;
                var canSell = Math.Max(0, Demand(0, Math.Max(0, daysLeft)) - consumed);
                var sells = Math.Min((double)b.Quantity, canSell);
                consumed += sells;
                var atRisk = (double)b.Quantity - sells;
                if (b.ExpiryDate > until || atRisk < 0.5) continue;

                // Another store selling it faster is a transfer candidate.
                var other = forecasts.Where(x => x.VariantId == b.VariantId && x.StoreId != b.StoreId && x.DailyAverage * Math.Max(1, daysLeft - 2) > x.OnHand)
                    .OrderByDescending(x => x.DailyAverage).FirstOrDefault();
                var suggestion = daysLeft <= 0 ? "Expired: remove from sale and write off or return to the supplier."
                    : other is not null ? $"Transfer to {stores.GetValueOrDefault(other.StoreId)}, which sells about {other.DailyAverage:0.#} a day."
                    : daysLeft <= 14 ? "Mark down now or ask the supplier to take it back."
                    : "Put on promotion or bundle it to sell faster.";
                var n = names.GetValueOrDefault(b.VariantId);
                result.Add(new ExpiryRiskDto(b.StoreId, stores.GetValueOrDefault(b.StoreId) ?? "", b.VariantId, n?.Sku ?? "", n?.Name ?? "", b.BatchNo,
                    b.ExpiryDate.Value, daysLeft, b.Quantity, Math.Round((decimal)sells, 2), Math.Round((decimal)atRisk, 2), Math.Round((decimal)atRisk * b.UnitCost, 0), suggestion));
            }
        }
        return result.OrderBy(r => r.ExpiryDate).ThenByDescending(r => r.AtRiskValue).ToList();
    }

    public async Task<IReadOnlyList<OverstockDto>> OverstockAsync(Guid? storeId, CancellationToken ct)
    {
        var settings = await runner.SettingsAsync(ct);
        var q = await ScopedForecastsAsync(storeId, ct);
        var days = settings.OverstockDays;
        var rows = await q.Where(f => f.OnHand > 0 && (f.DaysOfCover > days || f.DailyAverage == 0))
            .Join(db.ProductVariants, f => f.VariantId, v => v.Id, (f, v) => new
            {
                f, v.Sku, v.CostPrice, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name,
                Store = db.Stores.Where(s => s.Id == f.StoreId).Select(s => s.Name).FirstOrDefault()
            })
            .ToListAsync(ct);
        return rows.Select(x =>
            {
                var excess = Math.Max(0, x.f.OnHand - x.f.DailyAverage * days);
                return new OverstockDto(x.f.StoreId, x.Store ?? "", x.f.VariantId, x.Sku, x.Name, x.f.OnHand, x.f.DailyAverage, x.f.DaysOfCover,
                    Math.Round(excess, 2), Math.Round(excess * x.CostPrice, 0));
            })
            .Where(x => x.ExcessQuantity > 0).OrderByDescending(x => x.ExcessValue).Take(500).ToList();
    }

    /// <summary>Move stock from a store with plenty to a store that will run out (cheaper and faster than a new order).</summary>
    public async Task<IReadOnlyList<TransferSuggestionDto>> TransferSuggestionsAsync(CancellationToken ct)
    {
        var q = await ScopedForecastsAsync(null, ct);
        var all = await q.Where(f => f.DailyAverage > 0 || f.OnHand > 0).ToListAsync(ct);
        var stores = await db.Stores.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var result = new List<(ItemForecast From, ItemForecast To, decimal Qty)>();
        foreach (var g in all.GroupBy(f => f.VariantId).Where(g => g.Count() > 1))
        {
            var needy = g.Where(f => f.DailyAverage > 0 && f.OnHand + f.OnOrder < f.ReorderPoint).OrderBy(f => f.StockoutDate ?? DateOnly.MaxValue).ToList();
            var donors = g.Where(f => f.DaysOfCover is null or > 60 && f.OnHand > 0).OrderByDescending(f => f.DaysOfCover ?? 9999).ToList();
            foreach (var to in needy)
                foreach (var from in donors)
                {
                    var spare = from.OnHand - from.DailyAverage * 45 - result.Where(r => r.From == from).Sum(r => r.Qty);
                    var need = to.OrderUpTo - to.OnHand - to.OnOrder;
                    var qty = Math.Floor(Math.Min(spare, need));
                    if (qty < 1) continue;
                    result.Add((from, to, qty));
                    break;
                }
        }
        var ids = result.Select(r => r.To.VariantId).Distinct().ToList();
        var names = await db.ProductVariants.AsNoTracking().Where(v => ids.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => new { v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name }, ct);
        return result.Select(r => new TransferSuggestionDto(r.To.VariantId, names[r.To.VariantId].Sku, names[r.To.VariantId].Name,
                r.From.StoreId, stores.GetValueOrDefault(r.From.StoreId) ?? "", r.To.StoreId, stores.GetValueOrDefault(r.To.StoreId) ?? "", r.Qty,
                r.From.DaysOfCover ?? 9999, r.To.DaysOfCover ?? 0, r.To.StockoutDate))
            .OrderBy(t => t.ToStockoutDate ?? DateOnly.MaxValue).ToList();
    }

    // ================================================================== accuracy + overview
    public async Task<ForecastAccuracyDto> AccuracyAsync(Guid? storeId, CancellationToken ct)
    {
        var runs = await RunsAsync(30, ct);
        var q = await ScopedForecastsAsync(storeId, ct);
        var byMethod = await q.GroupBy(f => f.Method)
            .Select(g => new MethodAccuracyDto(g.Key, g.Count(), g.Average(f => f.WapePercent))).ToListAsync(ct);
        var byClass = await q.GroupBy(f => f.AbcClass).OrderBy(g => g.Key)
            .Select(g => new ClassAccuracyDto(g.Key, g.Count(), g.Average(f => f.WapePercent), g.Sum(f => f.Next28))).ToListAsync(ct);
        return new ForecastAccuracyDto(runs, byMethod.Select(m => m with { AverageWapePercent = m.AverageWapePercent is decimal a ? Math.Round(a, 1) : null }).ToList(),
            byClass.Select(c => c with { AverageWapePercent = c.AverageWapePercent is decimal a ? Math.Round(a, 1) : null }).ToList());
    }

    public async Task<ForecastOverviewDto> OverviewAsync(Guid? storeId, CancellationToken ct)
    {
        var settings = await runner.SettingsAsync(ct);
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var today = ReportEngine.LocalToday(offset);
        var q = await ScopedForecastsAsync(storeId, ct);
        var items = await q.CountAsync(ct);
        var stockouts = await q.CountAsync(f => f.StockoutDate != null && f.StockoutDate <= today.AddDays(f.LeadTimeDays) && f.OnOrder == 0, ct);

        var open = (await SuggestionsAsync(storeId, null, ReorderStatus.Open, null, 1, 500, ct)).Items;
        var expiry = await ExpiryRisksAsync(storeId, 60, ct);
        var over = await OverstockAsync(storeId, ct);
        var lastRun = await db.ForecastRuns.AsNoTracking().Where(r => r.Status == ForecastRunStatus.Completed).OrderByDescending(r => r.CompletedAt).FirstOrDefaultAsync(ct);
        return new ForecastOverviewDto(settings.LastRunAt, items, stockouts, open.Count, open.Sum(s => s.OrderValue), open.Count(s => s.Urgency == ReorderUrgency.Critical),
            expiry.Count, expiry.Sum(e => e.AtRiskValue), over.Count, over.Sum(o => o.ExcessValue), lastRun?.BacktestWapePercent, lastRun?.RealizedWapePercent);
    }
}
