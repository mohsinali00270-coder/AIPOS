using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace AiPos.Api.Infrastructure;

/// <summary>
/// Live updates for web, register and owner apps: "notification" (approvals, alerts) per user.
/// Connect to /hubs/notifications with ?access_token=JWT.
/// </summary>
[Authorize]
public sealed class NotificationsHub : Hub
{
    public static string UserGroup(Guid userId) => $"user:{userId}";
    public static string TenantGroup(Guid tenantId) => $"tenant:{tenantId}";

    public override async Task OnConnectedAsync()
    {
        var user = Context.User;
        if (Guid.TryParse(user?.FindFirst(AppClaims.UserId)?.Value, out var userId))
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));
        if (Guid.TryParse(user?.FindFirst(AppClaims.TenantId)?.Value, out var tenantId))
            await Groups.AddToGroupAsync(Context.ConnectionId, TenantGroup(tenantId));
        await base.OnConnectedAsync();
    }
}

public sealed class SignalRRealtimePublisher(IHubContext<NotificationsHub> hub) : IRealtimePublisher
{
    public Task ToUserAsync(Guid userId, string eventName, object payload, CancellationToken ct = default)
        => hub.Clients.Group(NotificationsHub.UserGroup(userId)).SendAsync(eventName, payload, ct);

    public Task ToTenantAsync(Guid tenantId, string eventName, object payload, CancellationToken ct = default)
        => hub.Clients.Group(NotificationsHub.TenantGroup(tenantId)).SendAsync(eventName, payload, ct);
}
