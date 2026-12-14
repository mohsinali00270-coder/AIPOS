using System.Globalization;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Reporting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Forecasting;

/// <summary>
/// Every minute: runs queued forecast runs (started from the API), and once a day per tenant — after its run time
/// (default 02:00 local) — queues and runs the nightly forecast. Runs left "Running" by a restart are marked failed.
/// </summary>
public sealed class ForecastWorker(IServiceScopeFactory scopes, ILogger<ForecastWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                List<Guid> tenants;
                using (var scope = scopes.CreateScope())
                    tenants = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Tenants.AsNoTracking()
                        .Where(t => t.IsActive).Select(t => t.Id).ToListAsync(stoppingToken);
                foreach (var tenantId in tenants)
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    await TenantAsync(tenantId, stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Forecast worker cycle failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task TenantAsync(Guid tenantId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<ITenantScope>().UseTenant(tenantId);
        var db = sp.GetRequiredService<AppDbContext>();
        var runner = sp.GetRequiredService<ForecastRunner>();
        try
        {
            // Runs interrupted by a restart
            var stale = DateTime.UtcNow.AddHours(-3);
            await db.ForecastRuns.Where(r => r.Status == ForecastRunStatus.Running && r.StartedAt < stale)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, ForecastRunStatus.Failed).SetProperty(r => r.Error, "Interrupted (the server restarted)."), ct);

            var queued = await db.ForecastRuns.Where(r => r.Status == ForecastRunStatus.Queued).OrderBy(r => r.CreatedAt).Select(r => r.Id).FirstOrDefaultAsync(ct);
            if (queued != Guid.Empty)
            {
                await runner.ExecuteAsync(queued, ct);
                return;
            }

            // Nightly run
            var settings = await runner.SettingsAsync(ct);
            var (offset, _) = await sp.GetRequiredService<ReportEngine>().TenantOffsetAsync(ct);
            var localNow = DateTime.UtcNow.AddMinutes(offset);
            var at = TimeOnly.TryParseExact(settings.RunTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : new TimeOnly(2, 0);
            if (TimeOnly.FromDateTime(localNow) < at) return;
            var today = DateOnly.FromDateTime(localNow);
            if (settings.LastRunAt is DateTime last && DateOnly.FromDateTime(last.AddMinutes(offset)) >= today) return;
            if (await db.ForecastRuns.AnyAsync(r => r.Status == ForecastRunStatus.Running, ct)) return;
            // Don't retry a failed nightly run every minute: one attempt per day.
            var todayStartUtc = today.ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
            if (await db.ForecastRuns.AnyAsync(r => r.TriggeredBy == "nightly" && r.CreatedAt >= todayStartUtc, ct)) return;

            var run = await runner.QueueAsync(null, "nightly", ct);
            await runner.ExecuteAsync(run.Id, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Forecasting failed for tenant {Tenant}", tenantId);
        }
    }
}
