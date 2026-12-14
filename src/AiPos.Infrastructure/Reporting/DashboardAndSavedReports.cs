using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Ai;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Reporting;

/// <summary>Owner/manager dashboard (7.2): today's KPIs vs the same weekday last week, trend, busy hours, top items, alerts and pinned reports.</summary>
public sealed class DashboardService(
    AppDbContext db,
    ReportEngine engine,
    ICurrentUser me,
    IStoreAccess storeAccess,
    IPermissionService permissions,
    SavedReportService saved)
{
    public async Task<DashboardDto> GetAsync(Guid? storeId, DateOnly? date, CancellationToken ct)
    {
        if (storeId is Guid sid) await storeAccess.EnsureCanAccessAsync(sid, ct);
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var day = date ?? ReportEngine.LocalToday(offset);
        var stores = storeId is Guid s ? new List<Guid> { s } : null;
        var canCost = await HasAsync(Perms.ProductsViewCost, ct);

        QuerySpec Spec(string dataset, List<string> measures, List<string>? dims, DateOnly from, DateOnly to, int limit = 100, List<SortSpec>? sort = null)
            => new(dataset, measures, dims, null, null, new TimeRangeSpec(null, from, to), stores, sort, limit, null);

        // ---- KPIs: today vs same weekday last week
        var kpiMeasures = new List<string> { "netSales", "transactions", "averageBasket", "discounts", "quantity" };
        if (canCost) kpiMeasures.Add("profit");
        var now = await engine.RunAsync(Spec("sales", kpiMeasures, null, day, day), "Today", ct);
        var before = await engine.RunAsync(Spec("sales", kpiMeasures, null, day.AddDays(-7), day.AddDays(-7)), "Same day last week", ct);
        var returns = await TryAsync(() => engine.RunAsync(Spec("returns", ["refundTotal"], null, day, day), "Returns", ct));
        var voids = await TryAsync(() => engine.RunAsync(Spec("bills", ["voids"], null, day, day), "Voids", ct));

        var kpis = now.Columns.Select(c =>
        {
            var v = ReportEngine.ToDecimal(now.Totals[c.Key]);
            var p = ReportEngine.ToDecimal(before.Totals[c.Key]);
            return new KpiDto(c.Key, c.Label, v ?? 0, p ?? 0, p is null or 0 ? null : Math.Round(((v ?? 0) - p.Value) / Math.Abs(p.Value) * 100, 1), c.Format);
        }).ToList();
        if (returns is not null) kpis.Add(new KpiDto("refunds", "Refunds", ReportEngine.ToDecimal(returns.Totals["refundTotal"]) ?? 0, null, null, "money"));
        if (voids is not null) kpis.Add(new KpiDto("voids", "Voided bills", ReportEngine.ToDecimal(voids.Totals["voids"]) ?? 0, null, null, "number"));

        var trend = await engine.RunAsync(Spec("sales", ["netSales", "transactions"], ["date"], day.AddDays(-29), day), "Last 30 days", ct);
        var byHour = await engine.RunAsync(Spec("sales", ["netSales", "transactions"], ["hour"], day, day), "Today by hour", ct);
        var top = await engine.RunAsync(Spec("sales", ["netSales", "quantity"], ["item"], day, day, 10), "Top items today", ct);
        var payments = await TryAsync(() => engine.RunAsync(Spec("payments", ["amount"], ["method"], day, day), "Payments today", ct))
                       ?? Empty("Payments today");

        // ---- alert counters
        var allowed = stores ?? (await storeAccess.GetAllowedStoreIdsAsync(ct))?.ToList();
        var levels = db.StockLevels.AsNoTracking();
        if (allowed is not null) levels = levels.Where(l => allowed.Contains(l.StoreId));
        var lowStock = await levels.CountAsync(l => l.ReorderLevel > 0 && l.Quantity <= l.ReorderLevel, ct);

        var soon = day.AddDays(30);
        var batches = db.StockBatches.AsNoTracking().Where(b => b.Quantity > 0 && b.ExpiryDate != null && b.ExpiryDate <= soon);
        if (allowed is not null) batches = batches.Where(b => allowed.Contains(b.StoreId));
        var expiring = await batches.CountAsync(ct);

        var shifts = db.Shifts.AsNoTracking().Where(x => x.Status == ShiftStatus.Open);
        if (allowed is not null) shifts = shifts.Where(x => allowed.Contains(x.StoreId));
        var openShifts = await shifts.CountAsync(ct);

        var pending = await db.ApprovalRequests.AsNoTracking().CountAsync(a => a.Status == ApprovalStatus.Pending, ct);
        var insights = db.Insights.AsNoTracking().Where(i => !i.IsDismissed && i.Date >= day.AddDays(-7) && i.Type != InsightType.Briefing);
        if (allowed is not null) insights = insights.Where(i => i.StoreId == null || allowed.Contains(i.StoreId.Value));
        var openInsights = await insights.CountAsync(ct);

        decimal? receivables = await HasAsync("Customers.View", ct) ? await db.Customers.Where(c => c.Balance > 0).SumAsync(c => c.Balance, ct) : null;
        decimal? payables = await HasAsync("Suppliers.View", ct) ? await db.Suppliers.Where(x => x.Balance > 0).SumAsync(x => x.Balance, ct) : null;

        var pinned = await saved.PinnedAsync(storeId, ct);
        return new DashboardDto(day, storeId, kpis, trend, byHour, top, payments, lowStock, expiring, pending, openShifts, openInsights,
            receivables, payables, pinned);
    }

    private static async Task<ReportResultDto?> TryAsync(Func<Task<ReportResultDto>> run)
    {
        try { return await run(); }
        catch (ForbiddenException) { return null; }
    }

    private static ReportResultDto Empty(string title)
        => new(title, [], [], new Dictionary<string, object?>(), null, new ChartSuggestionDto("table", null, []), ["Not available with your permissions."], false, 0, null, null);

    private async Task<bool> HasAsync(string p, CancellationToken ct) => me.UserId is Guid u && await permissions.HasPermissionAsync(u, p, ct);
}

