using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Pos;

/// <summary>Effective limits from a user's roles (RBAC-04). Null amount = no limit.</summary>
public sealed record RoleLimits(bool IsOwner, decimal MaxDiscountPercent, decimal? MaxRefundAmount, decimal? MaxCashOutAmount);

public sealed record Approver(Guid UserId, string UserName);

public sealed record ApprovalRecord(string Reason, Guid ApproverId, string ApproverName, DateTime At);

/// <summary>Role limits and manager overrides by PIN at the register (RBAC-04 / RBAC-05).</summary>
public sealed class ApprovalService(AppDbContext db, IPasswordHasher hasher, IPermissionService permissions, ICurrentUser me)
{
    private const int MaxFailedPins = 5;

    public async Task<RoleLimits> GetLimitsAsync(Guid userId, CancellationToken ct)
    {
        var isOwner = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.IsOwner).FirstOrDefaultAsync(ct);
        if (isOwner) return new RoleLimits(true, 100, null, null);

        var roles = await db.UserRoles.AsNoTracking()
            .Where(ur => ur.UserId == userId && !ur.Role.IsDeleted)
            .Select(ur => new { ur.Role.MaxDiscountPercent, ur.Role.MaxRefundAmount, ur.Role.MaxCashOutAmount })
            .ToListAsync(ct);
        if (roles.Count == 0) return new RoleLimits(false, 0, 0, 0);

        return new RoleLimits(
            false,
            roles.Max(r => r.MaxDiscountPercent),
            roles.Any(r => r.MaxRefundAmount is null) ? null : roles.Max(r => r.MaxRefundAmount),
            roles.Any(r => r.MaxCashOutAmount is null) ? null : roles.Max(r => r.MaxCashOutAmount));
    }

    public Task<RoleLimits> GetMyLimitsAsync(CancellationToken ct)
        => GetLimitsAsync(me.UserId ?? throw new UnauthorizedException("Not signed in."), ct);

    public async Task<bool> HasAsync(string permission, CancellationToken ct)
        => me.UserId is Guid uid && await permissions.HasPermissionAsync(uid, permission, ct);

    /// <summary>
    /// Checks a manager's username + PIN. The manager needs every listed permission and limits that satisfy
    /// <paramref name="sufficient"/>. Failed PINs count toward lockout. The approval is written to the audit log.
    /// </summary>
    public async Task<Approver> VerifyAsync(
        ApprovalDto? approval, IReadOnlyCollection<string> requiredPermissions, Func<RoleLimits, bool> sufficient,
        string reason, CancellationToken ct)
    {
        if (approval is null)
            throw new ForbiddenException($"Manager approval required: {reason}");

        var username = approval.Username.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username, ct);
        if (user is null || !user.IsActive || user.PinHash is null)
            throw new ForbiddenException("Approver not found or has no PIN.");
        if (user.LockoutEnd is DateTime until && until > DateTime.UtcNow)
            throw new ForbiddenException("Approver is locked out after too many wrong PINs.");

        if (!hasher.Verify(user.PinHash, approval.Pin))
        {
            user.FailedLoginCount++;
            if (user.FailedLoginCount >= MaxFailedPins)
            {
                user.LockoutEnd = DateTime.UtcNow.AddMinutes(15);
                user.FailedLoginCount = 0;
            }
            db.AuditLogs.Add(Audit(user, AuditAction.ApprovalFailed, reason));
            await db.SaveChangesAsync(ct);
            throw new ForbiddenException("Approval PIN is incorrect.");
        }

        foreach (var permission in requiredPermissions)
            if (!await permissions.HasPermissionAsync(user.Id, permission, ct))
                throw new ForbiddenException($"{user.FullName} does not have {permission} and cannot approve this.");

        if (!sufficient(await GetLimitsAsync(user.Id, ct)))
            throw new ForbiddenException($"{user.FullName}'s limit is too low to approve: {reason}");

        user.FailedLoginCount = 0;
        db.AuditLogs.Add(Audit(user, AuditAction.Approval, reason));
        return new Approver(user.Id, user.Username);
    }

    private AuditLog Audit(AppUser approver, AuditAction action, string reason) => new()
    {
        TenantId = approver.TenantId,
        UserId = me.UserId,
        UserName = me.UserName,
        Action = action,
        EntityName = "Approval",
        EntityId = approver.Id.ToString(),
        NewValues = System.Text.Json.JsonSerializer.Serialize(new { approver = approver.Username, reason }),
        IpAddress = me.IpAddress,
        Timestamp = DateTime.UtcNow
    };
}
