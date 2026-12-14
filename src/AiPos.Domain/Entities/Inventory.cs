using AiPos.Domain.Common;
using AiPos.Domain.Enums;

namespace AiPos.Domain.Entities;

/// <summary>A received lot with its own expiry (PRD-05). Sales consume the earliest expiry first (FEFO).</summary>
public class StockBatch : TenantEntity
{
    public Guid StoreId { get; set; }
    public Guid VariantId { get; set; }
    public string BatchNo { get; set; } = default!;
    public DateOnly? ExpiryDate { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public DateTime ReceivedAt { get; set; }
    public string? SourceType { get; set; }
    public Guid? SourceId { get; set; }
}

public class StockAdjustment : TenantEntity
{
    public Guid StoreId { get; set; }
    public string Number { get; set; } = default!;
    public AdjustmentStatus Status { get; set; }
    public string Reason { get; set; } = default!;   // Damage, Expired, Theft, Correction, Opening...
    public string? Notes { get; set; }
    public Guid RequestedBy { get; set; }
    public string RequestedByName { get; set; } = default!;
    public Guid? ApprovedBy { get; set; }
    public DateTime? PostedAt { get; set; }
    public decimal ValueChange { get; set; }
    public ICollection<StockAdjustmentLine> Lines { get; set; } = new List<StockAdjustmentLine>();
}

public class StockAdjustmentLine : TenantEntity
{
    public Guid AdjustmentId { get; set; }
    public Guid VariantId { get; set; }
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public decimal Quantity { get; set; }   // signed: + adds stock, - removes
    public decimal UnitCost { get; set; }
    public string? BatchNo { get; set; }
    public DateOnly? ExpiryDate { get; set; }
}

public class StockTransfer : TenantEntity
{
    public string Number { get; set; } = default!;
    public Guid FromStoreId { get; set; }
    public Guid ToStoreId { get; set; }
    public TransferStatus Status { get; set; }
    public string? Notes { get; set; }
    public Guid RequestedBy { get; set; }
    public string RequestedByName { get; set; } = default!;
    public DateTime? DispatchedAt { get; set; }
    public Guid? DispatchedBy { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public Guid? ReceivedBy { get; set; }
    public ICollection<StockTransferLine> Lines { get; set; } = new List<StockTransferLine>();
}

public class StockTransferLine : TenantEntity
{
    public Guid TransferId { get; set; }
    public Guid VariantId { get; set; }
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public decimal QuantityRequested { get; set; }
    public decimal QuantityDispatched { get; set; }
    public decimal QuantityReceived { get; set; }
    public decimal UnitCost { get; set; }
}

public class StockCount : TenantEntity
{
    public Guid StoreId { get; set; }
    public string Number { get; set; } = default!;
    public StockCountType Type { get; set; }
    public StockCountStatus Status { get; set; }
    public Guid? CategoryId { get; set; }

    /// <summary>Counters do not see system quantities (INV-04).</summary>
    public bool IsBlind { get; set; } = true;

    public string? Notes { get; set; }
    public Guid StartedBy { get; set; }
    public string StartedByName { get; set; } = default!;
    public DateTime StartedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? PostedAt { get; set; }
    public Guid? ApprovedBy { get; set; }
    public ICollection<StockCountLine> Lines { get; set; } = new List<StockCountLine>();
}

public class StockCountLine : TenantEntity
{
    public Guid CountId { get; set; }
    public Guid VariantId { get; set; }
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public decimal SystemQuantity { get; set; }   // snapshot when the count started
    public decimal? CountedQuantity { get; set; }
    public decimal UnitCost { get; set; }
    public DateTime? CountedAt { get; set; }
    public Guid? CountedBy { get; set; }
}

// ============================================================ purchasing
public class Supplier : TenantEntity
{
    public string? Code { get; set; }
    public string Name { get; set; } = default!;
    public string? ContactPerson { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? TaxNumber { get; set; }
    public int PaymentTermsDays { get; set; }
    public int LeadTimeDays { get; set; } = 3;

    /// <summary>What we owe the supplier (payable).</summary>
    public decimal Balance { get; set; }

    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }
}

public class SupplierLedgerEntry : TenantEntity
{
    public Guid SupplierId { get; set; }
    public DateTime Date { get; set; }
    public SupplierLedgerType Type { get; set; }

