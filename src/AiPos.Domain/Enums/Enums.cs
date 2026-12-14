namespace AiPos.Domain.Enums;

public enum BusinessType
{
    Retail = 0,
    Grocery = 1,
    Pharmacy = 2,
    Restaurant = 3,
    Garments = 4,
    Electronics = 5,
    Other = 99
}

public enum SubscriptionPlan
{
    Trial = 0,
    Starter = 1,
    Standard = 2,
    Enterprise = 3
}

public enum AuditAction
{
    Create = 0,
    Update = 1,
    Delete = 2,
    Login = 10,
    LoginFailed = 11,
    PinLogin = 12,
    Logout = 13,
    PasswordChanged = 14,
    Lockout = 15,
    Approval = 20,
    ApprovalFailed = 21
}
