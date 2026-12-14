using AiPos.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AiPos.Infrastructure.Persistence;

internal static class Money
{
    public static PropertyBuilder<decimal> M(this PropertyBuilder<decimal> p) => p.HasPrecision(18, 2);
    public static PropertyBuilder<decimal?> M(this PropertyBuilder<decimal?> p) => p.HasPrecision(18, 2);
    public static PropertyBuilder<decimal> Q(this PropertyBuilder<decimal> p) => p.HasPrecision(18, 3);
}

public sealed class CustomerConfig : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> b)
    {
        b.ToTable("Customers");
        b.HasIndex(x => new { x.TenantId, x.Phone }).IsUnique().HasFilter("[IsDeleted] = 0 AND [Phone] IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique().HasFilter("[IsDeleted] = 0 AND [Code] IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.Name });
        b.Property(x => x.Code).HasMaxLength(30);
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.Email).HasMaxLength(150);
        b.Property(x => x.Address).HasMaxLength(300);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.Tags).HasMaxLength(200);
        b.Property(x => x.CustomerGroup).HasMaxLength(50);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.CreditLimit).M();
        b.Property(x => x.Balance).M();
        b.Property(x => x.StoreCredit).M();
        b.Property(x => x.LoyaltyPoints).HasPrecision(18, 2);
    }
}

public sealed class CustomerLedgerConfig : IEntityTypeConfiguration<CustomerLedgerEntry>
{
    public void Configure(EntityTypeBuilder<CustomerLedgerEntry> b)
    {
        b.ToTable("CustomerLedger");
        b.HasIndex(x => new { x.TenantId, x.CustomerId, x.Date });
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.PaymentMethod).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Debit).M();
        b.Property(x => x.Credit).M();
        b.Property(x => x.BalanceAfter).M();
        b.Property(x => x.ReferenceType).HasMaxLength(30);
        b.Property(x => x.ReferenceNumber).HasMaxLength(50);
        b.Property(x => x.Notes).HasMaxLength(300);
        b.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class LoyaltyProgramConfig : IEntityTypeConfiguration<LoyaltyProgram>
{
    public void Configure(EntityTypeBuilder<LoyaltyProgram> b)
    {
        b.ToTable("LoyaltyPrograms");
        b.HasIndex(x => x.TenantId).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.SpendPerPoint).M();
        b.Property(x => x.PointValue).HasPrecision(18, 4);
        b.Property(x => x.MinRedeemPoints).M();
        b.Property(x => x.MaxRedeemPercent).HasPrecision(5, 2);
    }
}

