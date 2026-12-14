using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using AiPos.Application.Workflows;
using AiPos.Domain.Enums;

namespace AiPos.Application.DTOs;

// ============================================================ stock
public sealed record StockItemDto(
    Guid StoreId, Guid VariantId, Guid ProductId, string Sku, string Name, string? CategoryName, string Unit,
    decimal Quantity, decimal InTransit, decimal ReorderLevel, decimal ReorderQuantity, decimal? UnitCost, decimal? Value, bool IsLow);

public sealed record ReorderLevelInput([Required] Guid StoreId, [Required] Guid VariantId,
    [Range(0, double.MaxValue)] decimal ReorderLevel, [Range(0, double.MaxValue)] decimal ReorderQuantity);

public sealed record StockMovementDto(
    Guid Id, DateTime Date, Guid StoreId, Guid VariantId, string? Sku, StockMovementType Type, decimal Quantity,
    decimal BalanceAfter, decimal UnitCost, string? ReferenceType, Guid? ReferenceId, string? ReferenceNumber, string? Notes);

public sealed record BatchDto(Guid Id, Guid StoreId, Guid VariantId, string Sku, string Name, string BatchNo, DateOnly? ExpiryDate,
    int? DaysToExpiry, decimal Quantity, decimal UnitCost, DateTime ReceivedAt);

public sealed record BatchWriteOffRequest([Range(0.001, double.MaxValue)] decimal Quantity, [Required, StringLength(200)] string Reason);

public sealed record InventoryAlertsDto(
    IReadOnlyList<StockItemDto> LowStock, IReadOnlyList<StockItemDto> NegativeStock,
    IReadOnlyList<BatchDto> NearExpiry, IReadOnlyList<BatchDto> Expired);

public sealed record ValuationRowDto(string Category, int Items, decimal Quantity, decimal Value);
public sealed record ValuationDto(Guid? StoreId, decimal TotalQuantity, decimal TotalValue, IReadOnlyList<ValuationRowDto> ByCategory);

// ============================================================ adjustments
public sealed record AdjustmentLineInput([Required] Guid VariantId, decimal Quantity, [Range(0, double.MaxValue)] decimal? UnitCost,
    [StringLength(50)] string? BatchNo, DateOnly? ExpiryDate);

public sealed record CreateAdjustmentRequest(
    [Required] Guid StoreId,
    [Required, StringLength(50)] string Reason,
    [StringLength(500)] string? Notes,
    [Required, MinLength(1)] List<AdjustmentLineInput> Lines,
    bool Submit);

public sealed record AdjustmentLineDto(Guid VariantId, string Sku, string Name, decimal Quantity, decimal UnitCost, string? BatchNo, DateOnly? ExpiryDate);

public sealed record AdjustmentDto(
    Guid Id, string Number, Guid StoreId, AdjustmentStatus Status, string Reason, string? Notes, string RequestedByName,
    decimal ValueChange, DateTime CreatedAt, DateTime? PostedAt, IReadOnlyList<AdjustmentLineDto> Lines);

public sealed record DecisionRequest([StringLength(500)] string? Comment);

// ============================================================ transfers
public sealed record TransferLineInput([Required] Guid VariantId, [Range(0.001, double.MaxValue)] decimal Quantity);

public sealed record CreateTransferRequest(
    [Required] Guid FromStoreId,
    [Required] Guid ToStoreId,
    [StringLength(500)] string? Notes,
    [Required, MinLength(1)] List<TransferLineInput> Lines);

/// <summary>Quantities per variant actually sent / received. Omitted lines use the requested / dispatched quantity.</summary>
public sealed record TransferQuantitiesRequest(List<TransferLineInput>? Lines, [StringLength(500)] string? Notes);

public sealed record TransferLineDto(Guid VariantId, string Sku, string Name, decimal QuantityRequested, decimal QuantityDispatched,
    decimal QuantityReceived, decimal UnitCost);

public sealed record TransferDto(
    Guid Id, string Number, Guid FromStoreId, string FromStoreName, Guid ToStoreId, string ToStoreName, TransferStatus Status,
    string? Notes, string RequestedByName, DateTime CreatedAt, DateTime? DispatchedAt, DateTime? ReceivedAt, IReadOnlyList<TransferLineDto> Lines);

// ============================================================ stock counts
public sealed record StartCountRequest(
    [Required] Guid StoreId,
    StockCountType Type,
    Guid? CategoryId,
    List<Guid>? VariantIds,
    bool IsBlind,
    [StringLength(500)] string? Notes);

