using AiPos.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AiPos.Infrastructure.Persistence;

public sealed class StockLevelReorderConfig : IEntityTypeConfiguration<StockLevel>
{
    // Defaults let the raw MERGE in PosAtomic insert rows without these columns.
    public void Configure(EntityTypeBuilder<StockLevel> b)
    {
        b.Property(x => x.ReorderLevel).HasPrecision(18, 3).HasDefaultValue(0m);
        b.Property(x => x.ReorderQuantity).HasPrecision(18, 3).HasDefaultValue(0m);
    }
}

public sealed class StockBatchConfig : IEntityTypeConfiguration<StockBatch>
{
    public void Configure(EntityTypeBuilder<StockBatch> b)
    {
        b.ToTable("StockBatches");
        b.HasIndex(x => new { x.StoreId, x.VariantId, x.BatchNo }).IsUnique().HasFilter(Sql.NotDeleted);
        b.HasIndex(x => new { x.TenantId, x.ExpiryDate });
        b.Property(x => x.BatchNo).HasMaxLength(50).IsRequired();
        b.Property(x => x.Quantity).HasPrecision(18, 3);
        b.Property(x => x.UnitCost).HasPrecision(18, 2);
        b.Property(x => x.SourceType).HasMaxLength(30);
    }
}

public sealed class StockAdjustmentConfig : IEntityTypeConfiguration<StockAdjustment>
{
    public void Configure(EntityTypeBuilder<StockAdjustment> b)
    {
        b.ToTable("StockAdjustments");
        b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasMaxLength(50).IsRequired();
        b.Property(x => x.Notes).HasMaxLength(500);
        b.Property(x => x.RequestedByName).HasMaxLength(50);
        b.Property(x => x.ValueChange).HasPrecision(18, 2);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.AdjustmentId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StockAdjustmentLineConfig : IEntityTypeConfiguration<StockAdjustmentLine>
{
    public void Configure(EntityTypeBuilder<StockAdjustmentLine> b)
    {
        b.ToTable("StockAdjustmentLines");
        b.Property(x => x.Sku).HasMaxLength(50);
        b.Property(x => x.Name).HasMaxLength(250);
        b.Property(x => x.Quantity).HasPrecision(18, 3);
        b.Property(x => x.UnitCost).HasPrecision(18, 2);
        b.Property(x => x.BatchNo).HasMaxLength(50);
    }
}

public sealed class StockTransferConfig : IEntityTypeConfiguration<StockTransfer>
{
    public void Configure(EntityTypeBuilder<StockTransfer> b)
    {
        b.ToTable("StockTransfers");
        b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.Property(x => x.RequestedByName).HasMaxLength(50);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.TransferId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StockTransferLineConfig : IEntityTypeConfiguration<StockTransferLine>
{
    public void Configure(EntityTypeBuilder<StockTransferLine> b)
    {
        b.ToTable("StockTransferLines");
        b.Property(x => x.Sku).HasMaxLength(50);
        b.Property(x => x.Name).HasMaxLength(250);
        b.Property(x => x.QuantityRequested).HasPrecision(18, 3);
        b.Property(x => x.QuantityDispatched).HasPrecision(18, 3);
        b.Property(x => x.QuantityReceived).HasPrecision(18, 3);
        b.Property(x => x.UnitCost).HasPrecision(18, 2);
    }
}

public sealed class StockCountConfig : IEntityTypeConfiguration<StockCount>
{
    public void Configure(EntityTypeBuilder<StockCount> b)
    {
        b.ToTable("StockCounts");
        b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.Property(x => x.StartedByName).HasMaxLength(50);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.CountId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StockCountLineConfig : IEntityTypeConfiguration<StockCountLine>
{
    public void Configure(EntityTypeBuilder<StockCountLine> b)
    {
        b.ToTable("StockCountLines");
        b.HasIndex(x => new { x.CountId, x.VariantId }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Sku).HasMaxLength(50);
        b.Property(x => x.Name).HasMaxLength(250);
        b.Property(x => x.SystemQuantity).HasPrecision(18, 3);
        b.Property(x => x.CountedQuantity).HasPrecision(18, 3);
        b.Property(x => x.UnitCost).HasPrecision(18, 2);
    }
}

public sealed class SupplierConfig : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> b)
    {
        b.ToTable("Suppliers");
        b.HasIndex(x => new { x.TenantId, x.Name });
        b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique().HasFilter("[IsDeleted] = 0 AND [Code] IS NOT NULL");
        b.Property(x => x.Code).HasMaxLength(30);
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.ContactPerson).HasMaxLength(100);
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.Email).HasMaxLength(150);
        b.Property(x => x.Address).HasMaxLength(300);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.TaxNumber).HasMaxLength(50);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.Balance).HasPrecision(18, 2);
    }
}

