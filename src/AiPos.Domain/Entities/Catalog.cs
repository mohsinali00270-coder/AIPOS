using AiPos.Domain.Common;
using AiPos.Domain.Enums;

namespace AiPos.Domain.Entities;

public class Category : TenantEntity
{
    public Guid? ParentId { get; set; }
    public Category? Parent { get; set; }
    public string Name { get; set; } = default!;
    public string? NameUrdu { get; set; }
    public string? Code { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<Category> Children { get; set; } = new List<Category>();
}

public class Brand : TenantEntity
{
    public string Name { get; set; } = default!;
    public bool IsActive { get; set; } = true;
}

/// <summary>Unit of measure: pcs, kg, ltr, ctn...</summary>
public class Unit : TenantEntity
{
    public string Name { get; set; } = default!;
    public string Symbol { get; set; } = default!;
    public bool AllowsDecimal { get; set; }
    public bool IsActive { get; set; } = true;
}

public class TaxGroup : TenantEntity
{
    public string Name { get; set; } = default!;
    public decimal RatePercent { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Product : TenantEntity
{
    public string Name { get; set; } = default!;
    public string? NameUrdu { get; set; }
    public string? Description { get; set; }
    public Guid? CategoryId { get; set; }
    public Category? Category { get; set; }
    public Guid? BrandId { get; set; }
    public Brand? Brand { get; set; }
    public Guid BaseUnitId { get; set; }
    public Unit BaseUnit { get; set; } = default!;
    public Guid? TaxGroupId { get; set; }
    public TaxGroup? TaxGroup { get; set; }
    public ProductType Type { get; set; } = ProductType.Standard;
    public bool TrackStock { get; set; } = true;
    public bool TrackBatches { get; set; }
    public bool TrackSerials { get; set; }
    public string? ImageUrl { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<ProductVariant> Variants { get; set; } = new List<ProductVariant>();
    public ICollection<ProductUnitConversion> UnitConversions { get; set; } = new List<ProductUnitConversion>();
}

/// <summary>A sellable SKU. Products without variants have one default variant.</summary>
public class ProductVariant : TenantEntity
{
    public Guid ProductId { get; set; }
    public Product Product { get; set; } = default!;
    public string Sku { get; set; } = default!;
    public string? Name { get; set; }

    /// <summary>JSON object of variant attributes, e.g. {"Size":"L","Color":"Red"}.</summary>
    public string? Attributes { get; set; }

    public decimal CostPrice { get; set; }
    public decimal SalePrice { get; set; }
    public decimal? Mrp { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<ProductBarcode> Barcodes { get; set; } = new List<ProductBarcode>();
}

public class ProductBarcode : TenantEntity
{
    public Guid VariantId { get; set; }
    public ProductVariant Variant { get; set; } = default!;
    public string Barcode { get; set; } = default!;

    /// <summary>Units of base quantity this barcode represents (e.g. carton barcode = 24).</summary>
    public decimal Quantity { get; set; } = 1;
}

/// <summary>Buy in one unit, sell in another: 1 ctn = 24 pcs.</summary>
public class ProductUnitConversion : TenantEntity
{
    public Guid ProductId { get; set; }
    public Guid UnitId { get; set; }
    public Unit Unit { get; set; } = default!;
    public decimal Factor { get; set; }
    public bool IsPurchaseUnit { get; set; }
    public bool IsSaleUnit { get; set; }
}

/// <summary>Special prices per store, customer group or time window. Highest priority wins.</summary>
public class PriceList : TenantEntity
{
    public string Name { get; set; } = default!;
    public Guid? StoreId { get; set; }
    public string? CustomerGroup { get; set; }
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public int Priority { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<PriceListItem> Items { get; set; } = new List<PriceListItem>();
}

public class PriceListItem : TenantEntity
{
    public Guid PriceListId { get; set; }
    public Guid VariantId { get; set; }
    public ProductVariant Variant { get; set; } = default!;
    public decimal Price { get; set; }
}
