using AiPos.Domain.Common;
using AiPos.Domain.Enums;

namespace AiPos.Domain.Entities;

// ============================================================ customers
public class Customer : TenantEntity
{
    public string? Code { get; set; }
    public string Name { get; set; } = default!;
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? Tags { get; set; }

    /// <summary>Matches PriceList.CustomerGroup (e.g. "Wholesale").</summary>
    public string? CustomerGroup { get; set; }

    public decimal CreditLimit { get; set; }

    /// <summary>Amount the customer owes (udhaar). Positive = receivable.</summary>
    public decimal Balance { get; set; }

    /// <summary>Store credit the customer can spend (from returns).</summary>
    public decimal StoreCredit { get; set; }

    public decimal LoyaltyPoints { get; set; }
    public bool IsTaxExempt { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }
    public DateTime? LastPurchaseAt { get; set; }
}

public class CustomerLedgerEntry : TenantEntity
{
    public Guid CustomerId { get; set; }
    public DateTime Date { get; set; }
    public LedgerEntryType Type { get; set; }

    /// <summary>Increases what the customer owes.</summary>
    public decimal Debit { get; set; }

    /// <summary>Decreases what the customer owes.</summary>
    public decimal Credit { get; set; }

    public decimal BalanceAfter { get; set; }
    public string? ReferenceType { get; set; }
    public Guid? ReferenceId { get; set; }
    public string? ReferenceNumber { get; set; }
    public PaymentMethod? PaymentMethod { get; set; }
    public string? Notes { get; set; }
    public DateTime? DueDate { get; set; }

    /// <summary>Shift where a cash payment was received (counts toward expected cash).</summary>
    public Guid? ShiftId { get; set; }
}

public class LoyaltyProgram : TenantEntity
{
    public bool IsEnabled { get; set; }

    /// <summary>Points earned per this much spend (e.g. 1 point per 100).</summary>
    public decimal SpendPerPoint { get; set; } = 100;

    /// <summary>Money value of one point when redeeming (e.g. 1 point = Rs 1).</summary>
    public decimal PointValue { get; set; } = 1;

    public decimal MinRedeemPoints { get; set; } = 100;

    /// <summary>Max share of a bill payable with points, 0-100.</summary>
    public decimal MaxRedeemPercent { get; set; } = 50;

    public int? ExpiryDays { get; set; } = 365;
}

public class LoyaltyTransaction : TenantEntity
{
    public Guid CustomerId { get; set; }
    public LoyaltyTransactionType Type { get; set; }
    public decimal Points { get; set; }
    public Guid? SaleId { get; set; }
    public Guid? ReturnId { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string? Notes { get; set; }
}

// ============================================================ shifts & cash
public class Shift : TenantEntity
{
    public Guid StoreId { get; set; }
    public Guid RegisterId { get; set; }
    public Register Register { get; set; } = default!;
    public Guid UserId { get; set; }
    public string UserName { get; set; } = default!;
    public ShiftStatus Status { get; set; } = ShiftStatus.Open;
    public DateTime OpenedAt { get; set; }
    public decimal OpeningFloat { get; set; }
    public DateTime? ClosedAt { get; set; }
    public Guid? ClosedBy { get; set; }
    public decimal? CountedCash { get; set; }
    public decimal? ExpectedCash { get; set; }
    public decimal? OverShort { get; set; }
    public bool RequiresReview { get; set; }
    public string? Notes { get; set; }

    /// <summary>JSON snapshot of the Z-report at close.</summary>
    public string? ZReportJson { get; set; }

    public ICollection<CashMovement> CashMovements { get; set; } = new List<CashMovement>();
}

public class CashMovement : TenantEntity
{
    public Guid ShiftId { get; set; }
    public CashMovementType Type { get; set; }
    public decimal Amount { get; set; }
    public string Reason { get; set; } = default!;
    public Guid UserId { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTime Date { get; set; }
}

// ============================================================ sales
public class Sale : TenantEntity
{
    public Guid StoreId { get; set; }
    public Guid RegisterId { get; set; }
    public Guid? ShiftId { get; set; }
    public Guid CashierId { get; set; }
    public string CashierName { get; set; } = default!;
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }

    /// <summary>Server number, e.g. MAIN-S-000123. Assigned when completed.</summary>
    public string? Number { get; set; }

    /// <summary>Number printed by an offline register before sync.</summary>
    public string? ClientNumber { get; set; }

    public SaleStatus Status { get; set; }
    public decimal Subtotal { get; set; }          // sum of line gross (price x qty)
    public decimal LineDiscountTotal { get; set; } // line + promotion discounts
    public decimal BillDiscount { get; set; }      // manual bill discount + coupon + bill promotions
    public decimal TaxTotal { get; set; }
    public decimal Rounding { get; set; }
    public decimal Total { get; set; }
    public decimal PaidTotal { get; set; }
    public decimal ChangeDue { get; set; }
    public decimal CostTotal { get; set; }

    public string? CouponCode { get; set; }
    public Guid? CouponId { get; set; }
    public decimal LoyaltyEarned { get; set; }
    public decimal LoyaltyRedeemed { get; set; }
    public decimal ReturnedTotal { get; set; }