public sealed class SupplierLedgerConfig : IEntityTypeConfiguration<SupplierLedgerEntry>
{
    public void Configure(EntityTypeBuilder<SupplierLedgerEntry> b)
    {
        b.ToTable("SupplierLedger");
        b.HasIndex(x => new { x.TenantId, x.SupplierId, x.Date });
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.PaymentMethod).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Debit).HasPrecision(18, 2);
        b.Property(x => x.Credit).HasPrecision(18, 2);
        b.Property(x => x.BalanceAfter).HasPrecision(18, 2);
        b.Property(x => x.ReferenceType).HasMaxLength(30);
        b.Property(x => x.ReferenceNumber).HasMaxLength(50);
        b.Property(x => x.Notes).HasMaxLength(300);
        b.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PurchaseOrderConfig : IEntityTypeConfiguration<PurchaseOrder>
{
    public void Configure(EntityTypeBuilder<PurchaseOrder> b)
    {
        b.ToTable("PurchaseOrders");
        b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.SupplierId, x.Status });
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.Property(x => x.RejectReason).HasMaxLength(500);
        b.Property(x => x.CreatedByName).HasMaxLength(50);
        b.Property(x => x.Subtotal).HasPrecision(18, 2);
        b.Property(x => x.TaxTotal).HasPrecision(18, 2);
        b.Property(x => x.Total).HasPrecision(18, 2);
        b.HasOne(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PurchaseOrderLineConfig : IEntityTypeConfiguration<PurchaseOrderLine>
{
    public void Configure(EntityTypeBuilder<PurchaseOrderLine> b)
    {
        b.ToTable("PurchaseOrderLines");
        b.Property(x => x.Sku).HasMaxLength(50);
        b.Property(x => x.Name).HasMaxLength(250);
        b.Property(x => x.Quantity).HasPrecision(18, 3);
        b.Property(x => x.ReceivedQuantity).HasPrecision(18, 3);
        b.Property(x => x.UnitCost).HasPrecision(18, 2);
        b.Property(x => x.TaxRate).HasPrecision(5, 2);
        b.Property(x => x.LineTotal).HasPrecision(18, 2);
    }
}

public sealed class GoodsReceiptConfig : IEntityTypeConfiguration<GoodsReceipt>
{
    public void Configure(EntityTypeBuilder<GoodsReceipt> b)
    {
        b.ToTable("GoodsReceipts");
        b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.SupplierId });
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.SupplierInvoiceNo).HasMaxLength(50);
        b.Property(x => x.ReceivedByName).HasMaxLength(50);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.Property(x => x.Subtotal).HasPrecision(18, 2);
        b.Property(x => x.TaxTotal).HasPrecision(18, 2);
        b.Property(x => x.Total).HasPrecision(18, 2);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class GoodsReceiptLineConfig : IEntityTypeConfiguration<GoodsReceiptLine>
{
    public void Configure(EntityTypeBuilder<GoodsReceiptLine> b)
    {
        b.ToTable("GoodsReceiptLines");
        b.HasIndex(x => new { x.TenantId, x.VariantId });
        b.Property(x => x.Sku).HasMaxLength(50);
        b.Property(x => x.Name).HasMaxLength(250);
        b.Property(x => x.Quantity).HasPrecision(18, 3);
        b.Property(x => x.ReturnedQuantity).HasPrecision(18, 3);
        b.Property(x => x.UnitCost).HasPrecision(18, 2);
        b.Property(x => x.OrderedUnitCost).HasPrecision(18, 2);
        b.Property(x => x.TaxRate).HasPrecision(5, 2);
        b.Property(x => x.LineTotal).HasPrecision(18, 2);
        b.Property(x => x.BatchNo).HasMaxLength(50);
    }
}

