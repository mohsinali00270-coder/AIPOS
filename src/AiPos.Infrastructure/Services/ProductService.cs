using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Services;

/// <summary>Values already claimed by other rows in the same import batch.</summary>
public sealed class BatchReservations
{
    public HashSet<string> Skus { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Barcodes { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Create / update products with variants, barcodes, units and custom fields. Shared by API and Excel import.</summary>
public sealed class ProductService(
    AppDbContext db,
    ICustomFieldService fields,
    IPermissionService permissions,
    ICurrentUser me)
{
    private bool? _canViewCost;

    public async Task<bool> CanViewCostAsync(CancellationToken ct)
        => _canViewCost ??= me.UserId is Guid uid && await permissions.HasPermissionAsync(uid, Perms.ProductsViewCost, ct);

    public Task<Product?> LoadForEditAsync(Guid id, CancellationToken ct)
        => db.Products
            .Include(p => p.Variants).ThenInclude(v => v.Barcodes)
            .Include(p => p.UnitConversions)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

    /// <summary>Validates and applies the request. New products are added to the context; caller saves.</summary>
    public async Task<Product> UpsertAsync(Product? existing, SaveProductRequest r, CancellationToken ct, BatchReservations? batch = null)
    {
        var isNew = existing is null;
        var product = existing ?? new Product();
        var errors = new Dictionary<string, List<string>>();
        void Error(string key, string msg)
        {
            if (!errors.TryGetValue(key, out var list)) errors[key] = list = [];
            list.Add(msg);
        }

        // ---- references
        if (!await db.Units.AnyAsync(u => u.Id == r.BaseUnitId, ct)) Error("baseUnitId", "Unit not found.");
        if (r.CategoryId is Guid cid && !await db.Categories.AnyAsync(c => c.Id == cid, ct)) Error("categoryId", "Category not found.");
        if (r.BrandId is Guid bid && !await db.Brands.AnyAsync(b => b.Id == bid, ct)) Error("brandId", "Brand not found.");
        if (r.TaxGroupId is Guid tid && !await db.TaxGroups.AnyAsync(t => t.Id == tid, ct)) Error("taxGroupId", "Tax group not found.");

        // ---- variants: SKUs and barcodes
        var variants = r.Variants ?? [];
        if (variants.Count == 0) Error("variants", "At least one variant (SKU) is required.");
        if (variants.Count(v => v.IsDefault) > 1) Error("variants", "Only one variant can be the default.");

        var skus = variants.Select(v => v.Sku.Trim().ToUpperInvariant()).ToList();
        foreach (var dup in skus.GroupBy(s => s).Where(g => g.Count() > 1)) Error("variants", $"SKU '{dup.Key}' is repeated.");

        var ownVariantIds = product.Variants.Select(v => v.Id).ToHashSet();
        for (var i = 0; i < variants.Count; i++)
        {
            var v = variants[i];
            if (v.Id is Guid vid && !ownVariantIds.Contains(vid)) Error($"variants[{i}].id", "Variant does not belong to this product.");

            var sku = skus[i];
            if (batch is not null && !batch.Skus.Add(sku)) Error($"variants[{i}].sku", $"SKU '{sku}' is used by another row in this file.");
            else if (await db.ProductVariants.AnyAsync(x => x.Sku == sku && x.ProductId != product.Id, ct))
                Error($"variants[{i}].sku", $"SKU '{sku}' already exists.");
        }

        var allBarcodes = variants.SelectMany(v => v.Barcodes ?? []).Select(b => b.Barcode.Trim()).Where(b => b.Length > 0).ToList();
        foreach (var dup in allBarcodes.GroupBy(b => b).Where(g => g.Count() > 1)) Error("variants", $"Barcode '{dup.Key}' is repeated.");
        foreach (var code in allBarcodes.Distinct())
        {
            if (batch is not null && !batch.Barcodes.Add(code)) Error("variants", $"Barcode '{code}' is used by another row in this file.");
            else if (await db.ProductBarcodes.AnyAsync(b => b.Barcode == code && b.Variant.ProductId != product.Id, ct))
                Error("variants", $"Barcode '{code}' is already assigned to another product.");
        }

        // ---- unit conversions
        var units = r.Units ?? [];
        if (units.Any(u => u.UnitId == r.BaseUnitId)) Error("units", "The base unit does not need a conversion.");
        if (units.Select(u => u.UnitId).Distinct().Count() != units.Count) Error("units", "A unit is listed twice.");
        var unitIds = units.Select(u => u.UnitId).Distinct().ToList();
        if (unitIds.Count > 0 && await db.Units.CountAsync(u => unitIds.Contains(u.Id), ct) != unitIds.Count) Error("units", "Unit not found.");

        if (errors.Count > 0) throw new ValidationFailedException(errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));

        // ---- product core
        product.Name = r.Name.Trim();
        product.NameUrdu = r.NameUrdu?.Trim();
        product.Description = r.Description;
        product.CategoryId = r.CategoryId;
        product.BrandId = r.BrandId;
        product.BaseUnitId = r.BaseUnitId;
        product.TaxGroupId = r.TaxGroupId;
        product.Type = r.Type;
        product.TrackStock = r.Type != ProductType.Service && r.TrackStock;
        product.TrackBatches = r.TrackBatches;
        product.TrackSerials = r.TrackSerials;
        product.ImageUrl = r.ImageUrl;
        product.IsActive = r.IsActive;

        var productCore = new Dictionary<string, object?>
        {
            ["name"] = product.Name, ["nameUrdu"] = product.NameUrdu, ["description"] = product.Description,
            ["categoryId"] = product.CategoryId?.ToString(), ["brandId"] = product.BrandId?.ToString(),
            ["baseUnitId"] = product.BaseUnitId.ToString(), ["taxGroupId"] = product.TaxGroupId?.ToString(),
            ["type"] = product.Type.ToString(), ["trackStock"] = product.TrackStock, ["isActive"] = product.IsActive
        };
        product.CustomFields = await fields.ValidateAndMergeAsync(
            CustomFieldEntity.Product, product.Id, isNew, r.CustomFields, product.CustomFields, productCore, "customFields", ct);

        if (isNew) db.Products.Add(product);

        // ---- variants
        var canCost = await CanViewCostAsync(ct);
        var defaultIndex = Math.Max(0, variants.FindIndex(v => v.IsDefault));
        var keep = new HashSet<Guid>();

        for (var i = 0; i < variants.Count; i++)
        {
            var vr = variants[i];
            var variantIsNew = vr.Id is null;
            var v = variantIsNew ? new ProductVariant { ProductId = product.Id } : product.Variants.First(x => x.Id == vr.Id);
            if (variantIsNew) product.Variants.Add(v);

            v.Sku = skus[i];
            v.Name = vr.Name?.Trim();
            v.Attributes = vr.Attributes is { Count: > 0 } ? JsonSerializer.Serialize(vr.Attributes) : null;
            if (canCost && vr.CostPrice is decimal cost) v.CostPrice = cost;
            v.SalePrice = vr.SalePrice;
            v.Mrp = vr.Mrp;
            v.IsDefault = i == defaultIndex;
            v.IsActive = vr.IsActive;

            SyncBarcodes(v, vr.Barcodes ?? []);

            var variantCore = new Dictionary<string, object?>
            {
                ["sku"] = v.Sku, ["name"] = v.Name, ["costPrice"] = v.CostPrice, ["salePrice"] = v.SalePrice,
                ["mrp"] = v.Mrp, ["isActive"] = v.IsActive, ["productId"] = product.Id.ToString()
            };
            v.CustomFields = await fields.ValidateAndMergeAsync(
                CustomFieldEntity.ProductVariant, v.Id, variantIsNew, vr.CustomFields, v.CustomFields, variantCore,
                $"variants[{i}].customFields", ct);

            keep.Add(v.Id);
        }

        foreach (var removed in product.Variants.Where(x => !keep.Contains(x.Id) && !x.IsDeleted).ToList())
        {
            db.ProductBarcodes.RemoveRange(removed.Barcodes);
            db.ProductVariants.Remove(removed); // soft delete keeps sales history intact
        }

        // ---- unit conversions
        foreach (var uc in product.UnitConversions.Where(x => units.All(u => u.UnitId != x.UnitId)).ToList())
            db.ProductUnitConversions.Remove(uc);
        foreach (var u in units)
        {
            var uc = product.UnitConversions.FirstOrDefault(x => x.UnitId == u.UnitId && !x.IsDeleted);
            if (uc is null) product.UnitConversions.Add(uc = new ProductUnitConversion { ProductId = product.Id, UnitId = u.UnitId });
            uc.Factor = u.Factor;
            uc.IsPurchaseUnit = u.IsPurchaseUnit;
            uc.IsSaleUnit = u.IsSaleUnit;
        }

        return product;
    }

    private void SyncBarcodes(ProductVariant v, List<BarcodeDto> wanted)
    {
        var target = wanted.Where(b => !string.IsNullOrWhiteSpace(b.Barcode))
            .GroupBy(b => b.Barcode.Trim()).Select(g => new BarcodeDto(g.Key, g.Last().Quantity <= 0 ? 1 : g.Last().Quantity)).ToList();

        foreach (var old in v.Barcodes.Where(b => !b.IsDeleted && target.All(t => t.Barcode != b.Barcode)).ToList())
            db.ProductBarcodes.Remove(old);

        foreach (var t in target)
        {
            var existing = v.Barcodes.FirstOrDefault(b => b.Barcode == t.Barcode && !b.IsDeleted);
            if (existing is null) v.Barcodes.Add(new ProductBarcode { VariantId = v.Id, Barcode = t.Barcode, Quantity = t.Quantity });
            else existing.Quantity = t.Quantity;
        }
    }

    // ------------------------------------------------------------------ read
    public async Task<ProductDto> GetDtoAsync(Guid id, CancellationToken ct)
    {
        var p = await db.Products.AsNoTracking()
            .Include(x => x.Category).Include(x => x.Brand).Include(x => x.BaseUnit).Include(x => x.TaxGroup)
            .Include(x => x.Variants).ThenInclude(v => v.Barcodes)
            .Include(x => x.UnitConversions).ThenInclude(u => u.Unit)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Product", id);

        var productReader = await fields.GetReaderAsync(CustomFieldEntity.Product, ct);
        var variantReader = await fields.GetReaderAsync(CustomFieldEntity.ProductVariant, ct);
        var canCost = await CanViewCostAsync(ct);

        return new ProductDto(
            p.Id, p.Name, p.NameUrdu, p.Description,
            p.CategoryId, p.Category?.Name, p.BrandId, p.Brand?.Name,
            p.BaseUnitId, p.BaseUnit.Symbol, p.TaxGroupId, p.TaxGroup?.Name, p.TaxGroup?.RatePercent ?? 0,
            p.Type, p.TrackStock, p.TrackBatches, p.TrackSerials, p.ImageUrl, p.IsActive,
            p.Variants.OrderByDescending(v => v.IsDefault).ThenBy(v => v.Sku).Select(v => new VariantDto(
                v.Id, v.Sku, v.Name,
                v.Attributes is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(v.Attributes),
                canCost ? v.CostPrice : null, v.SalePrice, v.Mrp,
                canCost && v.SalePrice > 0 ? Math.Round((v.SalePrice - v.CostPrice) / v.SalePrice * 100, 2) : null,
                v.IsDefault, v.IsActive,
                v.Barcodes.Select(b => new BarcodeDto(b.Barcode, b.Quantity)).ToList(),
                variantReader.Read(v.CustomFields))).ToList(),
            p.UnitConversions.Select(u => new UnitConversionDto(u.UnitId, u.Unit.Symbol, u.Factor, u.IsPurchaseUnit, u.IsSaleUnit)).ToList(),
            productReader.Read(p.CustomFields));
    }
}
