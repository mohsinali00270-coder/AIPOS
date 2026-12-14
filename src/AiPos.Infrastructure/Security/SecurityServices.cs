using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace AiPos.Infrastructure.Security;

public sealed class JwtSettings
{
    public string Issuer { get; set; } = "AiPos";
    public string Audience { get; set; } = "AiPos.Clients";
    public string Key { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 60;
    public int RefreshTokenDays { get; set; } = 14;
}

public sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser, ITenantScope
{
    private Guid? _forcedTenant;
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    /// <summary>Background jobs (workflow worker) act for one tenant at a time, with no user.</summary>
    public void UseTenant(Guid tenantId) => _forcedTenant = tenantId;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;
    public Guid? UserId => ParseGuid(AppClaims.UserId);
    public Guid? TenantId => _forcedTenant ?? ParseGuid(AppClaims.TenantId);
    public Guid? RegisterId => ParseGuid(AppClaims.RegisterId);
    public string? UserName => Principal?.FindFirst(AppClaims.UserName)?.Value;
    public bool IsOwner => Principal?.FindFirst(AppClaims.IsOwner)?.Value == "true";
    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    private Guid? ParseGuid(string claim)
        => Guid.TryParse(Principal?.FindFirst(claim)?.Value, out var id) ? id : null;
}

public sealed class PasswordHasherService : IPasswordHasher
{
    private static readonly object Subject = new();
    private readonly PasswordHasher<object> _hasher = new();

    public string Hash(string secret) => _hasher.HashPassword(Subject, secret);

    public bool Verify(string hash, string secret)
        => _hasher.VerifyHashedPassword(Subject, hash, secret) != PasswordVerificationResult.Failed;
}

public sealed class TokenService(IOptions<JwtSettings> options) : ITokenService
{
    private readonly JwtSettings _settings = options.Value;

    public int RefreshTokenDays => _settings.RefreshTokenDays;

    public (string Token, DateTime ExpiresAt) CreateAccessToken(AppUser user, Tenant tenant, Guid? registerId = null)
    {
        var expires = DateTime.UtcNow.AddMinutes(_settings.AccessTokenMinutes);
        var claims = new List<Claim>
        {
            new(AppClaims.UserId, user.Id.ToString()),
            new(AppClaims.UserName, user.Username),
            new(AppClaims.FullName, user.FullName),
            new(AppClaims.TenantId, tenant.Id.ToString()),
            new(AppClaims.TenantCode, tenant.Code),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        if (user.IsOwner) claims.Add(new Claim(AppClaims.IsOwner, "true"));
        if (registerId is Guid reg) claims.Add(new Claim(AppClaims.RegisterId, reg.ToString()));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_settings.Key));
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = expires,
            Issuer = _settings.Issuer,
            Audience = _settings.Audience,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        };
        return (new JsonWebTokenHandler().CreateToken(descriptor), expires);
    }

    public string GenerateRefreshToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    public string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>Loads a user's permission codes from roles (cached 5 minutes, cleared on role/user changes).</summary>
public sealed class PermissionService(AppDbContext db, IMemoryCache cache) : IPermissionService
{
    private static string Key(Guid userId) => $"perms:{userId}";

    public async Task<IReadOnlySet<string>> GetPermissionsAsync(Guid userId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(Key(userId), out IReadOnlySet<string>? cached) && cached is not null)
            return cached;

        var user = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == userId && !u.IsDeleted && u.IsActive)
            .Select(u => new { u.IsOwner })
            .FirstOrDefaultAsync(ct);

        HashSet<string> set;
        if (user is null)
        {
            set = [];
        }
        else if (user.IsOwner)
        {
            set = Perms.All.Select(p => p.Code).ToHashSet();
        }
        else
        {
            var codes = await db.UserRoles.IgnoreQueryFilters().AsNoTracking()
                .Where(ur => ur.UserId == userId && !ur.Role.IsDeleted)
                .SelectMany(ur => ur.Role.RolePermissions.Select(rp => rp.PermissionCode))
                .Distinct()
                .ToListAsync(ct);
            set = codes.ToHashSet();
        }

        cache.Set(Key(userId), (IReadOnlySet<string>)set, TimeSpan.FromMinutes(5));
        return set;
    }

    public async Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken ct = default)
        => (await GetPermissionsAsync(userId, ct)).Contains(permission);

    public void Invalidate(Guid userId) => cache.Remove(Key(userId));
}

public sealed class StoreAccess(AppDbContext db, ICurrentUser me) : IStoreAccess
{
    public async Task<IReadOnlyList<Guid>?> GetAllowedStoreIdsAsync(CancellationToken ct = default)
    {
        if (me.IsOwner) return null;
        // System context: a background job acting for a tenant (no user) may touch every store of that tenant.
        if (me.UserId is null && !me.IsAuthenticated && me.TenantId is not null) return null;
        if (me.UserId is not Guid userId) return [];
        return await db.UserStores.AsNoTracking()
            .Where(us => us.UserId == userId)
            .Select(us => us.StoreId)
            .ToListAsync(ct);
    }

    public async Task EnsureCanAccessAsync(Guid storeId, CancellationToken ct = default)
    {
        var allowed = await GetAllowedStoreIdsAsync(ct);
        if (allowed is not null && !allowed.Contains(storeId))
            throw new ForbiddenException("You do not have access to this store.");
    }
}