/// <summary>Counted quantities by variant id, SKU or barcode. Counting the same item again adds (scan mode) when Add is true.</summary>
public sealed record CountEntry(Guid? VariantId, [StringLength(64)] string? Code, [Range(0, double.MaxValue)] decimal Quantity);
public sealed record EnterCountsRequest([Required, MinLength(1)] List<CountEntry> Entries, bool Add);

public sealed record CountLineDto(Guid VariantId, string Sku, string Name, decimal? SystemQuantity, decimal? CountedQuantity,
    decimal? Variance, decimal? VarianceValue);

public sealed record StockCountDto(
    Guid Id, string Number, Guid StoreId, StockCountType Type, StockCountStatus Status, bool IsBlind, string? Notes,
    string StartedByName, DateTime StartedAt, DateTime? SubmittedAt, DateTime? PostedAt,
    int ItemCount, int CountedItems, decimal? VarianceValue, IReadOnlyList<CountLineDto> Lines);

// ============================================================ suppliers & purchasing
public sealed record SupplierDto(
    Guid Id, string? Code, string Name, string? ContactPerson, string? Phone, string? Email, string? Address, string? City,
    string? TaxNumber, int PaymentTermsDays, int LeadTimeDays, decimal Balance, bool IsActive, string? Notes,
    Dictionary<string, JsonElement> CustomFields);

public sealed record SaveSupplierRequest(
    [StringLength(30)] string? Code,
    [Required, StringLength(150)] string Name,
    [StringLength(100)] string? ContactPerson,
    [StringLength(30)] string? Phone,
    [EmailAddress, StringLength(150)] string? Email,
    [StringLength(300)] string? Address,
    [StringLength(100)] string? City,
    [StringLength(50)] string? TaxNumber,
    [Range(0, 365)] int PaymentTermsDays,
    [Range(0, 365)] int LeadTimeDays,
    bool IsActive,
    [StringLength(1000)] string? Notes,
    Dictionary<string, JsonElement>? CustomFields);

public sealed record SupplierLedgerDto(Guid Id, DateTime Date, SupplierLedgerType Type, decimal Debit, decimal Credit, decimal BalanceAfter,
    string? ReferenceType, Guid? ReferenceId, string? ReferenceNumber, PaymentMethod? PaymentMethod, string? Notes, DateTime? DueDate);

public sealed record SupplierPaymentRequest(
    [Range(0.01, double.MaxValue)] decimal Amount,
    PaymentMethod Method,
    [StringLength(100)] string? Reference,
    [StringLength(300)] string? Notes);

public sealed record PoLineInput([Required] Guid VariantId, [Range(0.001, double.MaxValue)] decimal Quantity, [Range(0, double.MaxValue)] decimal? UnitCost);

public sealed record SavePurchaseOrderRequest(
    [Required] Guid SupplierId,
    [Required] Guid StoreId,
    DateTime? ExpectedDate,
    [StringLength(500)] string? Notes,
    [Required, MinLength(1)] List<PoLineInput> Lines);

public sealed record PoLineDto(Guid Id, Guid VariantId, string Sku, string Name, decimal Quantity, decimal UnitCost, decimal TaxRate,
    decimal LineTotal, decimal ReceivedQuantity, decimal RemainingQuantity);

public sealed record PurchaseOrderDto(
    Guid Id, string Number, Guid SupplierId, string SupplierName, Guid StoreId, PurchaseOrderStatus Status, PurchaseOrderSource Source,
    DateTime OrderDate, DateTime? ExpectedDate, string? Notes, decimal Subtotal, decimal TaxTotal, decimal Total, string CreatedByName,
    DateTime? ApprovedAt, DateTime? SentAt, string? RejectReason, IReadOnlyList<PoLineDto> Lines);

public sealed record PurchaseOrderListItemDto(Guid Id, string Number, string SupplierName, Guid StoreId, PurchaseOrderStatus Status,
    PurchaseOrderSource Source, DateTime OrderDate, DateTime? ExpectedDate, decimal Total, int LineCount);

public sealed record GrnLineInput(
    Guid? PurchaseOrderLineId,
    [Required] Guid VariantId,
    [Range(0.001, double.MaxValue)] decimal Quantity,
    [Range(0, double.MaxValue)] decimal UnitCost,
    [StringLength(50)] string? BatchNo,
    DateOnly? ExpiryDate);

