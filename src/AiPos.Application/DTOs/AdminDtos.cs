using System.ComponentModel.DataAnnotations;
using AiPos.Domain.Enums;

namespace AiPos.Application.DTOs;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

// ---------------- Tenant ----------------
public sealed record TenantDto(
    Guid Id, string Code, string Name, BusinessType BusinessType, string Country, string CurrencyCode,
    string TimeZone, string DefaultLanguage, SubscriptionPlan Plan, DateTime? PlanExpiresAt,
    int MaxStores, int MaxRegisters, int MaxUsers, string? Settings);

public sealed record UpdateTenantRequest(
    [Required, StringLength(150)] string Name,
    BusinessType BusinessType,
    [Required, StringLength(64)] string TimeZone,
    [Required, StringLength(10)] string DefaultLanguage,
    [Required, StringLength(3, MinimumLength = 3)] string CurrencyCode,
    string? Settings);

// ---------------- Stores ----------------
public sealed record StoreDto(
    Guid Id, string Code, string Name, string? Address, string? City, string? Phone,
    string? Email, string? TaxNumber, bool IsActive, int RegisterCount, string? CustomFields);

public sealed record CreateStoreRequest(
    [Required, StringLength(20)] string Code,
    [Required, StringLength(150)] string Name,
    [StringLength(300)] string? Address,
    [StringLength(100)] string? City,
    [StringLength(30)] string? Phone,
    [EmailAddress, StringLength(150)] string? Email,
    [StringLength(50)] string? TaxNumber);

public sealed record UpdateStoreRequest(
    [Required, StringLength(20)] string Code,
    [Required, StringLength(150)] string Name,
    [StringLength(300)] string? Address,
    [StringLength(100)] string? City,
    [StringLength(30)] string? Phone,
    [EmailAddress, StringLength(150)] string? Email,
    [StringLength(50)] string? TaxNumber,
    bool IsActive);

// ---------------- Registers ----------------
public sealed record RegisterDto(
    Guid Id, Guid StoreId, string StoreName, string Code, string Name,
    string? DeviceId, bool IsActive, DateTime? LastSeenAt);

public sealed record CreateRegisterRequest(
    [Required] Guid StoreId,
    [Required, StringLength(20)] string Code,
    [Required, StringLength(100)] string Name,
    [StringLength(200)] string? DeviceId);

public sealed record UpdateRegisterRequest(
    [Required, StringLength(20)] string Code,
    [Required, StringLength(100)] string Name,
    [StringLength(200)] string? DeviceId,
    bool IsActive);

// ---------------- Users ----------------
public sealed record RoleRefDto(Guid Id, string Name);

public sealed record UserDto(
    Guid Id, string Username, string FullName, string? Email, string? Phone, bool IsActive,
    bool IsOwner, bool HasPin, DateTime? LastLoginAt, bool IsLockedOut,
    IReadOnlyList<RoleRefDto> Roles, IReadOnlyList<Guid> StoreIds);

public sealed record CreateUserRequest(
    [Required, StringLength(50, MinimumLength = 3)] string Username,
    [Required, StringLength(150)] string FullName,
    [EmailAddress, StringLength(150)] string? Email,
    [StringLength(30)] string? Phone,
    [Required, StringLength(100, MinimumLength = 8)] string Password,
    [RegularExpression(@"^\d{4,6}$", ErrorMessage = "PIN must be 4 to 6 digits.")] string? Pin,
    List<Guid> RoleIds,
    List<Guid> StoreIds);

public sealed record UpdateUserRequest(
    [Required, StringLength(150)] string FullName,
    [EmailAddress, StringLength(150)] string? Email,
    [StringLength(30)] string? Phone,
    bool IsActive,
    List<Guid> RoleIds,
    List<Guid> StoreIds);

public sealed record SetPinRequest(
    [Required, RegularExpression(@"^\d{4,6}$", ErrorMessage = "PIN must be 4 to 6 digits.")] string Pin);

public sealed record ResetPasswordRequest([Required, StringLength(100, MinimumLength = 8)] string NewPassword);

// ---------------- Roles & permissions ----------------
public sealed record RoleDto(
    Guid Id, string Name, string? Description, bool IsSystem, decimal MaxDiscountPercent,
    decimal? MaxRefundAmount, decimal? MaxCashOutAmount, int UserCount, IReadOnlyList<string> Permissions);

public sealed record SaveRoleRequest(
    [Required, StringLength(100)] string Name,
    [StringLength(300)] string? Description,
    [Range(0, 100)] decimal MaxDiscountPercent,
    [Range(0, double.MaxValue)] decimal? MaxRefundAmount,
    [Range(0, double.MaxValue)] decimal? MaxCashOutAmount,
    List<string> Permissions);

public sealed record PermissionItemDto(string Code, string Action, string Description);
public sealed record PermissionGroupDto(string Module, IReadOnlyList<PermissionItemDto> Permissions);

// ---------------- Audit ----------------
public sealed record AuditLogDto(
    long Id, DateTime Timestamp, Guid? UserId, string? UserName, AuditAction Action,
    string? EntityName, string? EntityId, string? OldValues, string? NewValues, string? IpAddress);