    /// <summary>Reduces what we owe.</summary>
    public decimal Debit { get; set; }

    /// <summary>Increases what we owe.</summary>
    public decimal Credit { get; set; }

    public decimal BalanceAfter { get; set; }
    public string? ReferenceType { get; set; }
    public Guid? ReferenceId { get; set; }
    public string? ReferenceNumber { get; set; }
    public PaymentMethod? PaymentMethod { get; set; }
    public string? Notes { get; set; }
    public DateTime? DueDate { get; set; }
}

public class PurchaseOrder : TenantEntity
{
    public string Number { get; set; } = default!;
    public Guid SupplierId { get; set; }
    public Supplier Supplier { get; set; } = default!;
    public Guid StoreId { get; set; }
    public PurchaseOrderStatus Status { get; set; }
    public PurchaseOrderSource Source { get; set; }
    public DateTime OrderDate { get; set; }
    public DateTime? ExpectedDate { get; set; }
    public string? Notes { get; set; }
    public decimal Subtotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal Total { get; set; }
    public string CreatedByName { get; set; } = default!;
    public Guid? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string? RejectReason { get; set; }
    public ICollection<PurchaseOrderLine> Lines { get; set; } = new List<PurchaseOrderLine>();
}

public class PurchaseOrderLine : TenantEntity
{
    public Guid PurchaseOrderId { get; set; }
    public Guid VariantId { get; set; }
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal TaxRate { get; set; }
    public decimal LineTotal { get; set; }
    public decimal ReceivedQuantity { get; set; }
}

public class GoodsReceipt : TenantEntity
{
    public string Number { get; set; } = default!;
    public Guid SupplierId { get; set; }
    public Guid StoreId { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public string? SupplierInvoiceNo { get; set; }
    public DateTime ReceivedAt { get; set; }
    public string ReceivedByName { get; set; } = default!;
    public decimal Subtotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal Total { get; set; }
    public DateTime? DueDate { get; set; }
    public string? Notes { get; set; }

    /// <summary>Cost and quantity differences against the PO (PUR-03), JSON array of text.</summary>
    public string? WarningsJson { get; set; }

    public ICollection<GoodsReceiptLine> Lines { get; set; } = new List<GoodsReceiptLine>();
}

public class GoodsReceiptLine : TenantEntity
{
    public Guid ReceiptId { get; set; }
    public Guid? PurchaseOrderLineId { get; set; }
    public Guid VariantId { get; set; }
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal? OrderedUnitCost { get; set; }
    public decimal TaxRate { get; set; }
    public decimal LineTotal { get; set; }
    public string? BatchNo { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public decimal ReturnedQuantity { get; set; }
}

public class PurchaseReturn : TenantEntity
{
    public string Number { get; set; } = default!;
    public Guid SupplierId { get; set; }
    public Guid StoreId { get; set; }
    public Guid? GoodsReceiptId { get; set; }
    public string Reason { get; set; } = default!;
    public decimal Total { get; set; }
    public DateTime Date { get; set; }
    public string CreatedByName { get; set; } = default!;
    public ICollection<PurchaseReturnLine> Lines { get; set; } = new List<PurchaseReturnLine>();
}

public class PurchaseReturnLine : TenantEntity
{
    public Guid ReturnId { get; set; }
    public Guid? GoodsReceiptLineId { get; set; }
    public Guid VariantId { get; set; }
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal LineTotal { get; set; }
    public string? BatchNo { get; set; }
}

// ============================================================ workflows
public class WorkflowDefinition : TenantEntity
{
    public string Name { get; set; } = default!;
    public string? Description { get; set; }

