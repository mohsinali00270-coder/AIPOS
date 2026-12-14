using AiPos.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AiPos.Infrastructure.Persistence;

internal static class DecimalDefaults
{
    /// <summary>Quantities and rates with 3 decimals unless set otherwise.</summary>
    public static void Decimals<T>(this EntityTypeBuilder<T> b, int scale = 3) where T : class
    {
        foreach (var p in typeof(T).GetProperties().Where(p => p.PropertyType == typeof(decimal) || p.PropertyType == typeof(decimal?)))
            b.Property(p.Name).HasPrecision(18, scale);
    }
}

public sealed class ForecastSettingsConfig : IEntityTypeConfiguration<ForecastSettings>
{
    public void Configure(EntityTypeBuilder<ForecastSettings> b)
    {
        b.ToTable("ForecastSettings");
        b.HasIndex(x => x.TenantId).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.RunTime).HasMaxLength(5);
        b.Decimals(2);
    }
}

public sealed class ForecastEventConfig : IEntityTypeConfiguration<ForecastEvent>
{
    public void Configure(EntityTypeBuilder<ForecastEvent> b)
    {
        b.ToTable("ForecastEvents");
        b.HasIndex(x => new { x.TenantId, x.StartDate });
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Decimals(2);
    }
}

public sealed class ProductSupplierConfig : IEntityTypeConfiguration<ProductSupplier>
{
    public void Configure(EntityTypeBuilder<ProductSupplier> b)
    {
        b.ToTable("ProductSuppliers");
        b.HasIndex(x => new { x.TenantId, x.VariantId, x.SupplierId }).IsUnique().HasFilter(Sql.NotDeleted);
        b.HasOne(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ProductVariant>().WithMany().HasForeignKey(x => x.VariantId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.SupplierSku).HasMaxLength(50);
        b.Decimals();
    }
}

public sealed class ItemForecastConfig : IEntityTypeConfiguration<ItemForecast>
{
    public void Configure(EntityTypeBuilder<ItemForecast> b)
    {
        b.ToTable("ItemForecasts");
        b.HasIndex(x => new { x.TenantId, x.StoreId, x.VariantId }).IsUnique().HasFilter(Sql.NotDeleted);
        b.HasIndex(x => new { x.TenantId, x.StockoutDate });
        b.Property(x => x.Method).HasMaxLength(20).IsRequired();
        b.Property(x => x.AbcClass).HasMaxLength(1).IsRequired();
        b.Property(x => x.DailyJson).IsRequired();
        b.Property(x => x.LowJson).IsRequired();
        b.Property(x => x.HighJson).IsRequired();
        b.Decimals();
    }
}

public sealed class ReorderSuggestionConfig : IEntityTypeConfiguration<ReorderSuggestion>
{
    public void Configure(EntityTypeBuilder<ReorderSuggestion> b)
    {
        b.ToTable("ReorderSuggestions");
        b.HasIndex(x => new { x.TenantId, x.Status, x.StoreId });
        b.HasIndex(x => new { x.TenantId, x.VariantId, x.StoreId });
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.LeadTimeSource).HasMaxLength(20);
        b.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
        b.Property(x => x.DismissReason).HasMaxLength(300);
        b.Property(x => x.DecidedByName).HasMaxLength(50);
        b.Decimals();
        b.Property(x => x.UnitCost).HasPrecision(18, 2);
    }
}

public sealed class ForecastRunConfig : IEntityTypeConfiguration<ForecastRun>
{
    public void Configure(EntityTypeBuilder<ForecastRun> b)
    {
        b.ToTable("ForecastRuns");
        b.HasIndex(x => new { x.TenantId, x.CreatedAt });
        b.HasIndex(x => x.Status);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.TriggeredBy).HasMaxLength(50).IsRequired();
        b.Property(x => x.Error).HasMaxLength(2000);
        b.Decimals(2);
    }
}
