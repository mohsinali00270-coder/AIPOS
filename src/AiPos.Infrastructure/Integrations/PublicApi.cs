using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Integrations;

public sealed record SaveWebhookRequest(
    [Required, StringLength(100)] string Name,
    [Required, Url, StringLength(500)] string Url,
    [Required, MinLength(1)] List<string> Events,
    bool IsActive);

public sealed record WebhookDto(Guid Id, string Name, string Url, IReadOnlyList<string> Events, bool IsActive, int ConsecutiveFailures,
    DateTime? LastDeliveryAt, int? LastStatusCode, DateTime? DisabledAt, DateTime CreatedAt);

/// <summary>The signing secret is shown only in this response.</summary>
public sealed record WebhookCreatedDto(WebhookDto Webhook, string Secret);

public sealed record CreateApiKeyRequest(
    [Required, StringLength(100)] string Name,
    [Required] Guid RoleId,
    List<Guid>? StoreIds,
    DateTime? ExpiresAt);

public sealed record ApiKeyDto(Guid Id, string Name, string Prefix, string RoleName, IReadOnlyList<Guid> StoreIds, DateTime? ExpiresAt,
    DateTime? LastUsedAt, bool IsRevoked, string CreatedByName, DateTime CreatedAt);

/// <summary>The full key is shown only in this response: "aipos_" + prefix + "_" + secret.</summary>
public sealed record ApiKeyCreatedDto(ApiKeyDto Key, string ApiKey);

public sealed record WebhookDeliveryDto(Guid Id, string? EventName, OutboxStatus Status, int Attempts, DateTime CreatedAt, DateTime? ProcessedAt, string? LastError);