    /// <summary>PurchaseOrder, StockAdjustment, StockCount, StockTransfer, GoodsReceipt, Sale, Return, Customer, Product, Stock, Daily.</summary>
    public string Entity { get; set; } = default!;

    public WorkflowTrigger Trigger { get; set; }
    public bool IsActive { get; set; } = true;
    public int? PublishedVersion { get; set; }

    /// <summary>Editable definition (conditions + steps) not yet published.</summary>
    public string DraftJson { get; set; } = "{}";

    /// <summary>For Schedule triggers: local time of day "HH:mm".</summary>
    public string? ScheduleTime { get; set; }
    public DateTime? LastScheduledRunAt { get; set; }
}

public class WorkflowVersion : TenantEntity
{
    public Guid DefinitionId { get; set; }
    public int Version { get; set; }
    public string DefinitionJson { get; set; } = default!;
    public DateTime PublishedAt { get; set; }
    public string PublishedByName { get; set; } = default!;
}

public class WorkflowInstance : TenantEntity
{
    public Guid DefinitionId { get; set; }
    public Guid VersionId { get; set; }
    public string WorkflowName { get; set; } = default!;
    public string Entity { get; set; } = default!;
    public Guid? RecordId { get; set; }
    public string? RecordNumber { get; set; }
    public WorkflowInstanceStatus Status { get; set; }
    public int StepIndex { get; set; }
    public string ContextJson { get; set; } = "{}";
    public string? StartedByName { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? NextRunAt { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
}

public class WorkflowStepLog : TenantEntity
{
    public Guid InstanceId { get; set; }
    public int StepIndex { get; set; }
    public string StepType { get; set; } = default!;
    public string Status { get; set; } = default!;   // done, skipped, waiting, failed, retry
    public string? Message { get; set; }
    public int DurationMs { get; set; }
    public DateTime At { get; set; }
}

public class ApprovalRequest : TenantEntity
{
    public Guid InstanceId { get; set; }
    public int StepIndex { get; set; }
    public string Title { get; set; } = default!;
    public string? Details { get; set; }
    public string Entity { get; set; } = default!;
    public Guid? RecordId { get; set; }
    public string? RecordNumber { get; set; }

    /// <summary>any = one approver decides; all = every listed role/user must approve.</summary>
    public string Mode { get; set; } = "any";

    public string? ApproverRoleIdsJson { get; set; }
    public string? ApproverUserIdsJson { get; set; }
    public string? DecisionsJson { get; set; }
    public ApprovalStatus Status { get; set; }
    public DateTime? DueAt { get; set; }
    public string? OnTimeout { get; set; }           // escalate | reject | approve
    public string? EscalateToRoleIdsJson { get; set; }
    public DateTime? EscalatedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public string? DecidedByName { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? Comment { get; set; }
}

public class Notification : TenantEntity
{
    public Guid? UserId { get; set; }
    public NotificationChannel Channel { get; set; }
    public string? Recipient { get; set; }          // phone / email for outbound channels
    public string Title { get; set; } = default!;
    public string Body { get; set; } = default!;
    public string? Link { get; set; }
    public string? Entity { get; set; }
    public Guid? RecordId { get; set; }
    public bool IsRead { get; set; }
    public DateTime? ReadAt { get; set; }
    public DeliveryStatus DeliveryStatus { get; set; }

    // Phase 7: outbound delivery (WhatsApp / SMS / email)
    public int DeliveryAttempts { get; set; }
    public DateTime? SentAt { get; set; }
    public string? DeliveryError { get; set; }

    /// <summary>WhatsApp template to use instead of the staff-alert template (customer receipts, reminders).</summary>
    public string? TemplateName { get; set; }

    /// <summary>JSON array of template body variables.</summary>
    public string? TemplateParamsJson { get; set; }
}