/// <summary>Saved, pinned and scheduled reports (7.1/7.2). Shared reports are visible to everyone with Reports.View.</summary>
public sealed class SavedReportService(AppDbContext db, ICurrentUser me, ReportEngine engine, IPermissionService permissions)
{
    public async Task<IReadOnlyList<SavedReportDto>> ListAsync(CancellationToken ct)
    {
        var list = await db.SavedReports.AsNoTracking().Where(r => r.OwnerUserId == null || r.OwnerUserId == me.UserId)
            .OrderBy(r => r.Name).ToListAsync(ct);
        return list.Select(ToDto).ToList();
    }

    public async Task<SavedReportDto> GetAsync(Guid id, CancellationToken ct) => ToDto(await FindVisibleAsync(id, ct));

    public Task<SavedReport> EntityAsync(Guid id, CancellationToken ct) => FindVisibleAsync(id, ct);

    public async Task<SavedReportDto> CreateAsync(SaveReportRequest r, Guid? sourceQueryId, CancellationToken ct)
    {
        await ValidateAsync(r, ct);
        var e = new SavedReport { Id = Guid.NewGuid(), SourceQueryId = sourceQueryId };
        Apply(e, r);
        db.SavedReports.Add(e);
        await db.SaveChangesAsync(ct);
        return ToDto(e);
    }

    public async Task<SavedReportDto> UpdateAsync(Guid id, SaveReportRequest r, CancellationToken ct)
    {
        var e = await FindEditableAsync(id, ct);
        await ValidateAsync(r, ct);
        Apply(e, r);
        await db.SaveChangesAsync(ct);
        return ToDto(e);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var e = await FindEditableAsync(id, ct);
        e.IsDeleted = true;
        await db.SaveChangesAsync(ct);
    }

    public async Task<ReportResultDto> RunAsync(Guid id, RunReportRequest? r, CancellationToken ct)
    {
        var e = await FindVisibleAsync(id, ct);
        var spec = Spec(e);
        if (r is not null)
            spec = spec with
            {
                TimeRange = r.TimeRange ?? spec.TimeRange,
                StoreIds = r.StoreId is Guid s ? [s] : spec.StoreIds,
                Limit = r.Limit ?? spec.Limit
            };
        return await engine.RunAsync(spec, e.Name, ct);
    }

