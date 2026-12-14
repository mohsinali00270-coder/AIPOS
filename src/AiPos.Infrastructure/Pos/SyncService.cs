using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.CustomFields;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Pos;

/// <summary>
/// Offline register sync (OFF-01..07). Push is idempotent (client GUIDs) and processed in a safe order:
/// customers → shifts opened → cash movements → sales → returns → shifts closed. Each item succeeds or fails alone.
/// Pull returns everything changed since the last pull, including deletions.
/// </summary>
public sealed class SyncService(
    AppDbContext db,
    ICurrentUser me,
    IStoreAccess storeAccess,
    IPermissionService permissions,
    CustomerService customers,
    ShiftService shifts,
    SaleService sales,
    ReturnService returns,
    ILogger<SyncService> logger)
{
    private const int PageSize = 2000;

    public async Task<SyncPushResult> PushAsync(SyncPushRequest r, CancellationToken ct)
    {
        var register = await db.Registers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r.RegisterId, ct)
                       ?? throw new NotFoundException("Register", r.RegisterId);
        await storeAccess.EnsureCanAccessAsync(register.StoreId, ct);
        await db.Registers.Where(x => x.Id == register.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastSeenAt, DateTime.UtcNow), ct);

        var results = new List<SyncItemResult>();

        async Task Run(string kind, Guid id, Func<Task<(bool Duplicate, string? Number)>> work)
        {
            try
            {
                var (dup, number) = await work();
                results.Add(new SyncItemResult(kind, id, dup ? "duplicate" : "accepted", number, null));
            }
            catch (Exception ex) when (ex is AppException or DbUpdateException)
            {
                db.ChangeTracker.Clear(); // a failed item must not leak into the next one
                var message = ex is ValidationFailedException v
                    ? string.Join("; ", v.Errors.SelectMany(e => e.Value.Select(m => $"{e.Key}: {m}")))
                    : ex.Message;
                results.Add(new SyncItemResult(kind, id, "error", null, message));
                logger.LogWarning("Sync {Kind} {Id} failed: {Message}", kind, id, message);
            }
        }

        foreach (var c in r.Customers ?? [])
        {
            var id = c.Id ?? Guid.NewGuid();
            await Run("customer", id, async () => { var (_, existing) = await customers.QuickAddAsync(c with { Id = id }, ct); return (existing, null); });
        }

        foreach (var s in r.ShiftsOpened ?? [])
        {
            var id = s.Id ?? Guid.NewGuid();
            await Run("shift", id, async () => { var (_, dup) = await shifts.OpenAsync(s with { Id = id, RegisterId = r.RegisterId }, true, ct); return (dup, null); });
        }

        foreach (var m in r.CashMovements ?? [])
        {
            var id = m.Movement.Id ?? Guid.NewGuid();
            await Run("cashMovement", id, async () => { var (_, dup) = await shifts.AddCashMovementAsync(m.ShiftId, m.Movement with { Id = id }, true, ct); return (dup, null); });
        }

        foreach (var s in (r.Sales ?? []).OrderBy(x => x.DeviceCreatedAt ?? DateTime.MinValue))
        {
            var id = s.Id ?? Guid.NewGuid();
            await Run("sale", id, async () =>
            {
                var (sale, dup) = await sales.CompleteAsync(s with { Id = id, RegisterId = r.RegisterId }, offline: true, ct);
                return (dup, sale.Number);
            });
        }

        foreach (var x in (r.Returns ?? []).OrderBy(x => x.DeviceCreatedAt ?? DateTime.MinValue))
        {
            var id = x.Id ?? Guid.NewGuid();
            await Run("return", id, async () =>
            {
                var (ret, dup) = await returns.CreateAsync(x with { Id = id, RegisterId = r.RegisterId }, offline: true, ct);
                return (dup, ret.Number);
            });
        }

        foreach (var c in r.ShiftsClosed ?? [])
            await Run("shiftClose", c.ShiftId, async () => { var (_, dup) = await shifts.CloseAsync(c.ShiftId, c.Close, true, ct); return (dup, null); });

        return new SyncPushResult(DateTime.UtcNow,
            results.Count(x => x.Status == "accepted"), results.Count(x => x.Status == "duplicate"), results.Count(x => x.Status == "error"),
            results);
    }

    /// <summary>Master data changed since <paramref name="since"/> (null = full download). Keep ServerTime for the next pull.</summary>
    public async Task<SyncPullDto> PullAsync(Guid registerId, DateTime? since, CancellationToken ct)
    {
        var serverTime = DateTime.UtcNow;
        var register = await db.Registers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == registerId, ct) ?? throw new NotFoundException("Register", registerId);
        await storeAccess.EnsureCanAccessAsync(register.StoreId, ct);
        var storeId = register.StoreId;
        var full = since is null;
        var s = since ?? DateTime.MinValue;
        var tenantId = me.TenantId!.Value;

        // Products & variants
        var products = await db.Products.AsNoTracking().Where(p => full || (p.UpdatedAt ?? p.CreatedAt) > s).Take(PageSize)
            .Select(p => new SyncProductDto(p.Id, p.Name, p.NameUrdu, p.CategoryId, p.BrandId, p.BaseUnitId,
                p.TaxGroup == null ? 0 : p.TaxGroup.RatePercent, p.Type, p.TrackStock, p.ImageUrl, p.IsActive, p.CustomFields))
            .ToListAsync(ct);
        var variants = await db.ProductVariants.AsNoTracking().Where(v => full || (v.UpdatedAt ?? v.CreatedAt) > s).Take(PageSize)
            .Select(v => new SyncVariantDto(v.Id, v.ProductId, v.Sku, v.Name, v.SalePrice, v.Mrp, v.IsDefault, v.IsActive, v.CustomFields))
            .ToListAsync(ct);
        var barcodes = await db.ProductBarcodes.AsNoTracking().Where(b => full || (b.UpdatedAt ?? b.CreatedAt) > s).Take(PageSize * 2)
            .Select(b => new SyncBarcodeDto(b.Id, b.VariantId, b.Barcode, b.Quantity)).ToListAsync(ct);
        var categories = await db.Categories.AsNoTracking().Where(c => full || (c.UpdatedAt ?? c.CreatedAt) > s)
            .Select(c => new SyncCategoryDto(c.Id, c.ParentId, c.Name, c.NameUrdu, c.IsActive)).ToListAsync(ct);

        // Prices, promotions, coupons for this store
        var priceLists = await db.PriceLists.AsNoTracking().Where(p => (p.StoreId == null || p.StoreId == storeId) && (full || (p.UpdatedAt ?? p.CreatedAt) > s))
            .Select(p => new SyncPriceListDto(p.Id, p.Name, p.StoreId, p.CustomerGroup, p.ValidFrom, p.ValidTo, p.StartTime, p.EndTime, p.Priority, p.IsActive))
            .ToListAsync(ct);
        var listIds = await db.PriceLists.Where(p => p.StoreId == null || p.StoreId == storeId).Select(p => p.Id).ToListAsync(ct);
        var priceItems = await db.PriceListItems.AsNoTracking().Where(i => listIds.Contains(i.PriceListId) && (full || (i.UpdatedAt ?? i.CreatedAt) > s))
            .Take(PageSize * 2).Select(i => new SyncPriceListItemDto(i.Id, i.PriceListId, i.VariantId, i.Price)).ToListAsync(ct);

        var promotions = (await db.Promotions.AsNoTracking().Where(p => (p.StoreId == null || p.StoreId == storeId) && (full || (p.UpdatedAt ?? p.CreatedAt) > s)).ToListAsync(ct))
            .Select(PromotionMapper.ToDto).ToList();
        var coupons = await db.Coupons.AsNoTracking().Where(c => full || (c.UpdatedAt ?? c.CreatedAt) > s)
            .Select(c => new CouponDto(c.Id, c.Code, c.Description, c.DiscountType, c.Value, c.MinSubtotal, c.MaxDiscount, c.ValidFrom, c.ValidTo, c.UsageLimit, c.UsedCount, c.IsActive))
            .ToListAsync(ct);

        // Customers (balances change with every sale, so UpdatedAt is bumped by the atomic updates)
        var customerRows = await db.Customers.AsNoTracking().Where(c => full || (c.UpdatedAt ?? c.CreatedAt) > s).Take(PageSize)
            .Select(c => new SyncCustomerDto(c.Id, c.Name, c.Phone, c.CustomerGroup, c.CreditLimit, c.Balance, c.StoreCredit, c.LoyaltyPoints, c.IsTaxExempt, c.IsActive))
            .ToListAsync(ct);

        // Users who may work at this store, with PIN hashes for offline login/approval (OFF-06).
        // PIN hashes go only to a token issued to this register (PIN login on the device).
        var includePins = me.RegisterId == registerId;
        var userRows = await db.Users.AsNoTracking()
            .Where(u => u.IsOwner || u.UserStores.Any(us => us.StoreId == storeId))
            .Select(u => new { u.Id, u.Username, u.FullName, u.PinHash, u.IsOwner, u.IsActive })
            .ToListAsync(ct);
        var users = new List<SyncUserDto>();
        var approvalLimits = db.UserRoles.AsNoTracking();
        foreach (var u in userRows)
        {
            var roles = await approvalLimits.Where(ur => ur.UserId == u.Id && !ur.Role.IsDeleted)
                .Select(ur => new { ur.Role.MaxDiscountPercent, ur.Role.MaxRefundAmount, ur.Role.MaxCashOutAmount }).ToListAsync(ct);
            var perms = await permissions.GetPermissionsAsync(u.Id, ct);
            users.Add(new SyncUserDto(u.Id, u.Username, u.FullName, includePins ? u.PinHash : null, u.IsOwner, u.IsActive,
                u.IsOwner ? 100 : roles.Count == 0 ? 0 : roles.Max(x => x.MaxDiscountPercent),
                u.IsOwner || roles.Any(x => x.MaxRefundAmount == null) ? null : roles.Max(x => x.MaxRefundAmount),
                u.IsOwner || roles.Any(x => x.MaxCashOutAmount == null) ? null : roles.Max(x => x.MaxCashOutAmount),
                perms.OrderBy(p => p).ToList()));
        }

        var fieldDefs = (await db.FieldDefinitions.AsNoTracking().Include(f => f.Permissions).Where(f => !f.IsRetired).ToListAsync(ct))
            .Select(CustomFieldAdminService.ToDto).ToList();

        var stock = await db.StockLevels.AsNoTracking().Where(x => x.StoreId == storeId && (full || (x.UpdatedAt ?? x.CreatedAt) > s))
            .Take(PageSize * 5).Select(x => new SyncStockDto(x.VariantId, x.Quantity)).ToListAsync(ct);

        // Deletions since the last pull (soft-deleted rows)
        var deleted = new List<DeletedRefDto>();
        if (!full)
        {
            async Task Deleted<T>(IQueryable<T> set, string kind) where T : Domain.Common.TenantEntity
                => deleted.AddRange((await set.IgnoreQueryFilters()
                    .Where(x => x.TenantId == tenantId && x.IsDeleted && x.UpdatedAt > s).Select(x => x.Id).ToListAsync(ct))
                    .Select(id => new DeletedRefDto(kind, id)));

            await Deleted(db.Products, "product");
            await Deleted(db.ProductVariants, "variant");
            await Deleted(db.ProductBarcodes, "barcode");
            await Deleted(db.Categories, "category");
            await Deleted(db.PriceLists, "priceList");
            await Deleted(db.PriceListItems, "priceListItem");
            await Deleted(db.Promotions, "promotion");
            await Deleted(db.Coupons, "coupon");
            await Deleted(db.Customers, "customer");
        }

        var loyalty = await db.LoyaltyPrograms.AsNoTracking().FirstOrDefaultAsync(ct);
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenantId, ct);

        var hasMore = products.Count == PageSize || variants.Count == PageSize || customerRows.Count == PageSize
                      || barcodes.Count == PageSize * 2 || priceItems.Count == PageSize * 2 || stock.Count == PageSize * 5;

        return new SyncPullDto(
            // When paging, the client pulls again with the same "since" until HasMore is false, then stores ServerTime.
            serverTime, since, hasMore, products, variants, barcodes, categories, priceLists, priceItems, promotions, coupons,
            customerRows, users, fieldDefs, stock, deleted,
            loyalty is null ? null : new LoyaltyProgramDto(loyalty.IsEnabled, loyalty.SpendPerPoint, loyalty.PointValue, loyalty.MinRedeemPoints, loyalty.MaxRedeemPercent, loyalty.ExpiryDays),
            PosSettingsMapper.ToDto(tenant));
    }
}

public static class PromotionMapper
{
    public static PromotionDto ToDto(Domain.Entities.Promotion p) => new(
        p.Id, p.Name, p.Type, p.Value, p.BuyQuantity, p.GetQuantity, p.CategoryId,
        string.IsNullOrWhiteSpace(p.VariantIdsJson) ? [] : JsonSerializer.Deserialize<List<Guid>>(p.VariantIdsJson) ?? [],
        p.MinSubtotal, p.ValidFrom, p.ValidTo, p.DaysOfWeek, p.StartTime, p.EndTime, p.StoreId, p.Priority, p.IsActive);
}

public static class PosSettingsMapper
{
    public static PosSettingsDto ToDto(Domain.Entities.Tenant t) => new(
        t.PricesIncludeTax, t.CashRoundingStep, t.AllowNegativeStock, t.OverShortAlertAmount, t.ReturnDaysLimit, t.ReceiptHeader, t.ReceiptFooter);
}
