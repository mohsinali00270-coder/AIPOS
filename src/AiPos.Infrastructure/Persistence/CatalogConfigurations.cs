using AiPos.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AiPos.Infrastructure.Persistence;

public sealed class CategoryConfig : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> b)
    {
        b.ToTable("Categories");
        b.HasIndex(x => new { x.TenantId, x.ParentId, x.Name }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.NameUrdu).HasMaxLength(150);
        b.Property(x => x.Code).HasMaxLength(30);
        b.HasOne(x => x.Parent).WithMany(x => x.Children).HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class BrandConfig : IEntityTypeConfiguration<Brand>
{
    public void Configure(EntityTypeBuilder<Brand> b)
    {
        b.ToTable("Brands");
        b.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
    }
}

public sealed class UnitConfig : IEntityTypeConfiguration<Unit>
{
    public void Configure(EntityTypeBuilder<Unit> b)
    {
        b.ToTable("Units");
        b.HasIndex(x => new { x.TenantId, x.Symbol }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Name).HasMaxLength(50).IsRequired();
        b.Property(x => x.Symbol).HasMaxLength(10).IsRequired();
    }
}

public sealed class TaxGroupConfig : IEntityTypeConfiguration<TaxGroup>
{
    public void Configure(EntityTypeBuilder<TaxGroup> b)
    {
        b.ToTable("TaxGroups");
        b.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.RatePercent).HasPrecision(5, 2);
    }
}

public sealed class ProductConfig : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> b)
    {
        b.ToTable("Products");
        b.HasIndex(x => new { x.TenantId, x.Name });
        b.HasIndex(x => new { x.TenantId, x.CategoryId });
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.NameUrdu).HasMaxLength(200);
        b.Property(x => x.Description).HasMaxLength(2000);
        b.Property(x => x.ImageUrl).HasMaxLength(500);
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Brand).WithMany().HasForeignKey(x => x.BrandId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.BaseUnit).WithMany().HasForeignKey(x => x.BaseUnitId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.TaxGroup).WithMany().HasForeignKey(x => x.TaxGroupId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Variants).WithOne(x => x.Product).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.UnitConversions).WithOne().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ProductVariantConfig : IEntityTypeConfiguration<ProductVariant>
{
    public void Configure(EntityTypeBuilder<ProductVariant> b)
    {
        b.ToTable("ProductVariants");
        b.HasIndex(x => new { x.TenantId, x.Sku }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Sku).HasMaxLength(50).IsRequired();
        b.Property(x => x.Name).HasMaxLength(150);
        b.Property(x => x.CostPrice).HasPrecision(18, 2);
        b.Property(x => x.SalePrice).HasPrecision(18, 2);
        b.Property(x => x.Mrp).HasPrecision(18, 2);
        b.HasMany(x => x.Barcodes).WithOne(x => x.Variant).HasForeignKey(x => x.VariantId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ProductBarcodeConfig : IEntityTypeConfiguration<ProductBarcode>
{
    public void Configure(EntityTypeBuilder<ProductBarcode> b)
    {
        b.ToTable("ProductBarcodes");
        b.HasIndex(x => new { x.TenantId, x.Barcode }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Barcode).HasMaxLength(64).IsRequired();
        b.Property(x => x.Quantity).HasPrecision(18, 3);
    }
}

public sealed class ProductUnitConversionConfig : IEntityTypeConfiguration<ProductUnitConversion>
{
    public void Configure(EntityTypeBuilder<ProductUnitConversion> b)
    {
        b.ToTable("ProductUnitConversions");
        b.HasIndex(x => new { x.ProductId, x.UnitId }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Factor).HasPrecision(18, 6);
        b.HasOne(x => x.Unit).WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PriceListConfig : IEntityTypeConfiguration<PriceList>
{
    public void Configure(EntityTypeBuilder<PriceList> b)
    {
        b.ToTable("PriceLists");
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.CustomerGroup).HasMaxLength(50);
        b.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.PriceListId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Store>().WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PriceListItemConfig : IEntityTypeConfiguration<PriceListItem>
{
    public void Configure(EntityTypeBuilder<PriceListItem> b)
    {
        b.ToTable("PriceListItems");
        b.HasIndex(x => new { x.PriceListId, x.VariantId }).IsUnique().HasFilter(Sql.NotDeleted);
        b.HasIndex(x => new { x.TenantId, x.VariantId });
        b.Property(x => x.Price).HasPrecision(18, 2);
        b.HasOne(x => x.Variant).WithMany().HasForeignKey(x => x.VariantId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class FieldDefinitionConfig : IEntityTypeConfiguration<FieldDefinition>
{
    public void Configure(EntityTypeBuilder<FieldDefinition> b)
    {
        b.ToTable("FieldDefinitions");
        b.HasIndex(x => new { x.TenantId, x.Entity, x.Key }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Entity).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Key).HasMaxLength(40).IsRequired();
        b.Property(x => x.Label).HasMaxLength(100).IsRequired();
        b.Property(x => x.LabelUrdu).HasMaxLength(100);
        b.Property(x => x.DefaultValue).HasMaxLength(500);
        b.Property(x => x.MinValue).HasMaxLength(50);
        b.Property(x => x.MaxValue).HasMaxLength(50);
        b.Property(x => x.RegexPattern).HasMaxLength(300);
        b.Property(x => x.RegexMessage).HasMaxLength(200);
        b.Property(x => x.LookupEntity).HasMaxLength(50);
        b.Property(x => x.Formula).HasMaxLength(500);
        b.Property(x => x.AllowedFileTypes).HasMaxLength(200);
        b.Property(x => x.HelpText).HasMaxLength(300);
        b.Property(x => x.GroupName).HasMaxLength(100);
        b.Property(x => x.VisibilityRuleJson).HasMaxLength(1000);
        b.HasMany(x => x.Permissions).WithOne(x => x.FieldDefinition).HasForeignKey(x => x.FieldDefinitionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FieldPermissionConfig : IEntityTypeConfiguration<FieldPermission>
{
    public void Configure(EntityTypeBuilder<FieldPermission> b)
    {
        b.ToTable("FieldPermissions");
        b.HasKey(x => new { x.FieldDefinitionId, x.RoleId });
        b.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class GridViewConfig : IEntityTypeConfiguration<GridView>
{
    public void Configure(EntityTypeBuilder<GridView> b)
    {
        b.ToTable("GridViews");
        b.HasIndex(x => new { x.TenantId, x.Entity, x.OwnerUserId });
        b.Property(x => x.Entity).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
    }
}