    public async Task<IReadOnlyList<PinnedReportDto>> PinnedAsync(Guid? storeId, CancellationToken ct)
    {
        var pins = await db.SavedReports.AsNoTracking()
            .Where(r => r.PinnedToDashboard && (r.OwnerUserId == null || r.OwnerUserId == me.UserId))
            .OrderBy(r => r.DashboardOrder).ThenBy(r => r.Name).Take(12).ToListAsync(ct);
        var list = new List<PinnedReportDto>();
        foreach (var p in pins)
        {
            try
            {
                var spec = Spec(p);
                if (storeId is Guid s) spec = spec with { StoreIds = [s] };
                list.Add(new PinnedReportDto(p.Id, p.Name, p.ChartType, await engine.RunAsync(spec, p.Name, ct), null));
            }
            catch (Exception ex) when (ex is BadRequestException or ForbiddenException)
            {
                list.Add(new PinnedReportDto(p.Id, p.Name, p.ChartType, null, ex.Message));
            }
        }
        return list;
    }

    // ------------------------------------------------------------------ helpers
    public static QuerySpec Spec(SavedReport e) => JsonSerializer.Deserialize<QuerySpec>(e.SpecJson, AiQueryService.Json)!;

    private async Task ValidateAsync(SaveReportRequest r, CancellationToken ct)
    {
        if (r.IsShared && !(me.IsOwner || (me.UserId is Guid u && await permissions.HasPermissionAsync(u, "Reports.Create", ct))))
            throw new ForbiddenException("Sharing reports needs Reports.Create.");
        if (r.Frequency != ReportFrequency.None)
        {
            if (string.IsNullOrWhiteSpace(r.ScheduleTime)) throw new BadRequestException("Choose a time for the schedule.");
            if (r.Frequency == ReportFrequency.Weekly && r.ScheduleDay is null) throw new BadRequestException("Choose a day for the weekly schedule.");
            if (r.RecipientRoleNames is not { Count: > 0 }) throw new BadRequestException("Choose at least one role to receive the report.");
        }
        // Validate the spec once now (dataset, fields, permissions) so broken reports are never saved.
        await engine.RunAsync(r.Spec with { Limit = 1 }, r.Name, ct);
    }

    private void Apply(SavedReport e, SaveReportRequest r)
    {
        e.Name = r.Name.Trim();
        e.Description = r.Description;
        e.SpecJson = JsonSerializer.Serialize(r.Spec, AiQueryService.Json);
        e.ChartType = r.ChartType;
        e.OwnerUserId = r.IsShared ? null : me.UserId;
        e.PinnedToDashboard = r.PinnedToDashboard;
        e.DashboardOrder = r.DashboardOrder;
        e.Frequency = r.Frequency;
        e.ScheduleTime = r.Frequency == ReportFrequency.None ? null : r.ScheduleTime;
        e.ScheduleDay = r.Frequency == ReportFrequency.Weekly ? r.ScheduleDay : null;
        e.RecipientRoleNamesJson = r.RecipientRoleNames is { Count: > 0 } ? JsonSerializer.Serialize(r.RecipientRoleNames) : null;
        e.ChannelsJson = r.Channels is { Count: > 0 } ? JsonSerializer.Serialize(r.Channels) : null;
    }

    private async Task<SavedReport> FindVisibleAsync(Guid id, CancellationToken ct)
        => await db.SavedReports.FirstOrDefaultAsync(r => r.Id == id && (r.OwnerUserId == null || r.OwnerUserId == me.UserId), ct)
           ?? throw new NotFoundException("Saved report", id);

    private async Task<SavedReport> FindEditableAsync(Guid id, CancellationToken ct)
    {
        var e = await FindVisibleAsync(id, ct);
        if (e.OwnerUserId is null && !(me.IsOwner || (me.UserId is Guid u && await permissions.HasPermissionAsync(u, "Reports.Edit", ct))))
            throw new ForbiddenException("Changing shared reports needs Reports.Edit.");
        return e;
    }

    private SavedReportDto ToDto(SavedReport e) => new(
        e.Id, e.Name, e.Description, Spec(e), e.ChartType, e.OwnerUserId is null, e.OwnerUserId == me.UserId, e.PinnedToDashboard, e.DashboardOrder,
        e.Frequency, e.ScheduleTime, e.ScheduleDay,
        e.RecipientRoleNamesJson is null ? [] : JsonSerializer.Deserialize<List<string>>(e.RecipientRoleNamesJson) ?? [],
        e.ChannelsJson is null ? [] : JsonSerializer.Deserialize<List<NotificationChannel>>(e.ChannelsJson) ?? [],
        e.LastRunAt);
}
