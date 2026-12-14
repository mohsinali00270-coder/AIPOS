using System.ComponentModel.DataAnnotations;
using AiPos.Domain.Enums;

namespace AiPos.Application.DTOs;

public sealed record RegisterTenantRequest(
    [Required, StringLength(30, MinimumLength = 3), RegularExpression("^[a-zA-Z0-9-]+$", ErrorMessage = "Use letters, digits and dashes only.")]
    string TenantCode,
    [Required, StringLength(150)] string BusinessName,
    BusinessType BusinessType,
    [Required, StringLength(50, MinimumLength = 3)] string OwnerUsername,
    [Required, StringLength(150)] string OwnerFullName,
    [EmailAddress, StringLength(150)] string? OwnerEmail,
    [Phone, StringLength(30)] string? OwnerPhone,
    [Required, StringLength(100, MinimumLength = 8)] string Password,
    [Required, StringLength(150)] string FirstStoreName,
    [StringLength(100)] string? City,
    [StringLength(3, MinimumLength = 3)] string CurrencyCode = "PKR",
    [StringLength(2, MinimumLength = 2)] string Country = "PK",
    [StringLength(64)] string TimeZone = "Asia/Karachi");

public sealed record LoginRequest(
    [Required] string TenantCode,
    [Required] string Username,
    [Required] string Password);

public sealed record PinLoginRequest(
    [Required] Guid RegisterId,
    [Required] string Username,
    [Required, RegularExpression(@"^\d{4,6}$", ErrorMessage = "PIN must be 4 to 6 digits.")] string Pin);

public sealed record RefreshRequest([Required] string RefreshToken);

public sealed record ChangePasswordRequest(
    [Required] string CurrentPassword,
    [Required, StringLength(100, MinimumLength = 8)] string NewPassword);

public sealed record UserProfileDto(
    Guid Id,
    string Username,
    string FullName,
    bool IsOwner,
    Guid TenantId,
    string TenantCode,
    string TenantName,
    string CurrencyCode,
    string Language,
    Guid? RegisterId,
    IReadOnlyList<string> Roles,
    IReadOnlyList<Guid> StoreIds,
    IReadOnlyList<string> Permissions);

public sealed record AuthResponse(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt,
    UserProfileDto User);
