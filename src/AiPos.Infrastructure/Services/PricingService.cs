using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Services;

/// <summary>
/// Picks the selling price for a variant: the active price list with the highest priority that matches
/// store, customer group, date range and time window; otherwise the variant's own sale price (PRD-07).
/// </summary>
public sealed class PricingService(AppDbContext db) : IPricingService
{
    public async Task<ResolvedPriceDto> ResolveAsync(Guid variantId, Guid? storeId, string? customerGroup, DateTime? at, CancellationToken ct = default)
    {
        var variant = await db.ProductVariants.AsNoTracking()
            .Where(v => v.Id == variantId)
            .Select(v => new { v.Id, v.SalePrice })
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Variant", variantId);

        var when = at ?? DateTime.UtcNow;
        var candidates = await db.PriceLists.AsNoTracking()
            .Where(pl => pl.IsActive
                         && (pl.StoreId == null || pl.StoreId == storeId)
                         && (pl.CustomerGroup == null || pl.CustomerGroup == customerGroup)
                         && (pl.ValidFrom == null || pl.ValidFrom <= when)
                         && (pl.ValidTo == null || pl.ValidTo >= when))
            .SelectMany(pl => pl.Items.Where(i => i.VariantId == variantId && !i.IsDeleted)
                .Select(i => new { pl.Id, pl.Name, pl.Priority, pl.StoreId, pl.CustomerGroup, pl.StartTime, pl.EndTime, i.Price }))
            .ToListAsync(ct);

        // Time-of-day windows (happy hour) are checked in memory; a window may cross midnight.
        var time = TimeOnly.FromDateTime(when);
        var best = candidates
            .Where(c => c.StartTime is null || c.EndTime is null || InWindow(time, c.StartTime.Value, c.EndTime.Value))
            .OrderByDescending(c => c.Priority)
            .ThenByDescending(c => c.StoreId != null)
            .ThenByDescending(c => c.CustomerGroup != null)
            .FirstOrDefault();

        return best is null
            ? new ResolvedPriceDto(variantId, variant.SalePrice, variant.SalePrice, null, null)
            : new ResolvedPriceDto(variantId, best.Price, variant.SalePrice, best.Id, best.Name);
    }

    private static bool InWindow(TimeOnly t, TimeOnly start, TimeOnly end)
        => start <= end ? t >= start && t <= end : t >= start || t <= end;
}