public sealed class LoyaltyTransactionConfig : IEntityTypeConfiguration<LoyaltyTransaction>
{
    public void Configure(EntityTypeBuilder<LoyaltyTransaction> b)
    {
        b.ToTable("LoyaltyTransactions");
        b.HasIndex(x => new { x.TenantId, x.CustomerId });
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Points).M();
        b.Property(x => x.Notes).HasMaxLength(300);
        b.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ShiftConfig : IEntityTypeConfiguration<Shift>
{
    public void Configure(EntityTypeBuilder<Shift> b)
    {
        b.ToTable("Shifts");
        b.HasIndex(x => new { x.TenantId, x.RegisterId, x.Status });
        b.HasIndex(x => new { x.TenantId, x.StoreId, x.OpenedAt });
        // Only one open shift per register.
        b.HasIndex(x => x.RegisterId).IsUnique().HasFilter("[Status] = 'Open' AND [IsDeleted] = 0");
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.UserName).HasMaxLength(50).IsRequired();
        b.Property(x => x.OpeningFloat).M();
        b.Property(x => x.CountedCash).M();
        b.Property(x => x.ExpectedCash).M();
        b.Property(x => x.OverShort).M();
        b.Property(x => x.Notes).HasMaxLength(500);
        b.HasOne(x => x.Register).WithMany().HasForeignKey(x => x.RegisterId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.CashMovements).WithOne().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class CashMovementConfig : IEntityTypeConfiguration<CashMovement>
{
    public void Configure(EntityTypeBuilder<CashMovement> b)
    {
        b.ToTable("CashMovements");
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Amount).M();
        b.Property(x => x.Reason).HasMaxLength(200).IsRequired();
    }
}

public sealed class SaleConfig : IEntityTypeConfiguration<Sale>
{
    public void Configure(EntityTypeBuilder<Sale> b)
    {
        b.ToTable("Sales");
        b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique().HasFilter("[Number] IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.StoreId, x.CompletedAt });
        b.HasIndex(x => new { x.TenantId, x.ShiftId });
        b.HasIndex(x => new { x.TenantId, x.CustomerId });
        b.HasIndex(x => new { x.TenantId, x.RegisterId, x.Status });
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.ClientNumber).HasMaxLength(50);
        b.Property(x => x.CashierName).HasMaxLength(50).IsRequired();
        b.Property(x => x.CouponCode).HasMaxLength(50);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.Property(x => x.VoidReason).HasMaxLength(300);
        foreach (var p in new[] { nameof(Sale.Subtotal), nameof(Sale.LineDiscountTotal), nameof(Sale.BillDiscount), nameof(Sale.TaxTotal),
                     nameof(Sale.Rounding), nameof(Sale.Total), nameof(Sale.PaidTotal), nameof(Sale.ChangeDue), nameof(Sale.CostTotal),
                     nameof(Sale.LoyaltyEarned), nameof(Sale.LoyaltyRedeemed), nameof(Sale.ReturnedTotal) })
            b.Property(p).HasPrecision(18, 2);
        b.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Store>().WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Register>().WithMany().HasForeignKey(x => x.RegisterId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Payments).WithOne().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class SaleLineConfig : IEntityTypeConfiguration<SaleLine>
{
    public void Configure(EntityTypeBuilder<SaleLine> b)
    {
        b.ToTable("SaleLines");
        b.HasIndex(x => new { x.TenantId, x.VariantId });
        b.Property(x => x.Sku).HasMaxLength(50).IsRequired();
        b.Property(x => x.Name).HasMaxLength(250).IsRequired();
        b.Property(x => x.OverrideReason).HasMaxLength(200);
        b.Property(x => x.Note).HasMaxLength(300);
        b.Property(x => x.Quantity).Q();
        b.Property(x => x.ReturnedQuantity).Q();
        b.Property(x => x.DiscountPercent).HasPrecision(5, 2);
        b.Property(x => x.TaxRate).HasPrecision(5, 2);
        foreach (var p in new[] { nameof(SaleLine.BasePrice), nameof(SaleLine.UnitPrice), nameof(SaleLine.DiscountAmount),
                     nameof(SaleLine.PromotionDiscount), nameof(SaleLine.BillDiscountShare), nameof(SaleLine.TaxAmount),
                     nameof(SaleLine.NetTotal), nameof(SaleLine.UnitCost) })
            b.Property(p).HasPrecision(18, 2);
    }
}

public sealed class SalePaymentConfig : IEntityTypeConfiguration<SalePayment>
{
    public void Configure(EntityTypeBuilder<SalePayment> b)
    {
        b.ToTable("SalePayments");
        b.HasIndex(x => new { x.TenantId, x.Method, x.Date });
        b.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Amount).M();
        b.Property(x => x.Tendered).M();
        b.Property(x => x.Change).M();
        b.Property(x => x.LoyaltyPoints).M();
        b.Property(x => x.Reference).HasMaxLength(100);
    }
}

public sealed class SaleReturnConfig : IEntityTypeConfiguration<SaleReturn>
{
    public void Configure(EntityTypeBuilder<SaleReturn> b)
    {
        b.ToTable("SaleReturns");
        b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique().HasFilter("[Number] IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.OriginalSaleId });
        b.HasIndex(x => new { x.TenantId, x.ShiftId });
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.ClientNumber).HasMaxLength(50);
        b.Property(x => x.ProcessedByName).HasMaxLength(50).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(300).IsRequired();
        b.Property(x => x.RefundReference).HasMaxLength(100);
        b.Property(x => x.RefundMethod).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RefundPaymentMethod).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.TaxTotal).M();
        b.Property(x => x.RefundTotal).M();
        b.Property(x => x.LoyaltyReversed).M();
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.ReturnId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Sale>().WithMany().HasForeignKey(x => x.OriginalSaleId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SaleReturnLineConfig : IEntityTypeConfiguration<SaleReturnLine>
{
    public void Configure(EntityTypeBuilder<SaleReturnLine> b)
    {
        b.ToTable("SaleReturnLines");
        b.Property(x => x.Sku).HasMaxLength(50).IsRequired();
        b.Property(x => x.Name).HasMaxLength(250).IsRequired();
        b.Property(x => x.Disposition).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Quantity).Q();
        b.Property(x => x.UnitRefund).M();
        b.Property(x => x.TaxAmount).M();
        b.Property(x => x.LineTotal).M();
        b.Property(x => x.UnitCost).M();
    }
}

public sealed class PromotionConfig : IEntityTypeConfiguration<Promotion>
{
    public void Configure(EntityTypeBuilder<Promotion> b)
    {
        b.ToTable("Promotions");
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Value).M();
        b.Property(x => x.BuyQuantity).Q();
        b.Property(x => x.GetQuantity).Q();
        b.Property(x => x.MinSubtotal).M();
        b.Property(x => x.DaysOfWeek).HasMaxLength(50);
    }
}

public sealed class CouponConfig : IEntityTypeConfiguration<Coupon>
{
    public void Configure(EntityTypeBuilder<Coupon> b)
    {
        b.ToTable("Coupons");
        b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Code).HasMaxLength(50).IsRequired();
        b.Property(x => x.Description).HasMaxLength(200);
        b.Property(x => x.DiscountType).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Value).M();
        b.Property(x => x.MinSubtotal).M();
        b.Property(x => x.MaxDiscount).M();
    }
}

