using AiPos.Api.Infrastructure;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/products")]
public sealed class ProductsController(
    AppDbContext db,
    ProductService products,
    ProductImportExportService importExport,
    ICustomFieldService fields,
    IPricingService pricing) : ControllerBase
{
    private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Search with paging, core filters, custom-field filters and custom-field sorting.</summary>
    [HttpPost("search"), HasPermission("Products.View")]
    public async Task<PagedResult<ProductListItemDto>> Search(ProductSearchRequest r, CancellationToken ct)
    {
        var page = Math.Max(1, r.Page);
        var pageSize = Math.Clamp(r.PageSize, 1, 200);
        var defs = await fields.GetDefinitionsAsync(CustomFieldEntity.Product, ct);

        var q = db.Products.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(r.Search))
        {
            var s = r.Search.Trim();
            q = q.Where(p => p.Name.Contains(s) || (p.NameUrdu != null && p.NameUrdu.Contains(s))
                             || p.Variants.Any(v => v.Sku.Contains(s) || v.Barcodes.Any(b => b.Barcode == s)));
        }

        if (r.CategoryId is Guid cid)
        {
            var ids = r.IncludeSubcategories ? await DescendantCategoryIdsAsync(cid, ct) : [cid];
            q = q.Where(p => p.CategoryId != null && ids.Contains(p.CategoryId.Value));
        }
        if (r.BrandId is Guid bid) q = q.Where(p => p.BrandId == bid);
        if (r.IsActive is bool active) q = q.Where(p => p.IsActive == active);

        q = fields.ApplyFilters(q, CustomFieldEntity.Product, r.CustomFilters, defs);

        // Sorting: core columns or "cf:<key>"
        if (r.SortBy?.StartsWith("cf:", StringComparison.Ordinal) == true)
        {
            var key = r.SortBy[3..];
            var def = defs.FirstOrDefault(d => d.Key == key) ?? throw new BadRequestException($"Unknown custom field '{key}'.");
            q = fields.OrderBy(q, def, r.SortDesc);
        }
        else
        {
            q = (r.SortBy?.ToLowerInvariant(), r.SortDesc) switch
            {
                ("price", false) => q.OrderBy(p => p.Variants.Where(v => v.IsDefault).Select(v => v.SalePrice).FirstOrDefault()),
                ("price", true) => q.OrderByDescending(p => p.Variants.Where(v => v.IsDefault).Select(v => v.SalePrice).FirstOrDefault()),
                ("created", false) => q.OrderBy(p => p.CreatedAt),
                ("created", true) => q.OrderByDescending(p => p.CreatedAt),
                (_, true) => q.OrderByDescending(p => p.Name),
                _ => q.OrderBy(p => p.Name)
            };
        }

        var total = await q.CountAsync(ct);
        var canCost = await products.CanViewCostAsync(ct);
        var rows = await q.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new
            {
                p.Id, p.Name, Category = p.Category!.Name, Brand = p.Brand!.Name, p.IsActive, p.ImageUrl, p.CustomFields,
                VariantCount = p.Variants.Count(),
                Default = p.Variants.OrderByDescending(v => v.IsDefault).ThenBy(v => v.Sku)
                    .Select(v => new { v.Sku, v.SalePrice, v.CostPrice, Barcode = v.Barcodes.Select(b => b.Barcode).FirstOrDefault() })
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        var reader = await fields.GetReaderAsync(CustomFieldEntity.Product, ct);
        var items = rows.Select(x => new ProductListItemDto(
            x.Id, x.Name, x.Category, x.Brand, x.Default?.Sku ?? "", x.Default?.Barcode,
            x.Default?.SalePrice ?? 0, canCost ? x.Default?.CostPrice : null, x.VariantCount, x.IsActive, x.ImageUrl,
            reader.Read(x.CustomFields))).ToList();

        return new PagedResult<ProductListItemDto>(items, page, pageSize, total);
    }

    [HttpGet("{id:guid}"), HasPermission("Products.View")]
    public Task<ProductDto> Get(Guid id, CancellationToken ct) => products.GetDtoAsync(id, ct);

    /// <summary>Barcode or SKU scan at the register (POS-01). Returns the price for the store/time.</summary>
    [HttpGet("scan/{code}"), HasPermission("Sales.Create")]
    public async Task<ScanResultDto> Scan(string code, [FromQuery] Guid? storeId, [FromQuery] string? customerGroup, CancellationToken ct)
    {
        code = code.Trim();
        var hit = await db.ProductBarcodes.AsNoTracking()
            .Where(b => b.Barcode == code && b.Variant.IsActive && b.Variant.Product.IsActive)
            .Select(b => new { b.VariantId, b.Quantity })
            .FirstOrDefaultAsync(ct);

        var variantId = hit?.VariantId ?? await db.ProductVariants.AsNoTracking()
            .Where(v => v.Sku == code.ToUpper() && v.IsActive && v.Product.IsActive)
            .Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Barcode/SKU", code);

        var v = await db.ProductVariants.AsNoTracking()
            .Where(x => x.Id == variantId)
            .Select(x => new
            {
                x.ProductId, x.Id, ProductName = x.Product.Name, x.Name, x.Sku, x.Product.Type, x.Product.ImageUrl,
                Tax = x.Product.TaxGroup == null ? 0 : x.Product.TaxGroup.RatePercent,
                ProductFields = x.Product.CustomFields, x.CustomFields
            })
            .FirstAsync(ct);

        var price = await pricing.ResolveAsync(variantId, storeId, customerGroup, null, ct);
        var posFields = (await fields.GetReaderAsync(CustomFieldEntity.Product, ct)).ReadPosFields(v.ProductFields);
        foreach (var (k, val) in (await fields.GetReaderAsync(CustomFieldEntity.ProductVariant, ct)).ReadPosFields(v.CustomFields))
            posFields[k] = val;

        return new ScanResultDto(v.ProductId, v.Id, v.ProductName, v.Name, v.Sku, hit?.Quantity ?? 1, price.Price, v.Tax, v.Type, v.ImageUrl, posFields);
    }

    [HttpPost, HasPermission("Products.Create")]
    public async Task<ActionResult<ProductDto>> Create(SaveProductRequest r, CancellationToken ct)
    {
        var product = await products.UpsertAsync(null, r, ct);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = product.Id }, await products.GetDtoAsync(product.Id, ct));
    }

    [HttpPut("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<ProductDto> Update(Guid id, SaveProductRequest r, CancellationToken ct)
    {
        var existing = await products.LoadForEditAsync(id, ct) ?? throw new NotFoundException("Product", id);
        await products.UpsertAsync(existing, r, ct);
        await db.SaveChangesAsync(ct);
        return await products.GetDtoAsync(id, ct);
    }

    [HttpDelete("{id:guid}"), HasPermission("Products.Delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var p = await products.LoadForEditAsync(id, ct) ?? throw new NotFoundException("Product", id);
        foreach (var v in p.Variants)
        {
            db.ProductBarcodes.RemoveRange(v.Barcodes);
            db.ProductVariants.Remove(v);
        }
        db.ProductUnitConversions.RemoveRange(p.UnitConversions);
        db.Products.Remove(p); // soft delete: sales history keeps working
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ Excel
    [HttpGet("import-template"), HasPermission("Products.Create")]
    public async Task<IActionResult> ImportTemplate(CancellationToken ct)
        => File(await importExport.BuildTemplateAsync(ct), XlsxType, "products-import-template.xlsx");

    /// <summary>Upload .xlsx. commit=false validates only (preview). Nothing is saved if any row has an error.</summary>
    [HttpPost("import"), HasPermission("Products.Create"), RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<ImportResultDto> Import(IFormFile file, [FromQuery] bool commit = false, [FromQuery] bool createMissing = true, CancellationToken ct = default)
    {
        if (file.Length == 0) throw new BadRequestException("The file is empty.");
        if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) throw new BadRequestException("Upload an .xlsx file.");
        await using var stream = file.OpenReadStream();
        return await importExport.ImportAsync(stream, commit, createMissing, ct);
    }

    [HttpGet("export"), HasPermission("Products.Export")]
    public async Task<IActionResult> Export(CancellationToken ct)
        => File(await importExport.ExportAsync(ct), XlsxType, $"products-{DateTime.UtcNow:yyyyMMdd-HHmm}.xlsx");

    // ------------------------------------------------------------------ helpers
    private async Task<List<Guid>> DescendantCategoryIdsAsync(Guid root, CancellationToken ct)
    {
        var all = await db.Categories.AsNoTracking().Select(c => new { c.Id, c.ParentId }).ToListAsync(ct);
        var byParent = all.ToLookup(c => c.ParentId);
        var result = new List<Guid> { root };
        for (var i = 0; i < result.Count; i++)
            result.AddRange(byParent[result[i]].Select(c => c.Id));
        return result;
    }
}
