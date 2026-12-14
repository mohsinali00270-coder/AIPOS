namespace AiPos.Application.Common;

/// <summary>Custom JWT claim names.</summary>
public static class AppClaims
{
    public const string UserId = "sub";
    public const string UserName = "name";
    public const string FullName = "full_name";
    public const string TenantId = "tid";
    public const string TenantCode = "tcode";
    public const string IsOwner = "owner";
    public const string RegisterId = "reg";
}
