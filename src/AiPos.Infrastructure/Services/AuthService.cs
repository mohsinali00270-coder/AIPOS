using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Services;

public sealed class AuthService(
    AppDbContext db,
    IPasswordHasher hasher,
    ITokenService tokens,
    IPermissionService permissions,
    ICurrentUser current) : IAuthService
{
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private const string InvalidCredentials = "Invalid username or password.";

    // ------------------------------------------------------------------ register
    public async Task<AuthResponse> RegisterTenantAsync(RegisterTenantRequest r, CancellationToken ct = default)
    {
        var code = r.TenantCode.Trim().ToLowerInvariant();
        if (await db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Code == code, ct))
            throw new ConflictException($"Business code '{code}' is already taken.");

        var tenant = new Tenant
        {
            Code = code,
            Name = r.BusinessName.Trim(),
            BusinessType = r.BusinessType,
            CurrencyCode = r.CurrencyCode.ToUpperInvariant(),
            Country = r.Country.ToUpperInvariant(),
            TimeZone = r.TimeZone,
            Plan = SubscriptionPlan.Trial,
            PlanExpiresAt = DateTime.UtcNow.AddDays(30)
        };

        var store = new Store { TenantId = tenant.Id, Code = "MAIN", Name = r.FirstStoreName.Trim(), City = r.City };
        var register = new Register { TenantId = tenant.Id, StoreId = store.Id, Code = "REG-01", Name = "Register 1" };
        var roles = TenantProvisioner.BuildDefaultRoles(tenant.Id);

        var owner = new AppUser
        {
            TenantId = tenant.Id,
            Username = r.OwnerUsername.Trim().ToLowerInvariant(),
            FullName = r.OwnerFullName.Trim(),
            Email = r.OwnerEmail,
            Phone = r.OwnerPhone,
            PasswordHash = hasher.Hash(r.Password),
            IsOwner = true
        };
        owner.UserRoles.Add(new UserRole { UserId = owner.Id, RoleId = roles.Single(x => x.Name == DefaultRoles.Owner).Id });
        owner.UserStores.Add(new UserStore { UserId = owner.Id, StoreId = store.Id });

        db.Tenants.Add(tenant);
        db.Stores.Add(store);
        db.Registers.Add(register);
        db.Roles.AddRange(roles);
        db.Users.Add(owner);

        var (units, taxes) = TenantProvisioner.BuildCatalogDefaults(tenant.Id);
        db.Units.AddRange(units);
        db.TaxGroups.AddRange(taxes);
        await db.SaveChangesAsync(ct);

        return await IssueAsync(owner, tenant, null, null, ct);
    }

    // ------------------------------------------------------------------ password login
    public async Task<AuthResponse> LoginAsync(LoginRequest r, CancellationToken ct = default)
    {
        var tenant = await FindActiveTenantByCodeAsync(r.TenantCode, ct);
        var username = r.Username.Trim().ToLowerInvariant();

        var user = await db.Users.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.TenantId == tenant.Id && u.Username == username && !u.IsDeleted, ct)
            ?? throw new UnauthorizedException(InvalidCredentials);

        EnsureUserCanSignIn(user);

        if (!hasher.Verify(user.PasswordHash, r.Password))
        {
            await RecordFailureAsync(user, ct);
            throw new UnauthorizedException(InvalidCredentials);
        }

        return await SucceedAsync(user, tenant, null, AuditAction.Login, ct);
    }

    // ------------------------------------------------------------------ PIN login at a register
    public async Task<AuthResponse> PinLoginAsync(PinLoginRequest r, CancellationToken ct = default)
    {
        var register = await db.Registers.IgnoreQueryFilters()
            .FirstOrDefaultAsync(x => x.Id == r.RegisterId && !x.IsDeleted && x.IsActive, ct)
            ?? throw new UnauthorizedException("Register not found or inactive.");

        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == register.TenantId, ct)
            ?? throw new UnauthorizedException(InvalidCredentials);
        EnsureTenantUsable(tenant);

        var username = r.Username.Trim().ToLowerInvariant();
        var user = await db.Users.IgnoreQueryFilters()
            .Include(u => u.UserStores)
            .FirstOrDefaultAsync(u => u.TenantId == tenant.Id && u.Username == username && !u.IsDeleted, ct)
            ?? throw new UnauthorizedException(InvalidCredentials);

        EnsureUserCanSignIn(user);

        if (user.PinHash is null)
            throw new UnauthorizedException("PIN is not set for this user.");

        if (!hasher.Verify(user.PinHash, r.Pin))
        {
            await RecordFailureAsync(user, ct);
            throw new UnauthorizedException("Invalid PIN.");
        }

        if (!user.IsOwner && user.UserStores.All(s => s.StoreId != register.StoreId))
            throw new ForbiddenException("You are not assigned to this store.");

        register.LastSeenAt = DateTime.UtcNow;
        return await SucceedAsync(user, tenant, register.Id, AuditAction.PinLogin, ct);
    }

    // ------------------------------------------------------------------ refresh / logout
    public async Task<AuthResponse> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        var hash = tokens.HashToken(refreshToken);
        var stored = await db.RefreshTokens.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.TokenHash == hash, ct)
            ?? throw new UnauthorizedException("Invalid refresh token.");

        if (stored.RevokedAt is not null)
        {
            // Token reuse: someone replayed an old token. Revoke the whole family for this user.
            await RevokeAllForUserAsync(stored.UserId, ct);
            throw new UnauthorizedException("Refresh token was already used. Please sign in again.");
        }
        if (stored.ExpiresAt <= DateTime.UtcNow)
            throw new UnauthorizedException("Refresh token expired. Please sign in again.");

        var user = await db.Users.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == stored.UserId && !u.IsDeleted, ct)
            ?? throw new UnauthorizedException("User not found.");
        EnsureUserCanSignIn(user);

        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == user.TenantId, ct)
            ?? throw new UnauthorizedException("Business not found.");
        EnsureTenantUsable(tenant);

        stored.RevokedAt = DateTime.UtcNow;
        return await IssueAsync(user, tenant, stored.RegisterId, stored, ct);
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken ct = default)
    {
        var hash = tokens.HashToken(refreshToken);
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.UserId == current.UserId, ct);
        if (stored is null || stored.RevokedAt is not null) return;

        stored.RevokedAt = DateTime.UtcNow;
        db.AuditLogs.Add(NewAudit(stored.TenantId, stored.UserId, current.UserName, AuditAction.Logout));
        await db.SaveChangesAsync(ct);
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest r, CancellationToken ct = default)
    {
        var userId = current.UserId ?? throw new UnauthorizedException("Not signed in.");
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new NotFoundException("User", userId);

        if (!hasher.Verify(user.PasswordHash, r.CurrentPassword))
            throw new BadRequestException("Current password is incorrect.");

        user.PasswordHash = hasher.Hash(r.NewPassword);
        db.AuditLogs.Add(NewAudit(user.TenantId, user.Id, user.Username, AuditAction.PasswordChanged));
        await db.SaveChangesAsync(ct);
        await RevokeAllForUserAsync(user.Id, ct);
    }

    public async Task<UserProfileDto> GetProfileAsync(CancellationToken ct = default)
    {
        var userId = current.UserId ?? throw new UnauthorizedException("Not signed in.");
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new NotFoundException("User", userId);
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == user.TenantId, ct);
        return await BuildProfileAsync(user, tenant, current.RegisterId, ct);
    }

    // ------------------------------------------------------------------ helpers
    private async Task<Tenant> FindActiveTenantByCodeAsync(string tenantCode, CancellationToken ct)
    {
        var code = tenantCode.Trim().ToLowerInvariant();
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Code == code, ct)
            ?? throw new UnauthorizedException(InvalidCredentials);
        EnsureTenantUsable(tenant);
        return tenant;
    }

    private static void EnsureTenantUsable(Tenant tenant)
    {
        if (!tenant.IsActive)
            throw new ForbiddenException("This business account is disabled.");
        if (tenant.PlanExpiresAt is DateTime exp && exp < DateTime.UtcNow)
            throw new ForbiddenException("Subscription has expired. Please renew to continue.");
    }

    private static void EnsureUserCanSignIn(AppUser user)
    {
        if (user.LockoutEnd is DateTime until && until > DateTime.UtcNow)
            throw new UnauthorizedException($"Account locked after too many failed attempts. Try again after {until:HH:mm} UTC.");
        if (!user.IsActive)
            throw new UnauthorizedException("This user is disabled.");
        if (user.IsServiceAccount)
            throw new UnauthorizedException("This account is used by an API key or integration and cannot sign in.");
    }

    private async Task RecordFailureAsync(AppUser user, CancellationToken ct)
    {
        user.FailedLoginCount++;
        var action = AuditAction.LoginFailed;
        if (user.FailedLoginCount >= MaxFailedAttempts)
        {
            user.LockoutEnd = DateTime.UtcNow.Add(LockoutDuration);
            user.FailedLoginCount = 0;
            action = AuditAction.Lockout;
        }
        db.AuditLogs.Add(NewAudit(user.TenantId, user.Id, user.Username, action));
        await db.SaveChangesAsync(ct);
    }

    private async Task<AuthResponse> SucceedAsync(AppUser user, Tenant tenant, Guid? registerId, AuditAction action, CancellationToken ct)
    {
        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        user.LastLoginAt = DateTime.UtcNow;
        db.AuditLogs.Add(NewAudit(tenant.Id, user.Id, user.Username, action));
        return await IssueAsync(user, tenant, registerId, null, ct);
    }

    private async Task<AuthResponse> IssueAsync(AppUser user, Tenant tenant, Guid? registerId, RefreshToken? replacing, CancellationToken ct)
    {
        var (access, accessExpires) = tokens.CreateAccessToken(user, tenant, registerId);
        var raw = tokens.GenerateRefreshToken();
        var refresh = new RefreshToken
        {
            TenantId = tenant.Id,
            UserId = user.Id,
            TokenHash = tokens.HashToken(raw),
            ExpiresAt = DateTime.UtcNow.AddDays(tokens.RefreshTokenDays),
            CreatedByIp = current.IpAddress,
            RegisterId = registerId
        };
        if (replacing is not null) replacing.ReplacedByTokenHash = refresh.TokenHash;

        db.RefreshTokens.Add(refresh);
        await db.SaveChangesAsync(ct);

        permissions.Invalidate(user.Id);
        var profile = await BuildProfileAsync(user, tenant, registerId, ct);
        return new AuthResponse(access, accessExpires, raw, refresh.ExpiresAt, profile);
    }

    private async Task<UserProfileDto> BuildProfileAsync(AppUser user, Tenant tenant, Guid? registerId, CancellationToken ct)
    {
        var roles = await db.Roles.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.TenantId == tenant.Id && !r.IsDeleted && r.UserRoles.Any(ur => ur.UserId == user.Id))
            .Select(r => r.Name)
            .ToListAsync(ct);

        var storeIds = user.IsOwner
            ? await db.Stores.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.TenantId == tenant.Id && !s.IsDeleted)
                .Select(s => s.Id).ToListAsync(ct)
            : await db.UserStores.AsNoTracking()
                .Where(us => us.UserId == user.Id)
                .Select(us => us.StoreId).ToListAsync(ct);

        var perms = await permissions.GetPermissionsAsync(user.Id, ct);

        return new UserProfileDto(
            user.Id, user.Username, user.FullName, user.IsOwner,
            tenant.Id, tenant.Code, tenant.Name, tenant.CurrencyCode, user.PreferredLanguage,
            registerId, roles, storeIds, perms.OrderBy(p => p).ToList());
    }

    private async Task RevokeAllForUserAsync(Guid userId, CancellationToken ct)
    {
        DateTime? now = DateTime.UtcNow;
        await db.RefreshTokens.IgnoreQueryFilters()
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    private AuditLog NewAudit(Guid tenantId, Guid? userId, string? userName, AuditAction action) => new()
    {
        TenantId = tenantId,
        UserId = userId,
        UserName = userName,
        Action = action,
        EntityName = nameof(AppUser),
        EntityId = userId?.ToString(),
        IpAddress = current.IpAddress,
        Timestamp = DateTime.UtcNow
    };
}
