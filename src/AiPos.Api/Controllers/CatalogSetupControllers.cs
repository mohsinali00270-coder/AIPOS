using AiPos.Api.Infrastructure;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Api.Controllers;

// Categories, brands, units and tax groups use the Products.* permissions.

[ApiController]
[Route("api/categories")]
public sealed class CategoriesController(AppDbContext db, ICustomFieldService fields) : ControllerBase
{
    [HttpGet, HasPermission("Products.View")]
    public async Task<IReadOnlyList<CategoryDto>> List([FromQuery] Guid? parentId, [FromQuery] bool includeInactive = false, CancellationToken ct = default)
    {
        var q = db.Categories.AsNoTracking();
        if (parentId is Guid pid) q = q.Where(c => c.ParentId == pid);
        if (!includeInactive) q = q.Where(c => c.IsActive);

        var rows = await q.OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new { c, Count = db.Products.Count(p => p.CategoryId == c.Id) })
            .ToListAsync(ct);
        var reader = await fields.GetReaderAsync(CustomFieldEntity.Category, ct);
        return rows.Select(x => ToDto(x.c, x.Count, reader)).ToList();
    }

    [HttpGet("tree"), HasPermission("Products.View")]
    public async Task<IReadOnlyList<CategoryTreeNodeDto>> Tree([FromQuery] bool includeInactive = false, CancellationToken ct = default)
    {
        var all = await db.Categories.AsNoTracking().Where(c => includeInactive || c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
        var byParent = all.ToLookup(c => c.ParentId);
        List<CategoryTreeNodeDto> Build(Guid? parent) =>
            byParent[parent].Select(c => new CategoryTreeNodeDto(c.Id, c.Name, c.NameUrdu, c.IsActive, Build(c.Id))).ToList();
        return Build(null);
    }

    [HttpGet("{id:guid}"), HasPermission("Products.View")]
    public async Task<CategoryDto> Get(Guid id, CancellationToken ct)
    {
        var c = await db.Categories.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Category", id);
        var count = await db.Products.CountAsync(p => p.CategoryId == id, ct);
        return ToDto(c, count, await fields.GetReaderAsync(CustomFieldEntity.Category, ct));
    }

    [HttpPost, HasPermission("Products.Create")]
    public async Task<ActionResult<CategoryDto>> Create(SaveCategoryRequest r, CancellationToken ct)
    {
        var c = new Category();
        await ApplyAsync(c, r, isNew: true, ct);
        db.Categories.Add(c);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = c.Id }, await Get(c.Id, ct));
    }

    [HttpPut("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<CategoryDto> Update(Guid id, SaveCategoryRequest r, CancellationToken ct)
    {
        var c = await db.Categories.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Category", id);
        await ApplyAsync(c, r, isNew: false, ct);
        await db.SaveChangesAsync(ct);
        return await Get(id, ct);
    }

    [HttpDelete("{id:guid}"), HasPermission("Products.Delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var c = await db.Categories.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Category", id);
        if (await db.Categories.AnyAsync(x => x.ParentId == id, ct)) throw new BadRequestException("Move or delete the sub-categories first.");
        if (await db.Products.AnyAsync(p => p.CategoryId == id, ct)) throw new BadRequestException("Category has products. Move them first.");
        db.Categories.Remove(c);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task ApplyAsync(Category c, SaveCategoryRequest r, bool isNew, CancellationToken ct)
    {
        var name = r.Name.Trim();
        if (await db.Categories.AnyAsync(x => x.Name == name && x.ParentId == r.ParentId && x.Id != c.Id, ct))
            throw new ConflictException($"Category '{name}' already exists here.");

        if (r.ParentId is Guid parentId)
        {
            if (parentId == c.Id) throw new BadRequestException("A category cannot be its own parent.");
            // Walk up from the new parent; finding this category means a cycle.
            Guid? cursor = parentId;
            var guard = 0;
            while (cursor is Guid cur && guard++ < 50)
            {
                var parent = await db.Categories.AsNoTracking().Where(x => x.Id == cur).Select(x => new { x.Id, x.ParentId }).FirstOrDefaultAsync(ct)
                             ?? throw new NotFoundException("Parent category", cur);
                if (parent.ParentId == c.Id) throw new BadRequestException("This move would create a loop.");
                cursor = parent.ParentId;
            }
        }

        c.ParentId = r.ParentId;
        c.Name = name;
        c.NameUrdu = r.NameUrdu;
        c.Code = r.Code;
        c.SortOrder = r.SortOrder;
        c.IsActive = r.IsActive;
        c.CustomFields = await fields.ValidateAndMergeAsync(CustomFieldEntity.Category, c.Id, isNew, r.CustomFields, c.CustomFields,
            new Dictionary<string, object?> { ["name"] = c.Name, ["parentId"] = c.ParentId?.ToString(), ["isActive"] = c.IsActive, ["code"] = c.Code },
            ct: ct);
    }

    private static CategoryDto ToDto(Category c, int count, ICustomFieldReader reader)
        => new(c.Id, c.ParentId, c.Name, c.NameUrdu, c.Code, c.SortOrder, c.IsActive, count, reader.Read(c.CustomFields));
}

[ApiController]
[Route("api/brands")]
public sealed class BrandsController(AppDbContext db, ICustomFieldService fields) : ControllerBase
{
    [HttpGet, HasPermission("Products.View")]
    public async Task<IReadOnlyList<BrandDto>> List([FromQuery] string? search, CancellationToken ct)
    {
        var q = db.Brands.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(b => b.Name.Contains(search));
        var rows = await q.OrderBy(b => b.Name).Select(b => new { b, Count = db.Products.Count(p => p.BrandId == b.Id) }).ToListAsync(ct);
        var reader = await fields.GetReaderAsync(CustomFieldEntity.Brand, ct);
        return rows.Select(x => new BrandDto(x.b.Id, x.b.Name, x.b.IsActive, x.Count, reader.Read(x.b.CustomFields))).ToList();
    }

    [HttpPost, HasPermission("Products.Create")]
    public async Task<BrandDto> Create(SaveBrandRequest r, CancellationToken ct)
    {
        var b = new Brand();
        await ApplyAsync(b, r, true, ct);
        db.Brands.Add(b);
        await db.SaveChangesAsync(ct);
        return new BrandDto(b.Id, b.Name, b.IsActive, 0, (await fields.GetReaderAsync(CustomFieldEntity.Brand, ct)).Read(b.CustomFields));
    }

    [HttpPut("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<BrandDto> Update(Guid id, SaveBrandRequest r, CancellationToken ct)
    {
        var b = await db.Brands.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Brand", id);
        await ApplyAsync(b, r, false, ct);
        await db.SaveChangesAsync(ct);
        var count = await db.Products.CountAsync(p => p.BrandId == id, ct);
        return new BrandDto(b.Id, b.Name, b.IsActive, count, (await fields.GetReaderAsync(CustomFieldEntity.Brand, ct)).Read(b.CustomFields));
    }

    [HttpDelete("{id:guid}"), HasPermission("Products.Delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var b = await db.Brands.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Brand", id);
        if (await db.Products.AnyAsync(p => p.BrandId == id, ct)) throw new BadRequestException("Brand has products.");
        db.Brands.Remove(b);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task ApplyAsync(Brand b, SaveBrandRequest r, bool isNew, CancellationToken ct)
    {
        var name = r.Name.Trim();
        if (await db.Brands.AnyAsync(x => x.Name == name && x.Id != b.Id, ct)) throw new ConflictException($"Brand '{name}' already exists.");
        b.Name = name;
        b.IsActive = r.IsActive;
        b.CustomFields = await fields.ValidateAndMergeAsync(CustomFieldEntity.Brand, b.Id, isNew, r.CustomFields, b.CustomFields,
            new Dictionary<string, object?> { ["name"] = b.Name, ["isActive"] = b.IsActive }, ct: ct);
    }
}

[ApiController]
[Route("api/units")]
public sealed class UnitsController(AppDbContext db) : ControllerBase
{
    [HttpGet, HasPermission("Products.View")]
    public async Task<IReadOnlyList<UnitDto>> List(CancellationToken ct)
        => await db.Units.AsNoTracking().OrderBy(u => u.Name)
            .Select(u => new UnitDto(u.Id, u.Name, u.Symbol, u.AllowsDecimal, u.IsActive)).ToListAsync(ct);

    [HttpPost, HasPermission("Products.Create")]
    public async Task<UnitDto> Create(SaveUnitRequest r, CancellationToken ct)
    {
        var symbol = r.Symbol.Trim().ToLowerInvariant();
        if (await db.Units.AnyAsync(u => u.Symbol == symbol, ct)) throw new ConflictException($"Unit '{symbol}' already exists.");
        var u = new Unit { Name = r.Name.Trim(), Symbol = symbol, AllowsDecimal = r.AllowsDecimal, IsActive = r.IsActive };
        db.Units.Add(u);
        await db.SaveChangesAsync(ct);
        return new UnitDto(u.Id, u.Name, u.Symbol, u.AllowsDecimal, u.IsActive);
    }

    [HttpPut("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<UnitDto> Update(Guid id, SaveUnitRequest r, CancellationToken ct)
    {
        var u = await db.Units.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Unit", id);
        var symbol = r.Symbol.Trim().ToLowerInvariant();
        if (await db.Units.AnyAsync(x => x.Symbol == symbol && x.Id != id, ct)) throw new ConflictException($"Unit '{symbol}' already exists.");
        u.Name = r.Name.Trim();
        u.Symbol = symbol;
        u.AllowsDecimal = r.AllowsDecimal;
        u.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        return new UnitDto(u.Id, u.Name, u.Symbol, u.AllowsDecimal, u.IsActive);
    }

    [HttpDelete("{id:guid}"), HasPermission("Products.Delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var u = await db.Units.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Unit", id);
        if (await db.Products.AnyAsync(p => p.BaseUnitId == id, ct) || await db.ProductUnitConversions.AnyAsync(c => c.UnitId == id, ct))
            throw new BadRequestException("Unit is used by products.");
        db.Units.Remove(u);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/tax-groups")]
public sealed class TaxGroupsController(AppDbContext db) : ControllerBase
{
    [HttpGet, HasPermission("Products.View")]
    public async Task<IReadOnlyList<TaxGroupDto>> List(CancellationToken ct)
        => await db.TaxGroups.AsNoTracking().OrderBy(t => t.RatePercent)
            .Select(t => new TaxGroupDto(t.Id, t.Name, t.RatePercent, t.IsActive)).ToListAsync(ct);

    [HttpPost, HasPermission(Perms.TenantEdit)]
    public async Task<TaxGroupDto> Create(SaveTaxGroupRequest r, CancellationToken ct)
    {
        var name = r.Name.Trim();
        if (await db.TaxGroups.AnyAsync(t => t.Name == name, ct)) throw new ConflictException($"Tax group '{name}' already exists.");
        var t = new TaxGroup { Name = name, RatePercent = r.RatePercent, IsActive = r.IsActive };
        db.TaxGroups.Add(t);
        await db.SaveChangesAsync(ct);
        return new TaxGroupDto(t.Id, t.Name, t.RatePercent, t.IsActive);
    }

    [HttpPut("{id:guid}"), HasPermission(Perms.TenantEdit)]
    public async Task<TaxGroupDto> Update(Guid id, SaveTaxGroupRequest r, CancellationToken ct)
    {
        var t = await db.TaxGroups.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Tax group", id);
        var name = r.Name.Trim();
        if (await db.TaxGroups.AnyAsync(x => x.Name == name && x.Id != id, ct)) throw new ConflictException($"Tax group '{name}' already exists.");
        t.Name = name;
        t.RatePercent = r.RatePercent;
        t.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        return new TaxGroupDto(t.Id, t.Name, t.RatePercent, t.IsActive);
    }

    [HttpDelete("{id:guid}"), HasPermission(Perms.TenantEdit)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var t = await db.TaxGroups.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Tax group", id);
        if (await db.Products.AnyAsync(p => p.TaxGroupId == id, ct)) throw new BadRequestException("Tax group is used by products.");
        db.TaxGroups.Remove(t);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}
