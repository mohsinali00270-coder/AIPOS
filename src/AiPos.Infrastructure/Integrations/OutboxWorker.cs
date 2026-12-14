using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Integrations;

/// <summary>Counters for dashboards and alerts (10: alert on error rate, sync backlog and AI failures).</summary>
public static class AiPosMetrics
{
    public const string MeterName = "AiPos";
    private static readonly Meter Meter = new(MeterName);
    public static readonly Counter<long> OutboxDelivered = Meter.CreateCounter<long>("aipos.outbox.delivered");
    public static readonly Counter<long> OutboxFailed = Meter.CreateCounter<long>("aipos.outbox.failed");
    public static readonly Counter<long> FbrPosted = Meter.CreateCounter<long>("aipos.fbr.posted");
    public static readonly Counter<long> FbrFailed = Meter.CreateCounter<long>("aipos.fbr.failed");
    public static readonly Counter<long> MessagesSent = Meter.CreateCounter<long>("aipos.messages.sent");
    public static readonly Counter<long> AiFailures = Meter.CreateCounter<long>("aipos.ai.failures");
    public static long OutboxBacklog;
    static AiPosMetrics() => Meter.CreateObservableGauge("aipos.outbox.backlog", () => Interlocked.Read(ref OutboxBacklog));
}

