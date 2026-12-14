using System.Security.Claims;
using System.Text.Encodings.Web;
using AiPos.Application.Common;
using AiPos.Infrastructure.Integrations;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AiPos.Api.Infrastructure;

/// <summary>
/// "X-Api-Key: aipos_xxxxxxxx_..." for third-party apps. The key signs in as its hidden service user, so the user's
/// role decides permissions and its stores decide store access — exactly like a person.
/// </summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AppDbContext db)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "ApiKey";
    public const string Header = "X-Api-Key";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(Header, out var values) || values.Count == 0) return AuthenticateResult.NoResult();
        var raw = values[0]?.Trim();
        if (string.IsNullOrEmpty(raw) || !raw.StartsWith("aipos_", StringComparison.Ordinal) || raw.Length > 200)
            return AuthenticateResult.Fail("Invalid API key.");

        var hash = ServiceAccounts.Sha256(raw);
        var key = await db.ApiKeys.IgnoreQueryFilters().FirstOrDefaultAsync(k => k.KeyHash == hash && !k.IsDeleted, Context.RequestAborted);
        if (key is null || key.IsRevoked || key.ExpiresAt is DateTime exp && exp <= DateTime.UtcNow)
            return AuthenticateResult.Fail("Invalid, revoked or expired API key.");

        var user = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == key.ServiceUserId && u.TenantId == key.TenantId && u.IsActive && !u.IsDeleted, Context.RequestAborted);
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == key.TenantId && t.IsActive, Context.RequestAborted);
        if (user is null || tenant is null) return AuthenticateResult.Fail("API key is not active.");
        if (tenant.PlanExpiresAt is DateTime planEnd && planEnd < DateTime.UtcNow) return AuthenticateResult.Fail("Subscription has expired.");

        // Record use at most every 5 minutes (no write on every request).
        if (key.LastUsedAt is null || key.LastUsedAt < DateTime.UtcNow.AddMinutes(-5))
        {
            var now = DateTime.UtcNow;
            await db.ApiKeys.IgnoreQueryFilters().Where(k => k.Id == key.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(k => k.LastUsedAt, now), Context.RequestAborted);
        }

        var identity = new ClaimsIdentity(
        [
            new Claim(AppClaims.UserId, user.Id.ToString()),
            new Claim(AppClaims.UserName, user.Username),
            new Claim(AppClaims.FullName, user.FullName),
            new Claim(AppClaims.TenantId, tenant.Id.ToString()),
            new Claim(AppClaims.TenantCode, tenant.Code),
            new Claim(AppClaims.IsOwner, "false"),
            new Claim("api_key", key.Prefix)
        ], Scheme, AppClaims.UserName, null);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme));
    }
}

/// <summary>Adds common security headers to every response.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        var h = context.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        h["X-Frame-Options"] = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") || path.StartsWithSegments("/health"))
            h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
        else if (!path.StartsWithSegments("/scalar") && !path.StartsWithSegments("/openapi"))
            // Web app (wwwroot): same-origin scripts only; inline styles for chart/layout attributes.
            h["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; connect-src 'self' ws: wss:; font-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
        return next(context);
    }
}
