using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using AiPos.Domain.Enums;

namespace AiPos.Application.DTOs;

// ---------------- Categories ----------------
public sealed record CategoryDto(
    Guid Id, Guid? ParentId, string Name, string? NameUrdu, string? Code, int SortOrder, bool IsActive,
    int ProductCount, Dictionary<string, JsonElement> CustomFields);

public sealed record CategoryTreeNodeDto(Guid Id, string Name, string? NameUrdu, bool IsActive, IReadOnlyList<CategoryTreeNodeDto> Children);

public sealed record SaveCategoryRequest(
    Guid? ParentId,
    [Required, StringLength(150)] string Name,
    [StringLength(150)] string? NameUrdu,
    [StringLength(30)] string? Code,
    int SortOrder,
    bool IsActive,
    Dictionary<string, JsonElement>? CustomFields);

// ---------------- Brands / units / tax groups ----------------
public sealed record BrandDto(Guid Id, string Name, bool IsActive, int ProductCount, Dictionary<string, JsonElement> CustomFields);
public sealed record SaveBrandRequest([Required, StringLength(150)] string Name, bool IsActive, Dictionary<string, JsonElement>? CustomFields);

public sealed record UnitDto(Guid Id, string Name, string Symbol, bool AllowsDecimal, bool IsActive);
public sealed record SaveUnitRequest([Required, StringLength(50)] string Name, [Required, StringLength(10)] string Symbol, bool AllowsDecimal, bool IsActive);

public sealed record TaxGroupDto(Guid Id, string Name, decimal RatePercent, bool IsActive);
public sealed record SaveTaxGroupRequest([Required, StringLength(100)] string Name, [Range(0, 100)] decimal RatePercent, bool IsActive);

// ---------------- Products ----------------
public sealed record VariantDto(
    Guid Id, string Sku, string? Name, Dictionary<string, string>? Attributes,
    decimal? CostPrice, decimal SalePrice, decimal? Mrp, decimal? MarginPercent,
    bool IsDefault, bool IsActive, IReadOnlyList<BarcodeDto> Barcodes, Dictionary<string, JsonElement> CustomFields);

public sealed record BarcodeDto(string Barcode, decimal Quantity);

public sealed record UnitConversionDto(Guid UnitId, string UnitName, decimal Factor, bool IsPurchaseUnit, bool IsSaleUnit);

public sealed record ProductDto(
    Guid Id, string Name, string? NameUrdu, string? Description,
    Guid? CategoryId, string? CategoryName, Guid? BrandId, string? BrandName,
    Guid BaseUnitId, string BaseUnitName, Guid? TaxGroupId, string? TaxGroupName, decimal TaxRatePercent,
    ProductType Type, bool TrackStock, bool TrackBatches, bool TrackSerials, string? ImageUrl, bool IsActive,
    IReadOnlyList<VariantDto> Variants, IReadOnlyList<UnitConversionDto> Units,
    Dictionary<string, JsonElement> CustomFields);

public sealed record ProductListItemDto(
    Guid Id, string Name, string? CategoryName, string? BrandName, string DefaultSku, string? DefaultBarcode,
    decimal SalePrice, decimal? CostPrice, int VariantCount, bool IsActive, string? ImageUrl,
    Dictionary<string, JsonElement> CustomFields);

public sealed record SaveVariantRequest(
    Guid? Id,
    [Required, StringLength(50)] string Sku,
    [StringLength(150)] string? Name,
    Dictionary<string, string>? Attributes,
    [Range(0, double.MaxValue)] decimal? CostPrice,
    [Range(0, double.MaxValue)] decimal SalePrice,
    [Range(0, double.MaxValue)] decimal? Mrp,
    bool IsDefault,
    bool IsActive,
    List<BarcodeDto>? Barcodes,
    Dictionary<string, JsonElement>? CustomFields);

public sealed record UnitConversionInput(Guid UnitId, [Range(0.000001, double.MaxValue)] decimal Factor, bool IsPurchaseUnit, bool IsSaleUnit);

public sealed record SaveProductRequest(
    [Required, StringLength(200)] string Name,
    [StringLength(200)] string? NameUrdu,
    [StringLength(2000)] string? Description,
    Guid? CategoryId,
    Guid? BrandId,
    [Required] Guid BaseUnitId,
    Guid? TaxGroupId,
    ProductType Type,
    bool TrackStock,
    bool TrackBatches,
    bool TrackSerials,
    [StringLength(500)] string? ImageUrl,
    bool IsActive,
    [Required, MinLength(1)] List<SaveVariantRequest> Variants,
    List<UnitConversionInput>? Units,
    Dictionary<string, JsonElement>? CustomFields);

public sealed record ProductSearchRequest(
    string? Search,
    Guid? CategoryId,
    bool IncludeSubcategories,
    Guid? BrandId,
    bool? IsActive,
    List<CustomFieldFilter>? CustomFilters,
    string? SortBy,
    bool SortDesc,
    int Page = 1,
    int PageSize = 25);

/// <summary>Result of a barcode / SKU scan at the register.</summary>
public sealed record ScanResultDto(
    Guid ProductId, Guid VariantId, string ProductName, string? VariantName, string Sku,
    decimal Quantity, decimal SalePrice, decimal TaxRatePercent, ProductType Type, string? ImageUrl,
    Dictionary<string, JsonElement> PosFields);

// ---------------- Import ----------------
public sealed record ImportErrorDto(int Row, string Column, string Message);

public sealed record ImportResultDto(
    int TotalRows, int ProductsCreated, int ProductsUpdated, int VariantsCreated, int VariantsUpdated,
    bool Committed, IReadOnlyList<ImportErrorDto> Errors);

// ---------------- Price lists ----------------
public sealed record PriceListDto(
    Guid Id, string Name, Guid? StoreId, string? CustomerGroup, DateTime? ValidFrom, DateTime? ValidTo,
    TimeOnly? StartTime, TimeOnly? EndTime, int Priority, bool IsActive, int ItemCount);

public sealed record SavePriceListRequest(
    [Required, StringLength(150)] string Name,
    Guid? StoreId,
    [StringLength(50)] string? CustomerGroup,
    DateTime? ValidFrom,
    DateTime? ValidTo,
    TimeOnly? StartTime,
    TimeOnly? EndTime,
    int Priority,
    bool IsActive);

public sealed record PriceListItemDto(Guid VariantId, string Sku, string ProductName, string? VariantName, decimal BasePrice, decimal Price);

public sealed record PriceListItemInput(Guid VariantId, [Range(0, double.MaxValue)] decimal Price);

public sealed record ResolvedPriceDto(Guid VariantId, decimal Price, decimal BasePrice, Guid? PriceListId, string? PriceListName);
