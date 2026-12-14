namespace AiPos.Application.Interfaces;

/// <summary>Pushes real-time messages to connected clients (SignalR in the API).</summary>
public interface IRealtimePublisher
{
    Task ToUserAsync(Guid userId, string eventName, object payload, CancellationToken ct = default);
    Task ToTenantAsync(Guid tenantId, string eventName, object payload, CancellationToken ct = default);
}

/// <summary>Lets background jobs act for one tenant (global query filters use this tenant).</summary>
public interface ITenantScope
{
    void UseTenant(Guid tenantId);
}