public sealed class StockLevelConfig : IEntityTypeConfiguration<StockLevel>
{
    public void Configure(EntityTypeBuilder<StockLevel> b)
    {
        b.ToTable("StockLevels");
        b.HasIndex(x => new { x.StoreId, x.VariantId }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Quantity).Q();
    }
}

public sealed class StockMovementConfig : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> b)
    {
        b.ToTable("StockMovements");
        b.HasIndex(x => new { x.TenantId, x.StoreId, x.VariantId, x.Date });
        b.HasIndex(x => new { x.TenantId, x.ReferenceType, x.ReferenceId });
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Quantity).Q();
        b.Property(x => x.BalanceAfter).Q();
        b.Property(x => x.UnitCost).M();
        b.Property(x => x.ReferenceType).HasMaxLength(30);
        b.Property(x => x.ReferenceNumber).HasMaxLength(50);
        b.Property(x => x.Notes).HasMaxLength(300);
    }
}

public sealed class DocumentSequenceConfig : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> b)
    {
        b.ToTable("DocumentSequences");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.StoreId, x.DocumentType }).IsUnique();
        b.Property(x => x.DocumentType).HasConversion<string>().HasMaxLength(20);
    }
}

public sealed class TenantPosSettingsConfig : IEntityTypeConfiguration<Tenant>
{
    // Partial configuration merged with TenantConfig by EF.
    public void Configure(EntityTypeBuilder<Tenant> b)
    {
        b.Property(x => x.CashRoundingStep).HasPrecision(10, 2);
        b.Property(x => x.OverShortAlertAmount).M();
        b.Property(x => x.ReceiptHeader).HasMaxLength(500);
        b.Property(x => x.ReceiptFooter).HasMaxLength(500);
    }
}