public sealed record CreateGoodsReceiptRequest(
    [Required] Guid SupplierId,
    [Required] Guid StoreId,
    Guid? PurchaseOrderId,
    [StringLength(50)] string? SupplierInvoiceNo,
    [StringLength(500)] string? Notes,
    [Required, MinLength(1)] List<GrnLineInput> Lines);

public sealed record GrnLineDto(Guid Id, Guid VariantId, string Sku, string Name, decimal Quantity, decimal UnitCost, decimal? OrderedUnitCost,
    decimal TaxRate, decimal LineTotal, string? BatchNo, DateOnly? ExpiryDate, decimal ReturnedQuantity);

public sealed record GoodsReceiptDto(
    Guid Id, string Number, Guid SupplierId, string SupplierName, Guid StoreId, Guid? PurchaseOrderId, string? PurchaseOrderNumber,
    string? SupplierInvoiceNo, DateTime ReceivedAt, string ReceivedByName, decimal Subtotal, decimal TaxTotal, decimal Total,
    DateTime? DueDate, string? Notes, IReadOnlyList<string> Warnings, IReadOnlyList<GrnLineDto> Lines);

public sealed record PurchaseReturnLineInput(Guid? GoodsReceiptLineId, [Required] Guid VariantId, [Range(0.001, double.MaxValue)] decimal Quantity,
    [Range(0, double.MaxValue)] decimal? UnitCost, [StringLength(50)] string? BatchNo);

public sealed record CreatePurchaseReturnRequest(
    [Required] Guid SupplierId,
    [Required] Guid StoreId,
    Guid? GoodsReceiptId,
    [Required, StringLength(300)] string Reason,
    [Required, MinLength(1)] List<PurchaseReturnLineInput> Lines);

public sealed record PurchaseReturnDto(Guid Id, string Number, Guid SupplierId, Guid StoreId, Guid? GoodsReceiptId, string Reason,
    decimal Total, DateTime Date, string CreatedByName, IReadOnlyList<GrnLineDto> Lines);

// ============================================================ workflows
public sealed record WorkflowDto(
    Guid Id, string Name, string? Description, string Entity, WorkflowTrigger Trigger, bool IsActive, int? PublishedVersion,
    string? ScheduleTime, WorkflowDefinitionModel Draft, bool HasUnpublishedChanges, DateTime CreatedAt);

public sealed record SaveWorkflowRequest(
    [Required, StringLength(150)] string Name,
    [StringLength(500)] string? Description,
    [Required] string Entity,
    WorkflowTrigger Trigger,
    bool IsActive,
    [RegularExpression(@"^([01]\d|2[0-3]):[0-5]\d$")] string? ScheduleTime,
    [Required] WorkflowDefinitionModel Definition);

public sealed record WorkflowVersionDto(Guid Id, int Version, DateTime PublishedAt, string PublishedByName, WorkflowDefinitionModel Definition);

public sealed record WorkflowTestRequest(Dictionary<string, JsonElement> Context);

public sealed record WorkflowTestResultDto(bool WouldRun, IReadOnlyList<string> ConditionTrace, IReadOnlyList<string> StepTrace, IReadOnlyList<string> Errors);

public sealed record WorkflowRunRequest(Guid? RecordId, string? RecordNumber, Dictionary<string, JsonElement>? Context);

public sealed record WorkflowInstanceDto(
    Guid Id, Guid DefinitionId, string WorkflowName, string Entity, Guid? RecordId, string? RecordNumber, WorkflowInstanceStatus Status,
    int StepIndex, DateTime StartedAt, DateTime? CompletedAt, DateTime? NextRunAt, int Attempts, string? Error,
    IReadOnlyList<WorkflowStepLogDto> Log);

public sealed record WorkflowStepLogDto(int StepIndex, string StepType, string Status, string? Message, int DurationMs, DateTime At);

public sealed record WorkflowTemplateDto(string Key, string Name, string Description, string Entity, WorkflowTrigger Trigger, string? ScheduleTime,
    WorkflowDefinitionModel Definition);

public sealed record ApprovalRequestDto(
    Guid Id, string Title, string? Details, string Entity, Guid? RecordId, string? RecordNumber, string Mode, ApprovalStatus Status,
    DateTime CreatedAt, DateTime? DueAt, bool Escalated, string? DecidedByName, DateTime? DecidedAt, string? Comment, Guid InstanceId);

public sealed record ApprovalDecisionRequest(bool Approve, [StringLength(500)] string? Comment);

public sealed record NotificationDto(Guid Id, string Title, string Body, string? Link, string? Entity, Guid? RecordId,
    NotificationChannel Channel, bool IsRead, DateTime CreatedAt);
