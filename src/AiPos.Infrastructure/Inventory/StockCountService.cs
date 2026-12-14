using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Pos;
using AiPos.Infrastructure.Workflows;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Inventory;

/// <summary>
/// Full and cycle counts (INV-04). System quantities are captured when the count starts; the variance
/// (counted − captured) is applied when posted, so sales during counting do not distort it. Uncounted lines are left unchanged.
/// </summary>
public sealed class StockCountService(
    AppDbContext db,
    ICurrentUser me,
    IStoreAccess storeAccess,
    ApprovalService approvals,
    PosAtomic atomic,
    WorkflowEngine workflows,
    InventoryService inventory)
{
    public async Task<StockCountDto> StartAsync(StartCountRequest r, CancellationToken ct)
    {
        await storeAccess.EnsureCanAccessAsync(r.StoreId, ct);
        var store = await db.Stores.AsNoTracking().FirstAsync(s => s.Id == r.StoreId, ct);
        if (await db.StockCounts.AnyAsync(c => c.StoreId == r.StoreId && c.Status == StockCountStatus.Open && c.Type == StockCountType.Full, ct)
            && r.Type == StockCountType.Full)
            throw new ConflictException("A full count is already open for this store.");

        var variants = db.ProductVariants.AsNoTracking().Where(v => v.IsActive && v.Product.TrackStock && v.Product.IsActive);
        if (r.Type == StockCountType.Cycle)
        {
            if (r.VariantIds is { Count: > 0 }) variants = variants.Where(v => r.VariantIds.Contains(v.Id));
            else if (r.CategoryId is Guid cid) variants = variants.Where(v => v.Product.CategoryId == cid);
            else throw new BadRequestException("A cycle count needs a category or a list of items.");
        }
        else if (r.CategoryId is Guid cid) variants = variants.Where(v => v.Product.CategoryId == cid);

        var lines = await variants.Select(v => new
        {
            v.Id, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name, v.CostPrice,
            Qty = db.StockLevels.Where(l => l.StoreId == r.StoreId && l.VariantId == v.Id).Select(l => (decimal?)l.Quantity).FirstOrDefault() ?? 0
        }).ToListAsync(ct);
        if (lines.Count == 0) throw new BadRequestException("No items match this count.");

        var count = new StockCount
        {
            StoreId = r.StoreId, Type = r.Type, Status = StockCountStatus.Open, CategoryId = r.CategoryId, IsBlind = r.IsBlind, Notes = r.Notes,
            StartedBy = me.UserId!.Value, StartedByName = me.UserName ?? "", StartedAt = DateTime.UtcNow,
            Number = await atomic.NextNumberAsync(me.TenantId!.Value, store.Id, store.Code, DocumentType.StockCount, ct)
        };
        foreach (var l in lines)
            count.Lines.Add(new StockCountLine { CountId = count.Id, VariantId = l.Id, Sku = l.Sku, Name = l.Name, SystemQuantity = l.Qty, UnitCost = l.CostPrice });
        db.StockCounts.Add(count);
        await db.SaveChangesAsync(ct);
        return await GetAsync(count.Id, ct);
    }

    /// <summary>Enter counts by variant id, SKU or barcode. Add = true adds to what was already counted (scan mode).</summary>
    public async Task<StockCountDto> EnterAsync(Guid id, EnterCountsRequest r, CancellationToken ct)
    {
        var count = await db.StockCounts.Include(c => c.Lines).FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Stock count", id);
        await storeAccess.EnsureCanAccessAsync(count.StoreId, ct);
        if (count.Status != StockCountStatus.Open) throw new BadRequestException($"Count is {count.Status}.");

        var errors = new Dictionary<string, string[]>();
        for (var i = 0; i < r.Entries.Count; i++)
        {
            var e = r.Entries[i];
            Guid? variantId = e.VariantId;
            decimal unitsPerScan = 1;
            if (variantId is null && !string.IsNullOrWhiteSpace(e.Code))
            {
                var code = e.Code.Trim();
                var hit = await db.ProductBarcodes.AsNoTracking().Where(b => b.Barcode == code).Select(b => new { b.VariantId, b.Quantity }).FirstOrDefaultAsync(ct);
                if (hit is not null) { variantId = hit.VariantId; unitsPerScan = hit.Quantity; }
                else variantId = await db.ProductVariants.Where(v => v.Sku == code.ToUpper()).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct);
            }
            if (variantId is null) { errors[$"entries[{i}]"] = ["Item not found."]; continue; }

            var line = count.Lines.FirstOrDefault(l => l.VariantId == variantId);
            if (line is null)
            {
                if (count.Type == StockCountType.Cycle) { errors[$"entries[{i}]"] = ["Item is not part of this cycle count."]; continue; }
                // Full count: an item found on the shelf that was not in the list is added with its current system quantity.
                var info = (await inventory.VariantInfoAsync([variantId.Value], ct))[variantId.Value];
                var system = await db.StockLevels.Where(l => l.StoreId == count.StoreId && l.VariantId == info.Id).Select(l => (decimal?)l.Quantity).FirstOrDefaultAsync(ct) ?? 0;
                line = new StockCountLine { CountId = count.Id, VariantId = info.Id, Sku = info.Sku, Name = info.Name, SystemQuantity = system, UnitCost = info.CostPrice };
                count.Lines.Add(line);
            }

            var qty = e.Quantity * unitsPerScan;
            line.CountedQuantity = r.Add ? (line.CountedQuantity ?? 0) + qty : qty;
            line.CountedAt = DateTime.UtcNow;
            line.CountedBy = me.UserId;
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<StockCountDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        var count = await db.StockCounts.Include(c => c.Lines).FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Stock count", id);
        await storeAccess.EnsureCanAccessAsync(count.StoreId, ct);
        if (count.Status is not (StockCountStatus.Open or StockCountStatus.Rejected)) throw new BadRequestException($"Count is {count.Status}.");
        if (count.Lines.All(l => l.CountedQuantity is null)) throw new BadRequestException("Nothing has been counted yet.");

        count.Status = StockCountStatus.Submitted;
        count.SubmittedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var counted = count.Lines.Where(l => l.CountedQuantity is not null).ToList();
        var varianceValue = Math.Round(counted.Sum(l => (l.CountedQuantity!.Value - l.SystemQuantity) * l.UnitCost), 2);
        var outcome = await workflows.TriggerAsync("StockCount", WorkflowTrigger.Submitted, count.Id, count.Number, new Dictionary<string, object?>
        {
            ["number"] = count.Number, ["storeId"] = count.StoreId.ToString(), ["type"] = count.Type.ToString(),
            ["itemCount"] = counted.Count, ["varianceValue"] = varianceValue, ["absVarianceValue"] = Math.Abs(varianceValue),
            ["itemsWithVariance"] = counted.Count(l => l.CountedQuantity != l.SystemQuantity)
        }, ct);

        if (!outcome.WaitingApproval && !outcome.Rejected && !outcome.Failed && await approvals.HasAsync("Inventory.Approve", ct))
            await PostAsync(id, me.UserId, ct);
        return await GetAsync(id, ct);
    }

    public async Task<StockCountDto> ApproveAsync(Guid id, CancellationToken ct)
    {
        if (await db.WorkflowInstances.AnyAsync(i => i.Entity == "StockCount" && i.RecordId == id && i.Status == WorkflowInstanceStatus.WaitingApproval, ct))
            throw new BadRequestException("This count is waiting in an approval workflow. Decide it from the approval inbox.");
        await PostAsync(id, me.UserId, ct);
        return await GetAsync(id, ct);
    }

    public async Task<StockCountDto> RejectAsync(Guid id, string? comment, CancellationToken ct)
    {
        await SetRejectedAsync(id, comment, ct);
        return await GetAsync(id, ct);
    }

    public async Task SetRejectedAsync(Guid id, string? comment, CancellationToken ct)
    {
        var count = await db.StockCounts.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Stock count", id);
        if (count.Status != StockCountStatus.Submitted) return;
        count.Status = StockCountStatus.Rejected;   // can be recounted and submitted again
        count.Notes = InventoryService.AppendNote(count.Notes, $"Rejected: {comment}");
        await db.SaveChangesAsync(ct);
    }

    public async Task<StockCountDto> CancelAsync(Guid id, CancellationToken ct)
    {
        var count = await db.StockCounts.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Stock count", id);
        if (count.Status is StockCountStatus.Posted or StockCountStatus.Cancelled) throw new BadRequestException($"Count is {count.Status}.");
        count.Status = StockCountStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Applies variances as stock movements.</summary>
    public async Task PostAsync(Guid id, Guid? approvedBy, CancellationToken ct)
    {
        var count = await db.StockCounts.Include(c => c.Lines).FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Stock count", id);
        if (count.Status == StockCountStatus.Posted) return;
        if (count.Status != StockCountStatus.Submitted) throw new BadRequestException($"Count is {count.Status}.");
        var batchTracked = await inventory.BatchTrackedAsync(count.Lines.Select(l => l.VariantId), ct);

        count.Status = StockCountStatus.Posted;
        count.PostedAt = DateTime.UtcNow;
        count.ApprovedBy = approvedBy;
        await atomic.RunInTransactionAsync(async () =>
        {
            foreach (var l in count.Lines.Where(l => l.CountedQuantity is not null && l.CountedQuantity != l.SystemQuantity))
            {
                var variance = l.CountedQuantity!.Value - l.SystemQuantity;
                await atomic.MoveStockAsync(count.TenantId, count.StoreId, l.VariantId, variance, StockMovementType.CountVariance, l.UnitCost,
                    nameof(StockCount), count.Id, count.Number, $"System {l.SystemQuantity:0.###}, counted {l.CountedQuantity:0.###}", ct);
                if (variance < 0 && batchTracked.Contains(l.VariantId)) await atomic.ConsumeFefoAsync(count.StoreId, l.VariantId, -variance, ct);
                if (variance > 0 && batchTracked.Contains(l.VariantId))
                    await atomic.AddToBatchAsync(count.TenantId, count.StoreId, l.VariantId, count.Number, null, variance, l.UnitCost, nameof(StockCount), count.Id, ct);
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    public async Task<StockCountDto> GetAsync(Guid id, CancellationToken ct)
    {
        var c = await db.StockCounts.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Stock count", id);
        await storeAccess.EnsureCanAccessAsync(c.StoreId, ct);

        // Blind count: counters do not see system quantities while counting; approvers always do.
        var hide = c.IsBlind && c.Status == StockCountStatus.Open && !await approvals.HasAsync("Inventory.Approve", ct);
        var canCost = await approvals.HasAsync(Perms.ProductsViewCost, ct);
        var lines = c.Lines.OrderBy(l => l.Name).Select(l =>
        {
            decimal? variance = l.CountedQuantity is decimal q ? q - l.SystemQuantity : null;
            return new CountLineDto(l.VariantId, l.Sku, l.Name, hide ? null : l.SystemQuantity, l.CountedQuantity,
                hide ? null : variance, hide || !canCost || variance is null ? null : Math.Round(variance.Value * l.UnitCost, 2));
        }).ToList();

        decimal? total = hide || !canCost ? null : lines.Sum(l => l.VarianceValue ?? 0);
        return new StockCountDto(c.Id, c.Number, c.StoreId, c.Type, c.Status, c.IsBlind, c.Notes, c.StartedByName, c.StartedAt,
            c.SubmittedAt, c.PostedAt, c.Lines.Count, c.Lines.Count(l => l.CountedQuantity is not null), total, lines);
    }

    public async Task<PagedResult<StockCountDto>> ListAsync(Guid? storeId, StockCountStatus? status, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.StockCounts.AsNoTracking().AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(c => allowed.Contains(c.StoreId));
        if (storeId is Guid s) q = q.Where(c => c.StoreId == s);
        if (status is StockCountStatus st) q = q.Where(c => c.Status == st);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(c => c.StartedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(c => new StockCountDto(c.Id, c.Number, c.StoreId, c.Type, c.Status, c.IsBlind, c.Notes, c.StartedByName, c.StartedAt,
                c.SubmittedAt, c.PostedAt, c.Lines.Count(), c.Lines.Count(l => l.CountedQuantity != null), null, new List<CountLineDto>()))
            .ToListAsync(ct);
        return new PagedResult<StockCountDto>(rows, page, pageSize, total);
    }
}
