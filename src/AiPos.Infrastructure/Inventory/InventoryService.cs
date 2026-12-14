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

/// <summary>Stock on hand, reorder levels, movements, batches, alerts, valuation, adjustments and transfers (INV-01..07).</summary>
public sealed class InventoryService(
    AppDbContext db,
    ICurrentUser me,
    IStoreAccess storeAccess,
    ApprovalService approvals,
    PosAtomic atomic,
    WorkflowEngine workflows)
{
    // ------------------------------------------------------------------ stock on hand
    public async Task<PagedResult<StockItemDto>> StockAsync(Guid? storeId, string? search, Guid? categoryId, bool lowOnly,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (storeId is Guid sid) await storeAccess.EnsureCanAccessAsync(sid, ct);
        var canCost = await approvals.HasAsync(Perms.ProductsViewCost, ct);

        var levels = db.StockLevels.AsQueryable();
        if (storeId is Guid s1) levels = levels.Where(l => l.StoreId == s1);
        else if (allowed is not null) levels = levels.Where(l => allowed.Contains(l.StoreId));

        var transfers = db.StockTransfers.Where(t => t.Status == TransferStatus.Dispatched);
        if (storeId is Guid s2) transfers = transfers.Where(t => t.ToStoreId == s2);

        var q = db.ProductVariants.AsNoTracking().Where(v => v.Product.TrackStock);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(v => v.Sku.Contains(s) || v.Product.Name.Contains(s) || v.Barcodes.Any(b => b.Barcode == s));
        }
        if (categoryId is Guid cid) q = q.Where(v => v.Product.CategoryId == cid);

        var rows = q.Select(v => new
        {
            v.Id, v.ProductId, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name,
            Category = v.Product.Category != null ? v.Product.Category.Name : null, Unit = v.Product.BaseUnit.Symbol, v.CostPrice,
            Quantity = levels.Where(l => l.VariantId == v.Id).Sum(l => (decimal?)l.Quantity) ?? 0,
            Reorder = levels.Where(l => l.VariantId == v.Id).Sum(l => (decimal?)l.ReorderLevel) ?? 0,
            ReorderQty = levels.Where(l => l.VariantId == v.Id).Sum(l => (decimal?)l.ReorderQuantity) ?? 0,
            InTransit = transfers.SelectMany(t => t.Lines).Where(l => l.VariantId == v.Id).Sum(l => (decimal?)(l.QuantityDispatched - l.QuantityReceived)) ?? 0
        });
        if (lowOnly) rows = rows.Where(r => r.Reorder > 0 && r.Quantity <= r.Reorder);

        var total = await rows.CountAsync(ct);
        var list = await rows.OrderBy(r => r.Name).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var items = list.Select(r => new StockItemDto(storeId ?? Guid.Empty, r.Id, r.ProductId, r.Sku, r.Name, r.Category, r.Unit,
            r.Quantity, r.InTransit, r.Reorder, r.ReorderQty, canCost ? r.CostPrice : null, canCost ? Math.Round(r.Quantity * r.CostPrice, 2) : null,
            r.Reorder > 0 && r.Quantity <= r.Reorder)).ToList();
        return new PagedResult<StockItemDto>(items, page, pageSize, total);
    }

    public async Task SetReorderLevelsAsync(List<ReorderLevelInput> items, CancellationToken ct)
    {
        var tenantId = me.TenantId!.Value;
        foreach (var storeId in items.Select(i => i.StoreId).Distinct()) await storeAccess.EnsureCanAccessAsync(storeId, ct);
        var variantIds = items.Select(i => i.VariantId).Distinct().ToList();
        if (await db.ProductVariants.CountAsync(v => variantIds.Contains(v.Id), ct) != variantIds.Count)
            throw new BadRequestException("One or more items do not exist.");
        await atomic.RunInTransactionAsync(async () =>
        {
            foreach (var i in items) await atomic.SetReorderAsync(tenantId, i.StoreId, i.VariantId, i.ReorderLevel, i.ReorderQuantity, ct);
            return true;
        }, ct);
    }

    public async Task<PagedResult<StockMovementDto>> MovementsAsync(Guid? storeId, Guid? variantId, StockMovementType? type,
        DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var q = db.StockMovements.AsNoTracking();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(m => allowed.Contains(m.StoreId));
        if (storeId is Guid s) q = q.Where(m => m.StoreId == s);
        if (variantId is Guid v) q = q.Where(m => m.VariantId == v);
        if (type is StockMovementType t) q = q.Where(m => m.Type == t);
        if (from is DateTime f) q = q.Where(m => m.Date >= f);
        if (to is DateTime tt) q = q.Where(m => m.Date <= tt);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(m => m.Date).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(m => new StockMovementDto(m.Id, m.Date, m.StoreId, m.VariantId,
                db.ProductVariants.Where(x => x.Id == m.VariantId).Select(x => x.Sku).FirstOrDefault(),
                m.Type, m.Quantity, m.BalanceAfter, m.UnitCost, m.ReferenceType, m.ReferenceId, m.ReferenceNumber, m.Notes))
            .ToListAsync(ct);
        return new PagedResult<StockMovementDto>(rows, page, pageSize, total);
    }

    // ------------------------------------------------------------------ batches (PRD-05)
    public async Task<IReadOnlyList<BatchDto>> BatchesAsync(Guid? storeId, Guid? variantId, int? expiringWithinDays, bool includeEmpty, CancellationToken ct)
    {
        var q = db.StockBatches.AsNoTracking().AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(b => allowed.Contains(b.StoreId));
        if (storeId is Guid s) q = q.Where(b => b.StoreId == s);
        if (variantId is Guid v) q = q.Where(b => b.VariantId == v);
        if (!includeEmpty) q = q.Where(b => b.Quantity > 0);
        if (expiringWithinDays is int days)
        {
            var limit = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(days));
            q = q.Where(b => b.ExpiryDate != null && b.ExpiryDate <= limit);
        }
        return await ProjectBatches(q.OrderBy(b => b.ExpiryDate == null).ThenBy(b => b.ExpiryDate).Take(2000), ct);
    }

    public async Task<BatchDto> WriteOffBatchAsync(Guid batchId, BatchWriteOffRequest r, CancellationToken ct)
    {
        var batch = await db.StockBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId, ct) ?? throw new NotFoundException("Batch", batchId);
        await storeAccess.EnsureCanAccessAsync(batch.StoreId, ct);
        var tenantId = me.TenantId!.Value;
        await atomic.RunInTransactionAsync(async () =>
        {
            if (!await atomic.ConsumeBatchAsync(batch.StoreId, batch.VariantId, batch.BatchNo, r.Quantity, ct))
                throw new BadRequestException($"Batch {batch.BatchNo} has only {batch.Quantity:0.###}.");
            await atomic.MoveStockAsync(tenantId, batch.StoreId, batch.VariantId, -r.Quantity, StockMovementType.Damage, batch.UnitCost,
                nameof(StockBatch), batch.Id, batch.BatchNo, r.Reason, ct);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await ProjectBatches(db.StockBatches.Where(b => b.Id == batchId), ct)).Single();
    }

    private async Task<List<BatchDto>> ProjectBatches(IQueryable<StockBatch> q, CancellationToken ct)
    {
        var rows = await q.Join(db.ProductVariants, b => b.VariantId, v => v.Id,
                (b, v) => new { b, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name })
            .ToListAsync(ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return rows.Select(x => new BatchDto(x.b.Id, x.b.StoreId, x.b.VariantId, x.Sku, x.Name, x.b.BatchNo, x.b.ExpiryDate,
            x.b.ExpiryDate is DateOnly e ? e.DayNumber - today.DayNumber : null,
            x.b.Quantity, x.b.UnitCost, x.b.ReceivedAt))
            .OrderBy(d => d.ExpiryDate is null).ThenBy(d => d.ExpiryDate).ThenBy(d => d.ReceivedAt).ToList();
    }

    // ------------------------------------------------------------------ alerts & valuation (INV-07)
    public async Task<InventoryAlertsDto> AlertsAsync(Guid? storeId, int expiryDays, CancellationToken ct)
    {
        var low = await StockAsync(storeId, null, null, lowOnly: true, 1, 500, ct);
        var negative = (await StockAsync(storeId, null, null, false, 1, 500, ct)).Items.Where(i => i.Quantity < 0).ToList();
        var batches = await BatchesAsync(storeId, null, expiryDays, false, ct);
        return new InventoryAlertsDto(low.Items, negative,
            batches.Where(b => b.DaysToExpiry >= 0).ToList(), batches.Where(b => b.DaysToExpiry < 0).ToList());
    }

    public async Task<ValuationDto> ValuationAsync(Guid? storeId, CancellationToken ct)
    {
        if (!await approvals.HasAsync(Perms.ProductsViewCost, ct)) throw new ForbiddenException("Stock value needs Products.ViewCost.");
        var levels = db.StockLevels.AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (storeId is Guid s) levels = levels.Where(l => l.StoreId == s);
        else if (allowed is not null) levels = levels.Where(l => allowed.Contains(l.StoreId));

        var rows = await levels.Where(l => l.Quantity > 0)
            .Join(db.ProductVariants, l => l.VariantId, v => v.Id, (l, v) => new
            {
                Category = v.Product.Category != null ? v.Product.Category.Name : "(none)", l.Quantity, Value = l.Quantity * v.CostPrice, v.Id
            })
            .GroupBy(x => x.Category)
            .Select(g => new ValuationRowDto(g.Key, g.Select(x => x.Id).Distinct().Count(), g.Sum(x => x.Quantity), g.Sum(x => x.Value)))
            .ToListAsync(ct);
        rows = rows.OrderByDescending(r => r.Value).ToList();
        return new ValuationDto(storeId, rows.Sum(r => r.Quantity), Math.Round(rows.Sum(r => r.Value), 2), rows);
    }

    // ------------------------------------------------------------------ adjustments
    public async Task<AdjustmentDto> CreateAdjustmentAsync(CreateAdjustmentRequest r, CancellationToken ct)
    {
        await storeAccess.EnsureCanAccessAsync(r.StoreId, ct);
        var store = await db.Stores.AsNoTracking().FirstAsync(s => s.Id == r.StoreId, ct);
        var variants = await VariantInfoAsync(r.Lines.Select(l => l.VariantId), ct);
        if (r.Lines.Any(l => l.Quantity == 0)) throw new BadRequestException("Quantities cannot be zero.");

        var adj = new StockAdjustment
        {
            StoreId = r.StoreId, Reason = r.Reason.Trim(), Notes = r.Notes, Status = AdjustmentStatus.Draft,
            RequestedBy = me.UserId!.Value, RequestedByName = me.UserName ?? "",
            Number = await atomic.NextNumberAsync(me.TenantId!.Value, r.StoreId, store.Code, DocumentType.Adjustment, ct)
        };
        foreach (var l in r.Lines)
        {
            var v = variants[l.VariantId];
            if (v.TrackBatches && l.Quantity > 0 && string.IsNullOrWhiteSpace(l.BatchNo))
                throw new BadRequestException($"{v.Sku} is batch-tracked: give a batch number for stock added.");
            adj.Lines.Add(new StockAdjustmentLine
            {
                AdjustmentId = adj.Id, VariantId = v.Id, Sku = v.Sku, Name = v.Name, Quantity = l.Quantity,
                UnitCost = l.UnitCost ?? v.CostPrice, BatchNo = l.BatchNo?.Trim(), ExpiryDate = l.ExpiryDate
            });
        }
        adj.ValueChange = Math.Round(adj.Lines.Sum(l => l.Quantity * l.UnitCost), 2);
        db.StockAdjustments.Add(adj);
        await db.SaveChangesAsync(ct);

        return r.Submit ? await SubmitAdjustmentAsync(adj.Id, ct) : await GetAdjustmentAsync(adj.Id, ct);
    }

    /// <summary>Sends for approval: a matching workflow decides; otherwise users with Inventory.Approve post at once.</summary>
    public async Task<AdjustmentDto> SubmitAdjustmentAsync(Guid id, CancellationToken ct)
    {
        var adj = await db.StockAdjustments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Adjustment", id);
        if (adj.Status is not (AdjustmentStatus.Draft or AdjustmentStatus.Rejected)) throw new BadRequestException($"Adjustment is {adj.Status}.");
        var storeName = await db.Stores.Where(s => s.Id == adj.StoreId).Select(s => s.Name).FirstAsync(ct);

        adj.Status = AdjustmentStatus.PendingApproval;
        await db.SaveChangesAsync(ct);

        var outcome = await workflows.TriggerAsync("StockAdjustment", WorkflowTrigger.Submitted, adj.Id, adj.Number, new Dictionary<string, object?>
        {
            ["number"] = adj.Number, ["storeId"] = adj.StoreId.ToString(), ["storeName"] = storeName, ["reason"] = adj.Reason,
            ["valueChange"] = adj.ValueChange, ["lineCount"] = await db.StockAdjustmentLines.CountAsync(l => l.AdjustmentId == id, ct)
        }, ct);

        if (outcome.Rejected || outcome.Failed) return await GetAdjustmentAsync(id, ct);
        if (!outcome.WaitingApproval && await approvals.HasAsync("Inventory.Approve", ct))
            await PostAdjustmentAsync(id, me.UserId, ct);
        return await GetAdjustmentAsync(id, ct);
    }

    public async Task<AdjustmentDto> ApproveAdjustmentAsync(Guid id, CancellationToken ct)
    {
        await EnsureNoOpenWorkflowAsync("StockAdjustment", id, ct);
        await PostAdjustmentAsync(id, me.UserId, ct);
        return await GetAdjustmentAsync(id, ct);
    }

    public async Task<AdjustmentDto> RejectAdjustmentAsync(Guid id, string? comment, CancellationToken ct)
    {
        var adj = await db.StockAdjustments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Adjustment", id);
        if (adj.Status != AdjustmentStatus.PendingApproval) throw new BadRequestException($"Adjustment is {adj.Status}.");
        adj.Status = AdjustmentStatus.Rejected;
        adj.Notes = AppendNote(adj.Notes, $"Rejected: {comment}");
        await db.SaveChangesAsync(ct);
        return await GetAdjustmentAsync(id, ct);
    }

    /// <summary>Moves the stock. Called directly, after a manual approval, or by the workflow when approved.</summary>
    public async Task PostAdjustmentAsync(Guid id, Guid? approvedBy, CancellationToken ct)
    {
        var adj = await db.StockAdjustments.Include(a => a.Lines).FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Adjustment", id);
        if (adj.Status == AdjustmentStatus.Posted) return;
        if (adj.Status != AdjustmentStatus.PendingApproval) throw new BadRequestException($"Adjustment is {adj.Status}.");
        var batchTracked = await BatchTrackedAsync(adj.Lines.Select(l => l.VariantId), ct);

        adj.Status = AdjustmentStatus.Posted;
        adj.PostedAt = DateTime.UtcNow;
        adj.ApprovedBy = approvedBy;
        await atomic.RunInTransactionAsync(async () =>
        {
            foreach (var l in adj.Lines)
            {
                await atomic.MoveStockAsync(adj.TenantId, adj.StoreId, l.VariantId, l.Quantity, StockMovementType.Adjustment, l.UnitCost,
                    nameof(StockAdjustment), adj.Id, adj.Number, adj.Reason, ct);
                if (l.Quantity > 0 && l.BatchNo is not null)
                    await atomic.AddToBatchAsync(adj.TenantId, adj.StoreId, l.VariantId, l.BatchNo, l.ExpiryDate, l.Quantity, l.UnitCost, nameof(StockAdjustment), adj.Id, ct);
                else if (l.Quantity < 0 && l.BatchNo is not null)
                {
                    if (!await atomic.ConsumeBatchAsync(adj.StoreId, l.VariantId, l.BatchNo, -l.Quantity, ct))
                        throw new BadRequestException($"Batch {l.BatchNo} of {l.Sku} does not have {-l.Quantity:0.###}.");
                }
                else if (l.Quantity < 0 && batchTracked.Contains(l.VariantId))
                    await atomic.ConsumeFefoAsync(adj.StoreId, l.VariantId, -l.Quantity, ct);
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    public async Task<AdjustmentDto> GetAdjustmentAsync(Guid id, CancellationToken ct)
    {
        var a = await db.StockAdjustments.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Adjustment", id);
        return new AdjustmentDto(a.Id, a.Number, a.StoreId, a.Status, a.Reason, a.Notes, a.RequestedByName, a.ValueChange, a.CreatedAt, a.PostedAt,
            a.Lines.Select(l => new AdjustmentLineDto(l.VariantId, l.Sku, l.Name, l.Quantity, l.UnitCost, l.BatchNo, l.ExpiryDate)).ToList());
    }

    public async Task<PagedResult<AdjustmentDto>> AdjustmentsAsync(Guid? storeId, AdjustmentStatus? status, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.StockAdjustments.AsNoTracking().Include(x => x.Lines).AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(a => allowed.Contains(a.StoreId));
        if (storeId is Guid s) q = q.Where(a => a.StoreId == s);
        if (status is AdjustmentStatus st) q = q.Where(a => a.Status == st);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(a => a.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<AdjustmentDto>(rows.Select(a => new AdjustmentDto(a.Id, a.Number, a.StoreId, a.Status, a.Reason, a.Notes, a.RequestedByName,
            a.ValueChange, a.CreatedAt, a.PostedAt, a.Lines.Select(l => new AdjustmentLineDto(l.VariantId, l.Sku, l.Name, l.Quantity, l.UnitCost, l.BatchNo, l.ExpiryDate)).ToList())).ToList(),
            page, pageSize, total);
    }

    public async Task RejectFromWorkflowAsync(Guid id, string? comment, CancellationToken ct)
    {
        var adj = await db.StockAdjustments.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (adj is null || adj.Status != AdjustmentStatus.PendingApproval) return;
        adj.Status = AdjustmentStatus.Rejected;
        adj.Notes = AppendNote(adj.Notes, $"Rejected in workflow: {comment}");
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ transfers (INV-03)
    public async Task<TransferDto> CreateTransferAsync(CreateTransferRequest r, CancellationToken ct)
    {
        if (r.FromStoreId == r.ToStoreId) throw new BadRequestException("Choose two different stores.");
        var stores = await db.Stores.AsNoTracking().Where(s => s.Id == r.FromStoreId || s.Id == r.ToStoreId).ToListAsync(ct);
        if (stores.Count != 2) throw new BadRequestException("Store not found.");
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null && !allowed.Contains(r.FromStoreId) && !allowed.Contains(r.ToStoreId))
            throw new ForbiddenException("You need access to one of the two stores.");

        var variants = await VariantInfoAsync(r.Lines.Select(l => l.VariantId), ct);
        var from = stores.First(s => s.Id == r.FromStoreId);
        var t = new StockTransfer
        {
            FromStoreId = r.FromStoreId, ToStoreId = r.ToStoreId, Status = TransferStatus.Requested, Notes = r.Notes,
            RequestedBy = me.UserId!.Value, RequestedByName = me.UserName ?? "",
            Number = await atomic.NextNumberAsync(me.TenantId!.Value, from.Id, from.Code, DocumentType.Transfer, ct)
        };
        foreach (var l in r.Lines.GroupBy(x => x.VariantId))
        {
            var v = variants[l.Key];
            t.Lines.Add(new StockTransferLine { TransferId = t.Id, VariantId = v.Id, Sku = v.Sku, Name = v.Name, QuantityRequested = l.Sum(x => x.Quantity), UnitCost = v.CostPrice });
        }
        db.StockTransfers.Add(t);
        await db.SaveChangesAsync(ct);

        await workflows.TriggerSafelyAsync("StockTransfer", WorkflowTrigger.Created, t.Id, t.Number, new Dictionary<string, object?>
        {
            ["number"] = t.Number, ["fromStoreName"] = from.Name, ["toStoreName"] = stores.First(s => s.Id == r.ToStoreId).Name,
            ["lineCount"] = t.Lines.Count, ["userName"] = me.UserName
        }, ct);
        return await GetTransferAsync(t.Id, ct);
    }

    public async Task<TransferDto> DispatchTransferAsync(Guid id, TransferQuantitiesRequest r, CancellationToken ct)
    {
        var t = await db.StockTransfers.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Transfer", id);
        await storeAccess.EnsureCanAccessAsync(t.FromStoreId, ct);
        if (t.Status != TransferStatus.Requested) throw new BadRequestException($"Transfer is {t.Status}.");
        var batchTracked = await BatchTrackedAsync(t.Lines.Select(l => l.VariantId), ct);
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(x => x.Id == t.TenantId, ct);

        foreach (var l in t.Lines)
            l.QuantityDispatched = r.Lines?.FirstOrDefault(x => x.VariantId == l.VariantId)?.Quantity ?? l.QuantityRequested;
        t.Status = TransferStatus.Dispatched;
        t.DispatchedAt = DateTime.UtcNow;
        t.DispatchedBy = me.UserId;
        t.Notes = AppendNote(t.Notes, r.Notes);

        await atomic.RunInTransactionAsync(async () =>
        {
            foreach (var l in t.Lines.Where(l => l.QuantityDispatched > 0))
            {
                var after = await atomic.MoveStockAsync(t.TenantId, t.FromStoreId, l.VariantId, -l.QuantityDispatched, StockMovementType.TransferOut,
                    l.UnitCost, nameof(StockTransfer), t.Id, t.Number, null, ct);
                if (after < 0 && !tenant.AllowNegativeStock) throw new BadRequestException($"Not enough {l.Sku} to send ({after + l.QuantityDispatched:0.###} on hand).");
                if (batchTracked.Contains(l.VariantId)) await atomic.ConsumeFefoAsync(t.FromStoreId, l.VariantId, l.QuantityDispatched, ct);
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetTransferAsync(id, ct);
    }

    public async Task<TransferDto> ReceiveTransferAsync(Guid id, TransferQuantitiesRequest r, CancellationToken ct)
    {
        var t = await db.StockTransfers.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Transfer", id);
        await storeAccess.EnsureCanAccessAsync(t.ToStoreId, ct);
        if (t.Status != TransferStatus.Dispatched) throw new BadRequestException($"Transfer is {t.Status}.");
        var batchTracked = await BatchTrackedAsync(t.Lines.Select(l => l.VariantId), ct);

        var shortages = new List<string>();
        foreach (var l in t.Lines)
        {
            l.QuantityReceived = r.Lines?.FirstOrDefault(x => x.VariantId == l.VariantId)?.Quantity ?? l.QuantityDispatched;
            if (l.QuantityReceived != l.QuantityDispatched) shortages.Add($"{l.Sku}: sent {l.QuantityDispatched:0.###}, received {l.QuantityReceived:0.###}");
        }
        t.Status = TransferStatus.Received;
        t.ReceivedAt = DateTime.UtcNow;
        t.ReceivedBy = me.UserId;
        t.Notes = AppendNote(t.Notes, r.Notes);
        if (shortages.Count > 0) t.Notes = AppendNote(t.Notes, "Differences: " + string.Join("; ", shortages));

        await atomic.RunInTransactionAsync(async () =>
        {
            foreach (var l in t.Lines.Where(l => l.QuantityReceived > 0))
            {
                await atomic.MoveStockAsync(t.TenantId, t.ToStoreId, l.VariantId, l.QuantityReceived, StockMovementType.TransferIn,
                    l.UnitCost, nameof(StockTransfer), t.Id, t.Number, null, ct);
                if (batchTracked.Contains(l.VariantId))
                    await atomic.AddToBatchAsync(t.TenantId, t.ToStoreId, l.VariantId, t.Number, null, l.QuantityReceived, l.UnitCost, nameof(StockTransfer), t.Id, ct);
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetTransferAsync(id, ct);
    }

    public async Task<TransferDto> CancelTransferAsync(Guid id, CancellationToken ct)
    {
        var t = await db.StockTransfers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Transfer", id);
        if (t.Status != TransferStatus.Requested) throw new BadRequestException("Only requested (not yet sent) transfers can be cancelled.");
        t.Status = TransferStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        return await GetTransferAsync(id, ct);
    }

    public async Task<TransferDto> GetTransferAsync(Guid id, CancellationToken ct)
    {
        var t = await db.StockTransfers.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Transfer", id);
        var names = await db.Stores.AsNoTracking().Where(s => s.Id == t.FromStoreId || s.Id == t.ToStoreId).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return ToDto(t, names);
    }

    public async Task<PagedResult<TransferDto>> TransfersAsync(Guid? storeId, TransferStatus? status, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.StockTransfers.AsNoTracking().Include(x => x.Lines).AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(t => allowed.Contains(t.FromStoreId) || allowed.Contains(t.ToStoreId));
        if (storeId is Guid s) q = q.Where(t => t.FromStoreId == s || t.ToStoreId == s);
        if (status is TransferStatus st) q = q.Where(t => t.Status == st);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(t => t.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var names = await db.Stores.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return new PagedResult<TransferDto>(rows.Select(t => ToDto(t, names)).ToList(), page, pageSize, total);
    }

    // ------------------------------------------------------------------ helpers
    public sealed record VariantInfo(Guid Id, Guid ProductId, string Sku, string Name, decimal CostPrice, decimal TaxRate, bool TrackBatches, bool TrackStock);

    public async Task<Dictionary<Guid, VariantInfo>> VariantInfoAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        var rows = await db.ProductVariants.AsNoTracking().Where(v => list.Contains(v.Id))
            .Select(v => new VariantInfo(v.Id, v.ProductId, v.Sku, v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name, v.CostPrice,
                v.Product.TaxGroup == null ? 0 : v.Product.TaxGroup.RatePercent, v.Product.TrackBatches, v.Product.TrackStock))
            .ToDictionaryAsync(v => v.Id, ct);
        var missing = list.FirstOrDefault(i => !rows.ContainsKey(i));
        if (missing != Guid.Empty) throw new NotFoundException("Product variant", missing);
        return rows;
    }

    public async Task<HashSet<Guid>> BatchTrackedAsync(IEnumerable<Guid> variantIds, CancellationToken ct)
    {
        var ids = variantIds.Distinct().ToList();
        return (await db.ProductVariants.Where(v => ids.Contains(v.Id) && v.Product.TrackBatches).Select(v => v.Id).ToListAsync(ct)).ToHashSet();
    }

    private async Task EnsureNoOpenWorkflowAsync(string entity, Guid recordId, CancellationToken ct)
    {
        if (await db.WorkflowInstances.AnyAsync(i => i.Entity == entity && i.RecordId == recordId && i.Status == WorkflowInstanceStatus.WaitingApproval, ct))
            throw new BadRequestException("This document is waiting in an approval workflow. Decide it from the approval inbox.");
    }

    internal static string? AppendNote(string? notes, string? extra)
        => string.IsNullOrWhiteSpace(extra) ? notes : string.IsNullOrWhiteSpace(notes) ? extra : notes + "\n" + extra;

    private static TransferDto ToDto(StockTransfer t, IReadOnlyDictionary<Guid, string> names) => new(
        t.Id, t.Number, t.FromStoreId, names.GetValueOrDefault(t.FromStoreId) ?? "", t.ToStoreId, names.GetValueOrDefault(t.ToStoreId) ?? "",
        t.Status, t.Notes, t.RequestedByName, t.CreatedAt, t.DispatchedAt, t.ReceivedAt,
        t.Lines.Select(l => new TransferLineDto(l.VariantId, l.Sku, l.Name, l.QuantityRequested, l.QuantityDispatched, l.QuantityReceived, l.UnitCost)).ToList());
}
