using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(IAuthService auth) : ControllerBase
{
    /// <summary>Self sign-up: creates the business, first store, register, default roles and owner user.</summary>
    [HttpPost("register-tenant"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<AuthResponse> RegisterTenant(RegisterTenantRequest request, CancellationToken ct)
        => auth.RegisterTenantAsync(request, ct);

    [HttpPost("login"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<AuthResponse> Login(LoginRequest request, CancellationToken ct)
        => auth.LoginAsync(request, ct);

    /// <summary>Fast login on a register with username + 4-6 digit PIN.</summary>
    [HttpPost("pin-login"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<AuthResponse> PinLogin(PinLoginRequest request, CancellationToken ct)
        => auth.PinLoginAsync(request, ct);

    [HttpPost("refresh"), AllowAnonymous, EnableRateLimiting("auth")]
    public Task<AuthResponse> Refresh(RefreshRequest request, CancellationToken ct)
        => auth.RefreshAsync(request.RefreshToken, ct);

    [HttpPost("logout"), Authorize]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken ct)
    {
        await auth.LogoutAsync(request.RefreshToken, ct);
        return NoContent();
    }

    [HttpPost("change-password"), Authorize]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        await auth.ChangePasswordAsync(request, ct);
        return NoContent();
    }

    /// <summary>Current user, tenant, roles, stores and permission codes (for building menus).</summary>
    [HttpGet("me"), Authorize]
    public Task<UserProfileDto> Me(CancellationToken ct) => auth.GetProfileAsync(ct);
}