/// <summary>Handles one outbox message inside its tenant's scope.</summary>
public sealed class OutboxProcessor(
    AppDbContext db,
    IntegrationStore store,
    FiscalService fiscal,
    EcommerceService shops,
    IHttpClientFactory httpFactory,
    NotificationService notifications,
    ILogger<OutboxProcessor> log)
{
    private static readonly HashSet<string> StockEvents = ["sale.completed", "return.created", "goods.received", "transfer.created", "transfer.received"];

    public async Task ProcessAsync(Guid messageId, CancellationToken ct)
    {
        var m = await db.OutboxMessages.FirstOrDefaultAsync(x => x.Id == messageId, ct);
        if (m is null || m.Status is OutboxStatus.Done or OutboxStatus.Dead) return;
        m.Attempts++;
        try
        {
            var (done, error, maxAttempts) = m.Type switch
            {
                "event" => (await FanOutAsync(m, ct), null, 10),
                "webhook" => await WebhookAsync(m, ct),
                "fbr" => await FbrAsync(m, ct),
                "shop-stock" => await ShopStockAsync(m, ct),
                _ => (true, $"Unknown message type {m.Type}", 1)
            };
            if (done)
            {
                m.Status = OutboxStatus.Done;
                m.ProcessedAt = DateTime.UtcNow;
                m.LastError = error;
                AiPosMetrics.OutboxDelivered.Add(1, new KeyValuePair<string, object?>("type", m.Type));
            }
            else Fail(m, error, maxAttempts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Outbox message {Id} ({Type}) failed", m.Id, m.Type);
            db.ChangeTracker.Clear();
            m = await db.OutboxMessages.FirstAsync(x => x.Id == messageId, ct);
            m.Attempts++;
            Fail(m, ex.Message, m.Type == "fbr" ? FiscalService.MaxAttempts : 8);
        }
        await db.SaveChangesAsync(ct);

        if (m.Status == OutboxStatus.Dead && m.Type is "fbr")
        {
            var owners = await notifications.ResolveUsersAsync([DefaultRoles.Owner], null, null, ct);
            await notifications.SendAsync(owners, [NotificationChannel.InApp], "FBR reporting failed",
                $"A sale could not be reported to FBR after {m.Attempts} tries: {m.LastError}. Check the FBR settings and retry from Integrations → FBR.",
                "OutboxMessage", m.Id, ct, "/integrations/fbr");
        }
    }

    private static void Fail(OutboxMessage m, string? error, int maxAttempts)
    {
        m.LastError = IntegrationHttp.Cut(error, 1000);
        AiPosMetrics.OutboxFailed.Add(1, new KeyValuePair<string, object?>("type", m.Type));
        if (m.Attempts >= maxAttempts) { m.Status = OutboxStatus.Dead; m.ProcessedAt = DateTime.UtcNow; return; }
        m.Status = OutboxStatus.Failed;
        // Back-off: 1, 2, 4, 8 ... minutes, at most 6 hours.
        m.NextAttemptAt = DateTime.UtcNow.AddMinutes(Math.Min(360, Math.Pow(2, m.Attempts - 1)));
    }

    // ------------------------------------------------------------------ event → deliveries
    private async Task<bool> FanOutAsync(OutboxMessage e, CancellationToken ct)
    {
        var name = e.EventName ?? "";
        foreach (var w in await db.WebhookSubscriptions.AsNoTracking().Where(w => w.IsActive).ToListAsync(ct))
        {
            var events = JsonSerializer.Deserialize<List<string>>(w.EventsJson) ?? [];
            if (!events.Contains("*") && !events.Contains(name)) continue;
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(), Type = "webhook", EventName = name, SubscriptionId = w.Id, RecordId = e.RecordId, PayloadJson = e.PayloadJson,
                Status = OutboxStatus.Pending, NextAttemptAt = DateTime.UtcNow
            });
        }

        if (name is "sale.completed" or "return.created" && e.RecordId is not null && await store.GetAsync(IntegrationProvider.Fbr, true, ct) is not null)
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(), Type = "fbr", EventName = name, RecordId = e.RecordId, Provider = IntegrationProvider.Fbr,
                Status = OutboxStatus.Pending, NextAttemptAt = DateTime.UtcNow
            });

        if (StockEvents.Contains(name))
            foreach (var p in EcommerceService.Shops)
            {
                if (await store.GetAsync(p, true, ct) is not { } c || !c.Flag("PushStock", true)) continue;
                // One pending stock push per shop is enough: it sends every item that changed.
                if (await db.OutboxMessages.AnyAsync(x => x.Type == "shop-stock" && x.Provider == p && (x.Status == OutboxStatus.Pending || x.Status == OutboxStatus.Failed), ct)) continue;
                db.OutboxMessages.Add(new OutboxMessage
                {
                    Id = Guid.NewGuid(), Type = "shop-stock", Provider = p, Status = OutboxStatus.Pending, NextAttemptAt = DateTime.UtcNow.AddSeconds(30) // batch nearby sales
                });
            }
        return true;
    }

    // ------------------------------------------------------------------ webhooks
    private async Task<(bool, string?, int)> WebhookAsync(OutboxMessage m, CancellationToken ct)
    {
        var w = await db.WebhookSubscriptions.FirstOrDefaultAsync(x => x.Id == m.SubscriptionId, ct);
        if (w is null || !w.IsActive) return (true, "Subscription removed or disabled.", 1);

        var uri = new Uri(w.Url);
        if (!await NetworkGuard.IsPublicHostAsync(uri.Host, ct)) return (false, "Webhook host resolves to a private address; blocked.", 8);

        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var req = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(m.PayloadJson, Encoding.UTF8, "application/json") };
        req.Headers.Add("X-AiPos-Event", m.EventName ?? "");
        req.Headers.Add("X-AiPos-Delivery", m.Id.ToString());
        req.Headers.Add("X-AiPos-Signature", PublicApiService.Sign(store.UnprotectValue(w.EncryptedSecret), ts, m.PayloadJson));

        int? status = null;
        string? error = null;
        try
        {
            using var res = await httpFactory.CreateClient("integrations").SendAsync(req, ct);
            status = (int)res.StatusCode;
            if (!res.IsSuccessStatusCode) error = $"HTTP {status}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            error = ex is TaskCanceledException ? "Timed out" : ex.Message;
        }

        w.LastDeliveryAt = DateTime.UtcNow;
        w.LastStatusCode = status;
        if (error is null) w.ConsecutiveFailures = 0;
        else if (++w.ConsecutiveFailures >= 50 && w.IsActive)
        {
            w.IsActive = false; // stop hammering a dead endpoint; the owner can switch it back on
            w.DisabledAt = DateTime.UtcNow;
        }
        return (error is null, error, 8);
    }

    // ------------------------------------------------------------------ FBR
    private async Task<(bool, string?, int)> FbrAsync(OutboxMessage m, CancellationToken ct)
    {
        var r = m.EventName == "return.created" ? await fiscal.PostReturnAsync(m.RecordId!.Value, ct) : await fiscal.PostSaleAsync(m.RecordId!.Value, ct);
        if (r is null) return (true, "FBR is not enabled.", 1);
        if (r.Status == FiscalStatus.Posted) AiPosMetrics.FbrPosted.Add(1);
        if (r.Status == FiscalStatus.Failed) AiPosMetrics.FbrFailed.Add(1);
        return (r.Status is FiscalStatus.Posted or FiscalStatus.Skipped, r.Error, FiscalService.MaxAttempts);
    }

    // ------------------------------------------------------------------ shops
    private async Task<(bool, string?, int)> ShopStockAsync(OutboxMessage m, CancellationToken ct)
    {
        var r = await shops.SyncAsync(m.Provider!.Value, stock: true, orders: false, allItems: false, ct);
        return (true, r.Problems.FirstOrDefault(), 6); // item problems are logged; the push itself is done
    }
}