    public string? Notes { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? DeviceCreatedAt { get; set; }
    public bool IsOffline { get; set; }
    public bool StockWarning { get; set; }
    public int PrintCount { get; set; }

    public DateTime? VoidedAt { get; set; }
    public Guid? VoidedBy { get; set; }
    public string? VoidReason { get; set; }

    /// <summary>Approvals given during this sale (discount, price override, credit limit), JSON array.</summary>
    public string? ApprovalsJson { get; set; }

    public ICollection<SaleLine> Lines { get; set; } = new List<SaleLine>();
    public ICollection<SalePayment> Payments { get; set; } = new List<SalePayment>();
}

public class SaleLine : TenantEntity
{
    public Guid SaleId { get; set; }
    public int LineNo { get; set; }
    public Guid ProductId { get; set; }
    public Guid VariantId { get; set; }
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public decimal Quantity { get; set; }
    public decimal BasePrice { get; set; }       // catalog / price-list price
    public decimal UnitPrice { get; set; }       // price charged per unit before discounts
    public Guid? PriceListId { get; set; }
    public bool PriceOverridden { get; set; }
    public string? OverrideReason { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal DiscountAmount { get; set; }  // manual line discount (money)
    public decimal PromotionDiscount { get; set; }
    public Guid? PromotionId { get; set; }
    public decimal BillDiscountShare { get; set; }
    public decimal TaxRate { get; set; }
    public decimal TaxAmount { get; set; }

    /// <summary>What the customer actually pays for this line, after all discounts, incl. tax.</summary>
    public decimal NetTotal { get; set; }

    public decimal UnitCost { get; set; }
    public decimal ReturnedQuantity { get; set; }
    public bool TrackStock { get; set; }
    public string? Note { get; set; }
}

public class SalePayment : TenantEntity
{
    public Guid SaleId { get; set; }
    public PaymentMethod Method { get; set; }
    public decimal Amount { get; set; }      // amount applied to the bill
    public decimal Tendered { get; set; }    // cash handed over
    public decimal Change { get; set; }
    public string? Reference { get; set; }   // card slip, wallet txn id...
    public decimal? LoyaltyPoints { get; set; }
    public DateTime Date { get; set; }
}

// ============================================================ returns
public class SaleReturn : TenantEntity
{
    public Guid StoreId { get; set; }
    public Guid RegisterId { get; set; }
    public Guid? ShiftId { get; set; }
    public Guid? OriginalSaleId { get; set; }
    public Guid? CustomerId { get; set; }
    public string? Number { get; set; }
    public string? ClientNumber { get; set; }
    public Guid ProcessedBy { get; set; }
    public string ProcessedByName { get; set; } = default!;
    public Guid? ApprovedBy { get; set; }
    public string Reason { get; set; } = default!;
    public RefundMethod RefundMethod { get; set; }
    public PaymentMethod RefundPaymentMethod { get; set; }
    public string? RefundReference { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal RefundTotal { get; set; }
    public decimal LoyaltyReversed { get; set; }
    public DateTime Date { get; set; }
    public bool IsOffline { get; set; }
    public bool IsVoid { get; set; }

    public ICollection<SaleReturnLine> Lines { get; set; } = new List<SaleReturnLine>();
}

public class SaleReturnLine : TenantEntity
{
    public Guid ReturnId { get; set; }
    public Guid? SaleLineId { get; set; }
    public Guid ProductId { get; set; }
    public Guid VariantId { get; set; }
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public decimal Quantity { get; set; }
    public decimal UnitRefund { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal LineTotal { get; set; }
    public decimal UnitCost { get; set; }
    public ReturnDisposition Disposition { get; set; }
}

// ============================================================ promotions & coupons
public class Promotion : TenantEntity
{
    public string Name { get; set; } = default!;
    public PromotionType Type { get; set; }
    public decimal Value { get; set; }            // % for PercentOff, amount for AmountOffBill
    public decimal BuyQuantity { get; set; }      // BuyXGetYFree
    public decimal GetQuantity { get; set; }
    public Guid? CategoryId { get; set; }
    public string? VariantIdsJson { get; set; }   // JSON array; empty = all items (or category)
    public decimal MinSubtotal { get; set; }
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public string? DaysOfWeek { get; set; }       // "Mon,Fri"; null = every day
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public Guid? StoreId { get; set; }
    public int Priority { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Coupon : TenantEntity
{
    public string Code { get; set; } = default!;
    public string? Description { get; set; }
    public DiscountType DiscountType { get; set; }
    public decimal Value { get; set; }
    public decimal MinSubtotal { get; set; }
    public decimal? MaxDiscount { get; set; }
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public int? UsageLimit { get; set; }
    public int UsedCount { get; set; }
    public bool IsActive { get; set; } = true;
}

// ============================================================ stock (minimal; extended in Phase 4)
public class StockLevel : TenantEntity
{
    public Guid StoreId { get; set; }
    public Guid VariantId { get; set; }
    public decimal Quantity { get; set; }

    // Phase 4: reorder settings per store (INV-07)
    public decimal ReorderLevel { get; set; }
    public decimal ReorderQuantity { get; set; }
    public DateTime? LastLowStockAlertAt { get; set; }
}

public class StockMovement : TenantEntity
{
    public Guid StoreId { get; set; }
    public Guid VariantId { get; set; }
    public StockMovementType Type { get; set; }
    public decimal Quantity { get; set; }   // signed: + in, - out
    public decimal UnitCost { get; set; }
    public decimal BalanceAfter { get; set; }
    public string? ReferenceType { get; set; }
    public Guid? ReferenceId { get; set; }
    public string? ReferenceNumber { get; set; }
    public DateTime Date { get; set; }
    public string? Notes { get; set; }
}

// ============================================================ numbering
public class DocumentSequence
{
    public int Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid StoreId { get; set; }
    public DocumentType DocumentType { get; set; }
    public long NextNumber { get; set; } = 1;
}