public sealed class PurchaseReturnConfig : IEntityTypeConfiguration<PurchaseReturn>
{
    public void Configure(EntityTypeBuilder<PurchaseReturn> b)
    {
        b.ToTable("PurchaseReturns");
        b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(300).IsRequired();
        b.Property(x => x.CreatedByName).HasMaxLength(50);
        b.Property(x => x.Total).HasPrecision(18, 2);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.ReturnId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PurchaseReturnLineConfig : IEntityTypeConfiguration<PurchaseReturnLine>
{
    public void Configure(EntityTypeBuilder<PurchaseReturnLine> b)
    {
        b.ToTable("PurchaseReturnLines");
        b.Property(x => x.Sku).HasMaxLength(50);
        b.Property(x => x.Name).HasMaxLength(250);
        b.Property(x => x.Quantity).HasPrecision(18, 3);
        b.Property(x => x.UnitCost).HasPrecision(18, 2);
        b.Property(x => x.LineTotal).HasPrecision(18, 2);
        b.Property(x => x.BatchNo).HasMaxLength(50);
    }
}

public sealed class WorkflowDefinitionConfig : IEntityTypeConfiguration<WorkflowDefinition>
{
    public void Configure(EntityTypeBuilder<WorkflowDefinition> b)
    {
        b.ToTable("WorkflowDefinitions");
        b.HasIndex(x => new { x.TenantId, x.Entity, x.Trigger, x.IsActive });
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.Entity).HasMaxLength(50).IsRequired();
        b.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ScheduleTime).HasMaxLength(5);
    }
}

public sealed class WorkflowVersionConfig : IEntityTypeConfiguration<WorkflowVersion>
{
    public void Configure(EntityTypeBuilder<WorkflowVersion> b)
    {
        b.ToTable("WorkflowVersions");
        b.HasIndex(x => new { x.DefinitionId, x.Version }).IsUnique();
        b.Property(x => x.PublishedByName).HasMaxLength(50);
    }
}

public sealed class WorkflowInstanceConfig : IEntityTypeConfiguration<WorkflowInstance>
{
    public void Configure(EntityTypeBuilder<WorkflowInstance> b)
    {
        b.ToTable("WorkflowInstances");
        b.HasIndex(x => new { x.TenantId, x.Entity, x.RecordId });
        b.HasIndex(x => new { x.Status, x.NextRunAt });
        b.Property(x => x.WorkflowName).HasMaxLength(150);
        b.Property(x => x.Entity).HasMaxLength(50);
        b.Property(x => x.RecordNumber).HasMaxLength(50);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.StartedByName).HasMaxLength(50);
        b.Property(x => x.Error).HasMaxLength(1000);
    }
}

public sealed class WorkflowStepLogConfig : IEntityTypeConfiguration<WorkflowStepLog>
{
    public void Configure(EntityTypeBuilder<WorkflowStepLog> b)
    {
        b.ToTable("WorkflowStepLogs");
        b.HasIndex(x => x.InstanceId);
        b.Property(x => x.StepType).HasMaxLength(30);
        b.Property(x => x.Status).HasMaxLength(20);
        b.Property(x => x.Message).HasMaxLength(1000);
    }
}

public sealed class ApprovalRequestConfig : IEntityTypeConfiguration<ApprovalRequest>
{
    public void Configure(EntityTypeBuilder<ApprovalRequest> b)
    {
        b.ToTable("ApprovalRequests");
        b.HasIndex(x => new { x.TenantId, x.Status });
        b.HasIndex(x => new { x.Status, x.DueAt });
        b.Property(x => x.Title).HasMaxLength(300).IsRequired();
        b.Property(x => x.Details).HasMaxLength(2000);
        b.Property(x => x.Entity).HasMaxLength(50);
        b.Property(x => x.RecordNumber).HasMaxLength(50);
        b.Property(x => x.Mode).HasMaxLength(10);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.OnTimeout).HasMaxLength(20);
        b.Property(x => x.DecidedByName).HasMaxLength(50);
        b.Property(x => x.Comment).HasMaxLength(500);
    }
}

public sealed class NotificationConfig : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.ToTable("Notifications");
        b.HasIndex(x => new { x.TenantId, x.UserId, x.IsRead });
        b.HasIndex(x => new { x.Channel, x.DeliveryStatus });
        b.Property(x => x.Channel).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.DeliveryStatus).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Recipient).HasMaxLength(150);
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Body).HasMaxLength(2000).IsRequired();
        b.Property(x => x.Link).HasMaxLength(300);
        b.Property(x => x.DeliveryError).HasMaxLength(500);
        b.Property(x => x.TemplateName).HasMaxLength(100);
        b.Property(x => x.TemplateParamsJson).HasMaxLength(2000);
        b.Property(x => x.Entity).HasMaxLength(50);
    }
}