/// <summary>
/// Background delivery: outbox messages (webhooks, FBR, shop stock) every few seconds, outbound notifications
/// (WhatsApp/SMS/email), and a periodic online-shop sync (orders + changed stock). Safe with several app instances:
/// each message is claimed before it is processed.
/// </summary>
public sealed class OutboxWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<OutboxWorker> log) : BackgroundService
{
    private DateTime _lastShopSync = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(config.GetValue("Integrations:PollSeconds", 5)));
        do
        {
            try
            {
                await OutboxAsync(stoppingToken);
                await NotificationsAsync(stoppingToken);
                if (DateTime.UtcNow - _lastShopSync > TimeSpan.FromMinutes(config.GetValue("Integrations:ShopSyncMinutes", 10)))
                {
                    _lastShopSync = DateTime.UtcNow;
                    await ShopsAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Outbox worker cycle failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task OutboxAsync(CancellationToken ct)
    {
        List<(Guid Id, Guid TenantId)> due;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var rows = await db.OutboxMessages.IgnoreQueryFilters().AsNoTracking()
                .Where(m => !m.IsDeleted && (m.Status == OutboxStatus.Pending || m.Status == OutboxStatus.Failed) && m.NextAttemptAt <= now)
                .OrderBy(m => m.NextAttemptAt).Take(50).Select(m => new { m.Id, m.TenantId }).ToListAsync(ct);
            due = [];
            foreach (var r in rows)
            {
                // Claim: push the next attempt 10 minutes out; only one instance wins the update.
                var claimed = await db.OutboxMessages.IgnoreQueryFilters().Where(m => m.Id == r.Id && m.NextAttemptAt <= now)
                    .ExecuteUpdateAsync(u => u.SetProperty(m => m.NextAttemptAt, now.AddMinutes(10)), ct);
                if (claimed == 1) due.Add((r.Id, r.TenantId));
            }
            Interlocked.Exchange(ref AiPosMetrics.OutboxBacklog, await db.OutboxMessages.IgnoreQueryFilters()
                .CountAsync(m => !m.IsDeleted && (m.Status == OutboxStatus.Pending || m.Status == OutboxStatus.Failed), ct));
        }

        foreach (var (id, tenantId) in due)
        {
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantScope>().UseTenant(tenantId);
            await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessAsync(id, ct);
        }
    }

    private async Task NotificationsAsync(CancellationToken ct)
    {
        List<(Guid Id, Guid TenantId)> due;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var rows = await db.Notifications.IgnoreQueryFilters().AsNoTracking()
                .Where(n => !n.IsDeleted && n.Channel != NotificationChannel.InApp && n.DeliveryStatus == DeliveryStatus.Pending)
                .OrderBy(n => n.CreatedAt).Take(200)
                .Select(n => new { n.Id, n.TenantId, n.DeliveryAttempts, n.UpdatedAt, n.CreatedAt }).ToListAsync(ct);
            // Retry back-off: wait 2^attempts minutes since the last try.
            due = rows.Where(n => n.DeliveryAttempts == 0 || (n.UpdatedAt ?? n.CreatedAt) <= now.AddMinutes(-Math.Pow(2, n.DeliveryAttempts)))
                .Select(n => (n.Id, n.TenantId)).ToList();
        }
        foreach (var group in due.GroupBy(d => d.TenantId))
        {
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantScope>().UseTenant(group.Key);
            try
            {
                var sent = await scope.ServiceProvider.GetRequiredService<MessageDispatcher>().SendPendingAsync(group.Select(g => g.Id).ToList(), ct);
                AiPosMetrics.MessagesSent.Add(sent);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Sending messages failed for tenant {Tenant}", group.Key); }
        }
    }

    private async Task ShopsAsync(CancellationToken ct)
    {
        List<(Guid TenantId, IntegrationProvider Provider)> shops;
        using (var scope = scopes.CreateScope())
            shops = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().IntegrationConnections.IgnoreQueryFilters().AsNoTracking()
                    .Where(c => !c.IsDeleted && c.IsEnabled && (c.Provider == IntegrationProvider.WooCommerce || c.Provider == IntegrationProvider.Shopify))
                    .Select(c => new { c.TenantId, c.Provider }).ToListAsync(ct))
                .Select(c => (c.TenantId, c.Provider)).ToList();

        foreach (var (tenantId, provider) in shops)
        {
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantScope>().UseTenant(tenantId);
            try { await scope.ServiceProvider.GetRequiredService<EcommerceService>().SyncAsync(provider, stock: true, orders: true, allItems: false, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "{Provider} sync failed for tenant {Tenant}", provider, tenantId); }
        }
    }
}
