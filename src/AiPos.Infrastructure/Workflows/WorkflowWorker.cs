using AiPos.Application.Interfaces;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Workflows;

/// <summary>
/// Every 30 seconds, for each tenant: continues waits and webhook retries, handles approval timeouts
/// (approve / reject / escalate), runs daily scheduled workflows and raises low-stock triggers (WF-04/06/11).
/// </summary>
public sealed class WorkflowWorker(IServiceScopeFactory scopes, ILogger<WorkflowWorker> log) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                List<Guid> tenants;
                using (var scope = scopes.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    // Only tenants that have workflows or pending work.
                    tenants = await db.WorkflowDefinitions.IgnoreQueryFilters().Where(d => !d.IsDeleted && d.IsActive)
                        .Select(d => d.TenantId)
                        .Union(db.WorkflowInstances.IgnoreQueryFilters().Where(i => i.Status == Domain.Enums.WorkflowInstanceStatus.Running || i.Status == Domain.Enums.WorkflowInstanceStatus.WaitingApproval).Select(i => i.TenantId))
                        .Distinct().ToListAsync(stoppingToken);
                }

                foreach (var tenantId in tenants)
                {
                    using var scope = scopes.CreateScope();
                    scope.ServiceProvider.GetRequiredService<ITenantScope>().UseTenant(tenantId);
                    try
                    {
                        await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().ProcessDueAsync(tenantId, stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        log.LogError(ex, "Workflow processing failed for tenant {Tenant}", tenantId);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Workflow worker cycle failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
