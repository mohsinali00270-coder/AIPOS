using AiPos.Api.Infrastructure;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/price-lists")]
public sealed class PriceListsController(AppDbContext db, IPricingService pricing, IStoreAccess storeAccess) : ControllerBase
{
    [HttpGet, HasPermission("Products.View")]
    public async Task<IReadOnlyList<PriceListDto>> List(CancellationToken ct)
        => await db.PriceLists.AsNoTracking().OrderByDescending(p => p.Priority).ThenBy(p => p.Name)
            .Select(p => new PriceListDto(p.Id, p.Name, p.StoreId, p.CustomerGroup, p.ValidFrom, p.ValidTo,
                p.StartTime, p.EndTime, p.Priority, p.IsActive, p.Items.Count()))
            .ToListAsync(ct);

    [HttpGet("{id:guid}"), HasPermission("Products.View")]
    public async Task<PriceListDto> Get(Guid id, CancellationToken ct)
        => await db.PriceLists.AsNoTracking().Where(p => p.Id == id)
               .Select(p => new PriceListDto(p.Id, p.Name, p.StoreId, p.CustomerGroup, p.ValidFrom, p.ValidTo,
                   p.StartTime, p.EndTime, p.Priority, p.IsActive, p.Items.Count()))
               .FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Price list", id);

    [HttpPost, HasPermission("Products.Edit")]
    public async Task<ActionResult<PriceListDto>> Create(SavePriceListRequest r, CancellationToken ct)
    {
        var pl = new PriceList();
        await ApplyAsync(pl, r, ct);
        db.PriceLists.Add(pl);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = pl.Id }, await Get(pl.Id, ct));
    }

    [HttpPut("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<PriceListDto> Update(Guid id, SavePriceListRequest r, CancellationToken ct)
    {
        var pl = await db.PriceLists.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Price list", id);
        await ApplyAsync(pl, r, ct);
        await db.SaveChangesAsync(ct);
        return await Get(id, ct);
    }

    [HttpDelete("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var pl = await db.PriceLists.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Price list", id);
        db.PriceListItems.RemoveRange(pl.Items);
        db.PriceLists.Remove(pl);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/items"), HasPermission("Products.View")]
    public async Task<IReadOnlyList<PriceListItemDto>> Items(Guid id, CancellationToken ct)
        => await db.PriceListItems.AsNoTracking().Where(i => i.PriceListId == id)
            .OrderBy(i => i.Variant.Product.Name).ThenBy(i => i.Variant.Sku)
            .Select(i => new PriceListItemDto(i.VariantId, i.Variant.Sku, i.Variant.Product.Name, i.Variant.Name, i.Variant.SalePrice, i.Price))
            .ToListAsync(ct);

    /// <summary>Add or update prices. Send price items for the variants to change.</summary>
    [HttpPut("{id:guid}/items"), HasPermission("Products.Edit")]
    public async Task<IReadOnlyList<PriceListItemDto>> UpsertItems(Guid id, List<PriceListItemInput> items, CancellationToken ct)
    {
        if (!await db.PriceLists.AnyAsync(p => p.Id == id, ct)) throw new NotFoundException("Price list", id);
        var variantIds = items.Select(i => i.VariantId).Distinct().ToList();
        if (await db.ProductVariants.CountAsync(v => variantIds.Contains(v.Id), ct) != variantIds.Count)
            throw new BadRequestException("One or more variants do not exist.");

        var existing = await db.PriceListItems.Where(i => i.PriceListId == id && variantIds.Contains(i.VariantId)).ToListAsync(ct);
        foreach (var input in items.GroupBy(i => i.VariantId).Select(g => g.Last()))
        {
            var row = existing.FirstOrDefault(e => e.VariantId == input.VariantId);
            if (row is null) db.PriceListItems.Add(new PriceListItem { PriceListId = id, VariantId = input.VariantId, Price = input.Price });
            else row.Price = input.Price;
        }
        await db.SaveChangesAsync(ct);
        return await Items(id, ct);
    }

    [HttpDelete("{id:guid}/items/{variantId:guid}"), HasPermission("Products.Edit")]
    public async Task<IActionResult> RemoveItem(Guid id, Guid variantId, CancellationToken ct)
    {
        var row = await db.PriceListItems.FirstOrDefaultAsync(i => i.PriceListId == id && i.VariantId == variantId, ct)
                  ?? throw new NotFoundException("Price list item", variantId);
        db.PriceListItems.Remove(row);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Which price applies right now (or at a given time) for a store and customer group.</summary>
    [HttpGet("resolve"), HasPermission("Products.View")]
    public Task<ResolvedPriceDto> Resolve([FromQuery] Guid variantId, [FromQuery] Guid? storeId, [FromQuery] string? customerGroup,
        [FromQuery] DateTime? at, CancellationToken ct)
        => pricing.ResolveAsync(variantId, storeId, customerGroup, at, ct);

    private async Task ApplyAsync(PriceList pl, SavePriceListRequest r, CancellationToken ct)
    {
        if (r.ValidFrom is DateTime from && r.ValidTo is DateTime to && to < from)
            throw new BadRequestException("Valid To must be after Valid From.");
        if ((r.StartTime is null) != (r.EndTime is null))
            throw new BadRequestException("Set both start and end time, or neither.");
        if (r.StoreId is Guid sid)
        {
            if (!await db.Stores.AnyAsync(s => s.Id == sid, ct)) throw new NotFoundException("Store", sid);
            await storeAccess.EnsureCanAccessAsync(sid, ct);
        }

        pl.Name = r.Name.Trim();
        pl.StoreId = r.StoreId;
        pl.CustomerGroup = string.IsNullOrWhiteSpace(r.CustomerGroup) ? null : r.CustomerGroup.Trim();
        pl.ValidFrom = r.ValidFrom;
        pl.ValidTo = r.ValidTo;
        pl.StartTime = r.StartTime;
        pl.EndTime = r.EndTime;
        pl.Priority = r.Priority;
        pl.IsActive = r.IsActive;
    }
}
