using AiPos.Domain.Common;

namespace AiPos.Domain.Entities;

public enum IntegrationProvider
{
    Fbr = 1,
    WhatsApp = 2,
    Sms = 3,
    Email = 4,
    JazzCash = 5,
    Easypaisa = 6,
    WooCommerce = 7,
    Shopify = 8
}

public enum OutboxStatus { Pending = 0, Done = 1, Failed = 2, Dead = 3 }
public enum FiscalStatus { Pending = 0, Posted = 1, Failed = 2, Skipped = 3 }
public enum WalletPaymentStatus { Pending = 0, Succeeded = 1, Failed = 2, Expired = 3 }

/// <summary>
/// One connection to an outside service per tenant and provider (Phase 7). Secrets (tokens, passwords, salts) are
/// encrypted with ASP.NET Data Protection; non-secret settings are plain JSON.
/// </summary>
public class IntegrationConnection : TenantEntity
{
    public IntegrationProvider Provider { get; set; }
    public bool IsEnabled { get; set; }
    public bool IsSandbox { get; set; } = true;
    public string SettingsJson { get; set; } = "{}";
    public string? EncryptedSecrets { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public DateTime? LastErrorAt { get; set; }
    public string? LastError { get; set; }

    /// <summary>E-commerce: orders created after this time have been imported.</summary>
    public DateTime? SyncCursor { get; set; }
}

/// <summary>Every outbound call to an outside service: what, when, how long, and whether it worked.</summary>
public class IntegrationLog : TenantEntity
{
    public string Provider { get; set; } = default!;
    public string Operation { get; set; } = default!;
    public Guid? RecordId { get; set; }
    public string? RecordNumber { get; set; }
    public bool Success { get; set; }
    public int? StatusCode { get; set; }
    public int DurationMs { get; set; }
    public string? Request { get; set; }
    public string? Response { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Reliable delivery queue (transactional outbox). Business events are written in the same database as the sale;
/// a worker turns them into FBR posts, webhooks and e-commerce stock updates, with retries and back-off.
/// </summary>
public class OutboxMessage : TenantEntity
{
    /// <summary>event | webhook | fbr | shop-stock</summary>
    public string Type { get; set; } = default!;

    /// <summary>For events and webhooks: sale.completed, return.created, stock.low, approval.requested...</summary>
    public string? EventName { get; set; }

    public string PayloadJson { get; set; } = "{}";
    public Guid? RecordId { get; set; }
    public Guid? SubscriptionId { get; set; }
    public IntegrationProvider? Provider { get; set; }
    public OutboxStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAt { get; set; }
    public string? LastError { get; set; }
}

/// <summary>A third-party URL that receives signed event notifications (12.1 "Webhooks").</summary>
public class WebhookSubscription : TenantEntity
{
    public string Name { get; set; } = default!;
    public string Url { get; set; } = default!;

    /// <summary>Signing secret, encrypted. Shown once when created.</summary>
    public string EncryptedSecret { get; set; } = default!;

    /// <summary>JSON array of event names, or ["*"] for all.</summary>
    public string EventsJson { get; set; } = "[\"*\"]";

    public bool IsActive { get; set; } = true;
    public int ConsecutiveFailures { get; set; }
    public DateTime? LastDeliveryAt { get; set; }
    public int? LastStatusCode { get; set; }
    public DateTime? DisabledAt { get; set; }
}

/// <summary>An API key for a third-party app. It signs in as a hidden service user, so roles, store access and audit work unchanged.</summary>
public class ApiKey : TenantEntity
{
    public string Name { get; set; } = default!;

    /// <summary>First characters of the key, shown in lists to tell keys apart.</summary>
    public string Prefix { get; set; } = default!;

    /// <summary>SHA-256 of the full key. The key itself is never stored.</summary>
    public string KeyHash { get; set; } = default!;

    public Guid ServiceUserId { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public bool IsRevoked { get; set; }
    public string CreatedByName { get; set; } = default!;
}

/// <summary>A sale or return reported to FBR (POS integration). One row per USIN; retries keep the same USIN.</summary>
public class FiscalInvoice : TenantEntity
{
    public Guid StoreId { get; set; }
    public Guid? SaleId { get; set; }
    public Guid? ReturnId { get; set; }

    /// <summary>Our unique invoice number sent to FBR (USIN).</summary>
    public string Usin { get; set; } = default!;

    /// <summary>1 = new sale, 3 = credit note (return).</summary>
    public int InvoiceType { get; set; } = 1;

    public string? RefUsin { get; set; }
    public decimal TotalBillAmount { get; set; }
    public FiscalStatus Status { get; set; }
    public string? FbrInvoiceNumber { get; set; }
    public DateTime? PostedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public string? RequestJson { get; set; }
}

/// <summary>A mobile-wallet payment started from the register (JazzCash / Easypaisa). The register adds it to the sale once it succeeds.</summary>
public class WalletPayment : TenantEntity
{
    public IntegrationProvider Provider { get; set; }
    public Guid StoreId { get; set; }
    public Guid? RegisterId { get; set; }
    public Guid? SaleId { get; set; }
    public decimal Amount { get; set; }
    public string MobileNumber { get; set; } = default!;
    public string TxnRef { get; set; } = default!;
    public WalletPaymentStatus Status { get; set; }
    public string? ProviderCode { get; set; }
    public string? ProviderMessage { get; set; }
    public string? ProviderTxnId { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string CreatedByName { get; set; } = default!;
}

/// <summary>An online-shop order imported as a sale (Shopify / WooCommerce). Unique per shop order, so imports never double up.</summary>
public class ExternalOrder : TenantEntity
{
    public IntegrationProvider Provider { get; set; }
    public string ExternalId { get; set; } = default!;
    public string? ExternalNumber { get; set; }
    public Guid? SaleId { get; set; }
    public decimal Total { get; set; }
    public string Status { get; set; } = default!;
    public string? Error { get; set; }
    public DateTime OrderedAt { get; set; }
}

/// <summary>Link between our item and the online shop's product/variant (filled automatically by SKU).</summary>
public class ExternalProductLink : TenantEntity
{
    public IntegrationProvider Provider { get; set; }
    public Guid VariantId { get; set; }
    public string ExternalProductId { get; set; } = default!;
    public string? ExternalVariantId { get; set; }
    public string? ExternalInventoryItemId { get; set; }
    public DateTime? LastPushedAt { get; set; }
    public decimal? LastPushedQuantity { get; set; }
}
