using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Workflows;

/// <summary>
/// In-app notifications (stored + pushed live over SignalR). SMS / WhatsApp / email rows are queued with status
/// NotConfigured until the messaging integrations (Phase 7) deliver them.
/// </summary>
public sealed class NotificationService(AppDbContext db, ICurrentUser me, IRealtimePublisher realtime, ILogger<NotificationService> log)
{
    public async Task<List<Guid>> ResolveRoleIdsAsync(IEnumerable<string>? names, IEnumerable<Guid>? ids, CancellationToken ct)
    {
        var list = ids?.ToList() ?? [];
        var n = names?.ToList();
        if (n is { Count: > 0 }) list.AddRange(await db.Roles.Where(r => n.Contains(r.Name)).Select(r => r.Id).ToListAsync(ct));
        return list.Distinct().ToList();
    }

    /// <summary>Active users holding any of the roles, plus listed users. "Owner" also means every tenant owner.</summary>
    public async Task<List<Guid>> ResolveUsersAsync(IEnumerable<string>? roleNames, IEnumerable<Guid>? roleIds, IEnumerable<Guid>? userIds, CancellationToken ct)
    {
        var roles = await ResolveRoleIdsAsync(roleNames, roleIds, ct);
        var users = new HashSet<Guid>(userIds ?? []);
        if (roles.Count > 0)
            foreach (var u in await db.UserRoles.Where(ur => roles.Contains(ur.RoleId) && ur.User.IsActive && !ur.User.IsDeleted).Select(ur => ur.UserId).ToListAsync(ct))
                users.Add(u);
        if (roleNames?.Contains("Owner") == true)
            foreach (var u in await db.Users.Where(u => u.IsOwner && u.IsActive).Select(u => u.Id).ToListAsync(ct))
                users.Add(u);
        return users.ToList();
    }

    public async Task SendAsync(IReadOnlyCollection<Guid> userIds, IEnumerable<NotificationChannel> channels, string title, string body,
        string? entity, Guid? recordId, CancellationToken ct, string? link = null)
    {
        if (userIds.Count == 0) return;
        var tenantId = me.TenantId ?? throw new InvalidOperationException("No tenant for notification.");
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.Phone, u.Email }).ToListAsync(ct);
        var added = new List<Notification>();

        foreach (var u in users)
            foreach (var channel in channels.Distinct())
            {
                var recipient = channel switch
                {
                    NotificationChannel.Sms or NotificationChannel.WhatsApp => u.Phone,
                    NotificationChannel.Email => u.Email,
                    _ => null
                };
                if (channel != NotificationChannel.InApp && string.IsNullOrWhiteSpace(recipient)) continue;

                var n = new Notification
                {
                    TenantId = tenantId, UserId = u.Id, Channel = channel, Recipient = recipient, Title = Trim(title, 200), Body = Trim(body, 2000),
                    Link = link, Entity = entity, RecordId = recordId,
                    DeliveryStatus = channel == NotificationChannel.InApp ? DeliveryStatus.Sent : DeliveryStatus.Pending // sent by the message dispatcher (Phase 7)
                };
                db.Notifications.Add(n);
                added.Add(n);
            }
        await db.SaveChangesAsync(ct);

        foreach (var n in added.Where(x => x.Channel == NotificationChannel.InApp))
        {
            try { await realtime.ToUserAsync(n.UserId!.Value, "notification", ToDto(n), ct); }
            catch (Exception ex) { log.LogWarning(ex, "Live push failed for notification {Id}", n.Id); }
        }
    }

    public async Task<IReadOnlyList<NotificationDto>> MineAsync(bool unreadOnly, int take, CancellationToken ct)
    {
        var uid = me.UserId;
        return await db.Notifications.AsNoTracking()
            .Where(n => n.UserId == uid && n.Channel == NotificationChannel.InApp && (!unreadOnly || !n.IsRead))
            .OrderByDescending(n => n.CreatedAt).Take(Math.Clamp(take, 1, 200))
            .Select(n => new NotificationDto(n.Id, n.Title, n.Body, n.Link, n.Entity, n.RecordId, n.Channel, n.IsRead, n.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<int> UnreadCountAsync(CancellationToken ct)
    {
        var uid = me.UserId;
        return await db.Notifications.CountAsync(n => n.UserId == uid && n.Channel == NotificationChannel.InApp && !n.IsRead, ct);
    }

    public async Task MarkReadAsync(Guid? id, CancellationToken ct)
    {
        var uid = me.UserId;
        DateTime? now = DateTime.UtcNow;
        await db.Notifications.Where(n => n.UserId == uid && !n.IsRead && (id == null || n.Id == id))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true).SetProperty(n => n.ReadAt, now), ct);
    }

    public static NotificationDto ToDto(Notification n) => new(n.Id, n.Title, n.Body, n.Link, n.Entity, n.RecordId, n.Channel, n.IsRead, n.CreatedAt);

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];
}
