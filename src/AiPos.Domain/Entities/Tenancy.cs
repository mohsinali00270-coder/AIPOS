using AiPos.Domain.Common;
using AiPos.Domain.Enums;

namespace AiPos.Domain.Entities;

/// <summary>One business account (SaaS customer). Holds one or more stores.</summary>
public class Tenant : BaseEntity
{
    public string Code { get; set; } = default!;
    public string Name { get; set; } = default!;
    public BusinessType BusinessType { get; set; }
    public string Country { get; set; } = "PK";
    public string CurrencyCode { get; set; } = "PKR";
    public string TimeZone { get; set; } = "Asia/Karachi";
    public string DefaultLanguage { get; set; } = "en";
    public SubscriptionPlan Plan { get; set; } = SubscriptionPlan.Trial;
    public DateTime? PlanExpiresAt { get; set; }
    public int MaxStores { get; set; } = 1;
    public int MaxRegisters { get; set; } = 2;
    public int MaxUsers { get; set; } = 5;
    public bool IsActive { get; set; } = true;

    /// <summary>Free-form tenant settings JSON (receipt, tax, negative stock, etc.).</summary>
    public string? Settings { get; set; }

    // ---- POS settings (Phase 3)
    /// <summary>Shelf prices already include tax (common in Pakistan retail).</summary>
    public bool PricesIncludeTax { get; set; } = true;

    /// <summary>Round bill totals to this step (1 = nearest rupee, 0 = no rounding).</summary>
    public decimal CashRoundingStep { get; set; } = 1;

    public bool AllowNegativeStock { get; set; } = true;

    /// <summary>Shift over/short beyond this amount flags the shift for review (SHF-05).</summary>
    public decimal OverShortAlertAmount { get; set; } = 500;

    /// <summary>Returns allowed within this many days of the sale (0 = no limit).</summary>
    public int ReturnDaysLimit { get; set; } = 30;

    public string? ReceiptHeader { get; set; }
    public string? ReceiptFooter { get; set; } = "Thank you for shopping with us!";
}

/// <summary>A physical branch with its own stock and registers.</summary>
public class Store : TenantEntity
{
    public string Code { get; set; } = default!;
    public string Name { get; set; } = default!;
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? TaxNumber { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<Register> Registers { get; set; } = new List<Register>();
}

/// <summary>A POS terminal / device in a store.</summary>
public class Register : TenantEntity
{
    public Guid StoreId { get; set; }
    public Store Store { get; set; } = default!;
    public string Code { get; set; } = default!;
    public string Name { get; set; } = default!;
    public string? DeviceId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? LastSeenAt { get; set; }
}