/// <summary>Webhook subscriptions and API keys for third-party apps (12.1).</summary>
public sealed class PublicApiService(AppDbContext db, ICurrentUser me, IntegrationStore store, ServiceAccounts accounts)
{
    // ------------------------------------------------------------------ webhooks
    public async Task<IReadOnlyList<WebhookDto>> WebhooksAsync(CancellationToken ct)
        => (await db.WebhookSubscriptions.AsNoTracking().OrderBy(w => w.Name).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<WebhookCreatedDto> CreateWebhookAsync(SaveWebhookRequest r, CancellationToken ct)
    {
        await ValidateAsync(r, ct);
        var secret = "whsec_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var w = new WebhookSubscription { Id = Guid.NewGuid(), EncryptedSecret = store.ProtectValue(secret) };
        Apply(w, r);
        db.WebhookSubscriptions.Add(w);
        await db.SaveChangesAsync(ct);
        return new WebhookCreatedDto(ToDto(w), secret);
    }

    public async Task<WebhookDto> UpdateWebhookAsync(Guid id, SaveWebhookRequest r, CancellationToken ct)
    {
        var w = await db.WebhookSubscriptions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Webhook", id);
        await ValidateAsync(r, ct);
        Apply(w, r);
        if (r.IsActive) { w.DisabledAt = null; w.ConsecutiveFailures = 0; }
        await db.SaveChangesAsync(ct);
        return ToDto(w);
    }

    public async Task DeleteWebhookAsync(Guid id, CancellationToken ct)
    {
        var w = await db.WebhookSubscriptions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Webhook", id);
        w.IsDeleted = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Queues a "ping" event to this webhook only.</summary>
    public async Task PingAsync(Guid id, CancellationToken ct)
    {
        var w = await db.WebhookSubscriptions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Webhook", id);
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(), Type = "webhook", EventName = "ping", SubscriptionId = w.Id, Status = OutboxStatus.Pending, NextAttemptAt = DateTime.UtcNow,
            PayloadJson = JsonSerializer.Serialize(new { @event = "ping", occurredAt = DateTime.UtcNow, data = new { message = "Hello from AiPos" } })
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<WebhookDeliveryDto>> DeliveriesAsync(Guid id, int take, CancellationToken ct)
        => await db.OutboxMessages.AsNoTracking().Where(m => m.Type == "webhook" && m.SubscriptionId == id).OrderByDescending(m => m.CreatedAt)
            .Take(Math.Clamp(take, 1, 200)).Select(m => new WebhookDeliveryDto(m.Id, m.EventName, m.Status, m.Attempts, m.CreatedAt, m.ProcessedAt, m.LastError))
            .ToListAsync(ct);

    private static async Task ValidateAsync(SaveWebhookRequest r, CancellationToken ct)
    {
        var uri = new Uri(r.Url);
        if (uri.Scheme != Uri.UriSchemeHttps) throw new BadRequestException("Webhook URLs must use https.");
        if (!await NetworkGuard.IsPublicHostAsync(uri.Host, ct)) throw new BadRequestException("The webhook URL points to a private network.");
        var unknown = r.Events.Where(e => e != "*" && !IntegrationEvents.EventNames.Contains(e)).ToList();
        if (unknown.Count > 0) throw new BadRequestException($"Unknown events: {string.Join(", ", unknown)}. Use: {string.Join(", ", IntegrationEvents.EventNames)} or *.");
    }

    private static void Apply(WebhookSubscription w, SaveWebhookRequest r)
    {
        w.Name = r.Name.Trim();
        w.Url = r.Url.Trim();
        w.EventsJson = JsonSerializer.Serialize(r.Events.Distinct().ToList());
        w.IsActive = r.IsActive;
    }

    private static WebhookDto ToDto(WebhookSubscription w) => new(w.Id, w.Name, w.Url, JsonSerializer.Deserialize<List<string>>(w.EventsJson) ?? [], w.IsActive,
        w.ConsecutiveFailures, w.LastDeliveryAt, w.LastStatusCode, w.DisabledAt, w.CreatedAt);

    // ------------------------------------------------------------------ API keys
    public async Task<IReadOnlyList<ApiKeyDto>> ApiKeysAsync(CancellationToken ct)
    {
        var keys = await db.ApiKeys.AsNoTracking().OrderByDescending(k => k.CreatedAt).ToListAsync(ct);
        var userIds = keys.Select(k => k.ServiceUserId).ToList();
        var roles = await db.UserRoles.AsNoTracking().Where(ur => userIds.Contains(ur.UserId)).Select(ur => new { ur.UserId, ur.Role.Name }).ToListAsync(ct);
        var stores = await db.UserStores.AsNoTracking().Where(us => userIds.Contains(us.UserId)).Select(us => new { us.UserId, us.StoreId }).ToListAsync(ct);
        return keys.Select(k => new ApiKeyDto(k.Id, k.Name, k.Prefix, roles.FirstOrDefault(r => r.UserId == k.ServiceUserId)?.Name ?? "",
            stores.Where(s => s.UserId == k.ServiceUserId).Select(s => s.StoreId).ToList(), k.ExpiresAt, k.LastUsedAt, k.IsRevoked, k.CreatedByName, k.CreatedAt)).ToList();
    }

    public async Task<ApiKeyCreatedDto> CreateApiKeyAsync(CreateApiKeyRequest r, CancellationToken ct)
    {
        var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r.RoleId, ct) ?? throw new NotFoundException("Role", r.RoleId);
        if (r.ExpiresAt is DateTime exp && exp <= DateTime.UtcNow) throw new BadRequestException("The expiry date is in the past.");
        var stores = r.StoreIds ?? [];
        if (stores.Count == 0) throw new BadRequestException("Choose at least one store the key may use.");
        var known = await db.Stores.Where(s => stores.Contains(s.Id)).CountAsync(ct);
        if (known != stores.Distinct().Count()) throw new BadRequestException("One of the stores was not found.");

        var prefix = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace("+", "").Replace("/", "").Replace("=", "");
        var full = $"aipos_{prefix}_{secret}";
        var user = await accounts.CreateAsync($"api.{prefix}", $"API: {r.Name.Trim()}", role.Id, stores.Distinct(), ct);
        var key = new ApiKey
        {
            Id = Guid.NewGuid(), Name = r.Name.Trim(), Prefix = $"aipos_{prefix}", KeyHash = ServiceAccounts.Sha256(full), ServiceUserId = user.Id,
            ExpiresAt = r.ExpiresAt, CreatedByName = me.UserName ?? "owner"
        };
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(ct);
        return new ApiKeyCreatedDto((await ApiKeysAsync(ct)).First(k => k.Id == key.Id), full);
    }

    public async Task RevokeApiKeyAsync(Guid id, CancellationToken ct)
    {
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct) ?? throw new NotFoundException("API key", id);
        key.IsRevoked = true;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == key.ServiceUserId, ct);
        if (user is not null) user.IsActive = false;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>"t=1733900000,v1=hex(HMAC-SHA256(secret, t + "." + body))" — receivers should reject timestamps older than 5 minutes.</summary>
    public static string Sign(string secret, long timestamp, string body)
        => $"t={timestamp},v1={Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}"))).ToLowerInvariant()}";
}
