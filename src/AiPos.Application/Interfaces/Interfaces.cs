using AiPos.Application.DTOs;
using AiPos.Domain.Entities;

namespace AiPos.Application.Interfaces;

public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    Guid? UserId { get; }
    Guid? TenantId { get; }
    string? UserName { get; }
    bool IsOwner { get; }
    Guid? RegisterId { get; }
    string? IpAddress { get; }
}

public interface IPasswordHasher
{
    string Hash(string secret);
    bool Verify(string hash, string secret);
}

public interface ITokenService
{
    int RefreshTokenDays { get; }
    (string Token, DateTime ExpiresAt) CreateAccessToken(AppUser user, Tenant tenant, Guid? registerId = null);
    string GenerateRefreshToken();
    string HashToken(string token);
}

public interface IPermissionService
{
    Task<IReadOnlySet<string>> GetPermissionsAsync(Guid userId, CancellationToken ct = default);
    Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken ct = default);
    void Invalidate(Guid userId);
}

/// <summary>Which stores the current user may see. Null = all stores (owner).</summary>
public interface IStoreAccess
{
    Task<IReadOnlyList<Guid>?> GetAllowedStoreIdsAsync(CancellationToken ct = default);
    Task EnsureCanAccessAsync(Guid storeId, CancellationToken ct = default);
}

public interface IAuthService
{
    Task<AuthResponse> RegisterTenantAsync(RegisterTenantRequest request, CancellationToken ct = default);
    Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default);
    Task<AuthResponse> PinLoginAsync(PinLoginRequest request, CancellationToken ct = default);
    Task<AuthResponse> RefreshAsync(string refreshToken, CancellationToken ct = default);
    Task LogoutAsync(string refreshToken, CancellationToken ct = default);
    Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default);
    Task<UserProfileDto> GetProfileAsync(CancellationToken ct = default);
}
