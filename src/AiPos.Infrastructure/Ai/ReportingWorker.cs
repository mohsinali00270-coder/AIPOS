using System.Globalization;
using System.Text.Json;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Reporting;
using AiPos.Infrastructure.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Ai;

/// <summary>
/// Every 5 minutes, per tenant: after the tenant's briefing time (local) it scans yesterday for anomalies and margin
/// leaks and sends the daily briefing; it also delivers scheduled saved reports when they fall due.
/// </summary>
public sealed class ReportingWorker(IServiceScopeFactory scopes, ILogger<ReportingWorker> log) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); // let the app finish starting
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                List<Guid> tenants;
                using (var scope = scopes.CreateScope())
                    tenants = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Tenants.AsNoTracking()
                        .Where(t => t.IsActive && !t.IsDeleted).Select(t => t.Id).ToListAsync(stoppingToken);

                foreach (var tenantId in tenants)
                {
                    await RunForTenantAsync(tenantId, "briefing", (sp, ct) => DailyAsync(sp, ct), stoppingToken);
                    await RunForTenantAsync(tenantId, "scheduled reports", (sp, ct) => ScheduledReportsAsync(sp, ct), stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Reporting worker cycle failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunForTenantAsync(Guid tenantId, string job, Func<IServiceProvider, CancellationToken, Task> work, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantScope>().UseTenant(tenantId);
        try { await work(scope.ServiceProvider, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Reporting job '{Job}' failed for tenant {Tenant}", job, tenantId);
        }
    }

    // ------------------------------------------------------------------ daily scan + briefing
    private static async Task DailyAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var engine = sp.GetRequiredService<ReportEngine>();
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var localNow = DateTime.UtcNow.AddMinutes(offset);

        var settings = await db.TenantAiSettings.FirstOrDefaultAsync(ct);
        if (settings is null)
        {
            settings = new AiSettings { Id = Guid.NewGuid(), Provider = AiProvider.None, IsEnabled = true };
            db.TenantAiSettings.Add(settings);
            await db.SaveChangesAsync(ct);
        }

        var at = TimeOnly.TryParseExact(settings.BriefingTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : new TimeOnly(8, 0);
        if (TimeOnly.FromDateTime(localNow) < at) return;
        var today = DateOnly.FromDateTime(localNow);
        if (settings.LastBriefingAt is DateTime last && DateOnly.FromDateTime(last.AddMinutes(offset)) >= today) return;

        // Mark first, so a failure does not make every 5-minute tick retry (and spend AI tokens) all day.
        settings.LastBriefingAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var insights = sp.GetRequiredService<InsightsService>();
        await insights.ScanAsync(today.AddDays(-1), ct);
        settings.LastInsightsRunAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var briefing = await insights.BriefingAsync(today.AddDays(-1), useAi: settings.IsEnabled, save: true, ct);
        if (briefing.Transactions == 0 && briefing.LowStockItems == 0 && briefing.PendingApprovals == 0) return; // nothing to say

        var notifications = sp.GetRequiredService<NotificationService>();
        var users = await notifications.ResolveUsersAsync([Application.Common.DefaultRoles.Owner, Application.Common.DefaultRoles.StoreManager], null, null, ct);
        await notifications.SendAsync(users, [NotificationChannel.InApp], $"Daily briefing — {briefing.Date:dd MMM}", briefing.Narrative,
            "Insight", null, ct, "/dashboard");
    }

    // ------------------------------------------------------------------ scheduled saved reports
    private static async Task ScheduledReportsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var engine = sp.GetRequiredService<ReportEngine>();
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var localNow = DateTime.UtcNow.AddMinutes(offset);

        var reports = await db.SavedReports.Where(r => r.Frequency != ReportFrequency.None && r.ScheduleTime != null).ToListAsync(ct);
        foreach (var report in reports)
        {
            if (!TimeOnly.TryParseExact(report.ScheduleTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            if (report.Frequency == ReportFrequency.Weekly && localNow.DayOfWeek != report.ScheduleDay) continue;
            var dueLocal = DateOnly.FromDateTime(localNow).ToDateTime(at);
            if (localNow < dueLocal) continue;
            var dueUtc = dueLocal.AddMinutes(-offset);
            if (report.LastRunAt >= dueUtc) continue;

            report.LastRunAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await DeliverAsync(sp, report, ct);
        }
    }

    public static async Task DeliverAsync(IServiceProvider sp, SavedReport report, CancellationToken ct)
    {
        var engine = sp.GetRequiredService<ReportEngine>();
        var notifications = sp.GetRequiredService<NotificationService>();
        var permissions = sp.GetRequiredService<IPermissionService>();

        var spec = SavedReportService.Spec(report);
        var result = await engine.RunAsync(spec, report.Name, ct);

        // Only send to people who could run this report themselves.
        var def = SemanticCatalog.Find(spec.Dataset)!;
        var needsCost = def.Measures.Any(m => m.NeedsCost && spec.Measures.Contains(m.Key));
        List<string> roles = report.RecipientRoleNamesJson is null ? [] : JsonSerializer.Deserialize<List<string>>(report.RecipientRoleNamesJson) ?? [];
        var candidates = await notifications.ResolveUsersAsync(roles, null, null, ct);
        if (report.OwnerUserId is Guid owner && !candidates.Contains(owner)) candidates.Add(owner);
        var recipients = new List<Guid>();
        foreach (var u in candidates)
            if (await permissions.HasPermissionAsync(u, def.Permission, ct) && (!needsCost || await permissions.HasPermissionAsync(u, Application.Common.Perms.ProductsViewCost, ct)))
                recipients.Add(u);

        List<NotificationChannel> channels = report.ChannelsJson is null ? [NotificationChannel.InApp]
            : JsonSerializer.Deserialize<List<NotificationChannel>>(report.ChannelsJson) ?? [NotificationChannel.InApp];
        await notifications.SendAsync(recipients, channels, result.Title, ReportExporter.ToText(result, 15), "SavedReport", report.Id, ct,
            $"/reports/saved/{report.Id}");
    }
}
