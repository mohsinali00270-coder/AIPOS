using AiPos.Domain.Common;
using AiPos.Domain.Enums;

namespace AiPos.Domain.Entities;

public class AppUser : TenantEntity
{
    public string Username { get; set; } = default!;
    public string FullName { get; set; } = default!;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string PasswordHash { get; set; } = default!;

    /// <summary>Hashed 4-6 digit PIN for fast register login and manager overrides.</summary>
    public string? PinHash { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Hidden user behind an API key or an integration (online orders). Cannot sign in with a password; not counted or listed as staff.</summary>
    public bool IsServiceAccount { get; set; }

    /// <summary>Tenant owner: all permissions, all stores, cannot be deleted.</summary>
    public bool IsOwner { get; set; }

    public string PreferredLanguage { get; set; } = "en";
    public DateTime? LastLoginAt { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEnd { get; set; }

    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
    public ICollection<UserStore> UserStores { get; set; } = new List<UserStore>();
}

public class Role : TenantEntity
{
    public string Name { get; set; } = default!;
    public string? Description { get; set; }

    /// <summary>Seeded default role; can be edited but not deleted.</summary>
    public bool IsSystem { get; set; }

    // Value limits per role (RBAC-04)
    public decimal MaxDiscountPercent { get; set; }
    public decimal? MaxRefundAmount { get; set; }
    public decimal? MaxCashOutAmount { get; set; }

    public ICollection<RolePermission> RolePermissions { get; set; } = new List<RolePermission>();
    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
}

/// <summary>Global permission catalog (same for all tenants), e.g. "Stores.Create".</summary>
public class Permission
{
    public string Code { get; set; } = default!;
    public string Module { get; set; } = default!;
    public string Action { get; set; } = default!;
    public string Description { get; set; } = default!;
}

public class RolePermission
{
    public Guid RoleId { get; set; }
    public Role Role { get; set; } = default!;
    public string PermissionCode { get; set; } = default!;
}

public class UserRole
{
    public Guid UserId { get; set; }
    public AppUser User { get; set; } = default!;
    public Guid RoleId { get; set; }
    public Role Role { get; set; } = default!;
}

/// <summary>Stores a non-owner user may work in (RBAC-02).</summary>
public class UserStore
{
    public Guid UserId { get; set; }
    public AppUser User { get; set; } = default!;
    public Guid StoreId { get; set; }
    public Store Store { get; set; } = default!;
}

public class RefreshToken : TenantEntity
{
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = default!;
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? ReplacedByTokenHash { get; set; }
    public string? CreatedByIp { get; set; }
    public Guid? RegisterId { get; set; }

    public bool IsActive => RevokedAt is null && ExpiresAt > DateTime.UtcNow;
}

/// <summary>Immutable record of sensitive and data-changing actions (RBAC-07).</summary>
public class AuditLog
{
    public long Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? UserId { get; set; }
    public string? UserName { get; set; }
    public AuditAction Action { get; set; }
    public string? EntityName { get; set; }
    public string? EntityId { get; set; }
    public string? OldValues { get; set; }
    public string? NewValues { get; set; }
    public string? IpAddress { get; set; }
    public DateTime Timestamp { get; set; }
}
