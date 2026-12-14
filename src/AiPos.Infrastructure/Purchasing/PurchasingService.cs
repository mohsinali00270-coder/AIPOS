using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Inventory;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Pos;
using AiPos.Infrastructure.Workflows;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Purchasing;

/// <summary>Suppliers, purchase orders, goods receipts and purchase returns (PUR-01..06).</summary>
public sealed class PurchasingService(
    AppDbContext db,
    ICurrentUser me,
    IStoreAccess storeAccess,
    ICustomFieldService fields,
    ApprovalService approvals,
    PosAtomic atomic,
    WorkflowEngine workflows,
    InventoryService inventory)
{
    // ================================================================== suppliers
    public async Task<PagedResult<SupplierDto>> SuppliersAsync(string? search, bool? withBalance, bool? isActive, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.Suppliers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(s => s.Name.Contains(search) || (s.Code != null && s.Code == search) || (s.Phone != null && s.Phone.Contains(search)));
        if (withBalance == true) q = q.Where(s => s.Balance > 0);
        if (isActive is bool a) q = q.Where(s => s.IsActive == a);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(s => s.Name).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var reader = await fields.GetReaderAsync(CustomFieldEntity.Supplier, ct);
        return new PagedResult<SupplierDto>(rows.Select(s => ToDto(s, reader)).ToList(), page, pageSize, total);
    }

    public async Task<SupplierDto> SupplierAsync(Guid id, CancellationToken ct)
        => ToDto(await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Supplier", id),
            await fields.GetReaderAsync(CustomFieldEntity.Supplier, ct));

    public async Task<SupplierDto> SaveSupplierAsync(Guid? id, SaveSupplierRequest r, CancellationToken ct)
    {
        var s = id is Guid sid ? await db.Suppliers.FirstOrDefaultAsync(x => x.Id == sid, ct) ?? throw new NotFoundException("Supplier", sid) : new Supplier();
        var code = string.IsNullOrWhiteSpace(r.Code) ? null : r.Code.Trim().ToUpperInvariant();
        if (code is not null && await db.Suppliers.AnyAsync(x => x.Code == code && x.Id != s.Id, ct)) throw new ConflictException($"Supplier code {code} already exists.");

        s.Code = code;
        s.Name = r.Name.Trim();
        s.ContactPerson = r.ContactPerson;
        s.Phone = r.Phone is null ? null : CustomerService.NormalizePhone(r.Phone);
        s.Email = r.Email;
        s.Address = r.Address;
        s.City = r.City;
        s.TaxNumber = r.TaxNumber;
        s.PaymentTermsDays = r.PaymentTermsDays;
        s.LeadTimeDays = r.LeadTimeDays;
        s.IsActive = r.IsActive;
        s.Notes = r.Notes;
        s.CustomFields = await fields.ValidateAndMergeAsync(CustomFieldEntity.Supplier, s.Id, id is null, r.CustomFields, s.CustomFields,
            new Dictionary<string, object?> { ["name"] = s.Name, ["city"] = s.City, ["isActive"] = s.IsActive }, ct: ct);
        if (id is null) db.Suppliers.Add(s);
        await db.SaveChangesAsync(ct);
        return await SupplierAsync(s.Id, ct);
    }

    public async Task DeleteSupplierAsync(Guid id, CancellationToken ct)
    {
        var s = await db.Suppliers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Supplier", id);
        if (s.Balance != 0) throw new BadRequestException("Settle the supplier balance first.");
        if (await db.PurchaseOrders.AnyAsync(p => p.SupplierId == id && p.Status != PurchaseOrderStatus.Closed && p.Status != PurchaseOrderStatus.Cancelled, ct))
            throw new BadRequestException("The supplier has open purchase orders.");
        db.Suppliers.Remove(s);
        await db.SaveChangesAsync(ct);
    }

    public async Task<PagedResult<SupplierLedgerDto>> SupplierLedgerAsync(Guid id, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var q = db.SupplierLedger.AsNoTracking().Where(l => l.SupplierId == id);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(l => l.Date).ThenByDescending(l => l.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(l => new SupplierLedgerDto(l.Id, l.Date, l.Type, l.Debit, l.Credit, l.BalanceAfter, l.ReferenceType, l.ReferenceId, l.ReferenceNumber, l.PaymentMethod, l.Notes, l.DueDate))
            .ToListAsync(ct);
        return new PagedResult<SupplierLedgerDto>(rows, page, pageSize, total);
    }

    public async Task<SupplierLedgerDto> PaySupplierAsync(Guid id, SupplierPaymentRequest r, CancellationToken ct)
    {
        if (r.Method is PaymentMethod.OnCredit or PaymentMethod.Loyalty or PaymentMethod.StoreCredit) throw new BadRequestException($"{r.Method} cannot pay a supplier.");
        var s = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Supplier", id);
        SupplierLedgerEntry entry = null!;
        await atomic.RunInTransactionAsync(async () =>
        {
            var balance = await atomic.AdjustSupplierBalanceAsync(s.Id, -r.Amount, ct);
            entry = new SupplierLedgerEntry
            {
                TenantId = s.TenantId, SupplierId = s.Id, Date = DateTime.UtcNow, Type = SupplierLedgerType.Payment, Debit = r.Amount,
                BalanceAfter = balance, PaymentMethod = r.Method, ReferenceNumber = r.Reference, Notes = r.Notes
            };
            db.SupplierLedger.Add(entry);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return new SupplierLedgerDto(entry.Id, entry.Date, entry.Type, entry.Debit, entry.Credit, entry.BalanceAfter, null, null, entry.ReferenceNumber, entry.PaymentMethod, entry.Notes, null);
    }

    // ================================================================== purchase orders
    public async Task<PurchaseOrderDto> CreatePoAsync(SavePurchaseOrderRequest r, PurchaseOrderSource source, CancellationToken ct)
    {
        var (supplier, store) = await CheckSupplierStoreAsync(r.SupplierId, r.StoreId, ct);
        var po = new PurchaseOrder
        {
            SupplierId = supplier.Id, StoreId = store.Id, Status = PurchaseOrderStatus.Draft, Source = source, OrderDate = DateTime.UtcNow,
            ExpectedDate = r.ExpectedDate ?? DateTime.UtcNow.AddDays(supplier.LeadTimeDays), Notes = r.Notes, CreatedByName = me.UserName ?? "system",
            Number = await atomic.NextNumberAsync(store.TenantId, store.Id, store.Code, DocumentType.PurchaseOrder, ct)
        };
        await SetPoLinesAsync(po, r.Lines, ct);
        db.PurchaseOrders.Add(po);
        await db.SaveChangesAsync(ct);
        return await PoAsync(po.Id, ct);
    }

    public async Task<PurchaseOrderDto> UpdatePoAsync(Guid id, SavePurchaseOrderRequest r, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purchase order", id);
        if (po.Status is not (PurchaseOrderStatus.Draft or PurchaseOrderStatus.Rejected)) throw new BadRequestException("Only draft or rejected orders can be edited.");
        await CheckSupplierStoreAsync(r.SupplierId, r.StoreId, ct);
        po.SupplierId = r.SupplierId;
        po.StoreId = r.StoreId;
        po.ExpectedDate = r.ExpectedDate;
        po.Notes = r.Notes;
        po.Status = PurchaseOrderStatus.Draft;
        db.PurchaseOrderLines.RemoveRange(po.Lines.ToList());
        po.Lines.Clear();
        await SetPoLinesAsync(po, r.Lines, ct);
        await db.SaveChangesAsync(ct);
        return await PoAsync(id, ct);
    }

    /// <summary>Sends for approval: a matching workflow decides; otherwise users with Purchasing.Approve approve at once.</summary>
    public async Task<PurchaseOrderDto> SubmitPoAsync(Guid id, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.Include(p => p.Supplier).Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purchase order", id);
        if (po.Status is not (PurchaseOrderStatus.Draft or PurchaseOrderStatus.Rejected)) throw new BadRequestException($"Order is {po.Status}.");
        if (po.Lines.Count == 0) throw new BadRequestException("Add at least one item.");
        po.Status = PurchaseOrderStatus.PendingApproval;
        po.RejectReason = null;
        await db.SaveChangesAsync(ct);

        var outcome = await workflows.TriggerAsync("PurchaseOrder", WorkflowTrigger.Submitted, po.Id, po.Number, PoContext(po), ct);
        if (!outcome.WaitingApproval && !outcome.Rejected && !outcome.Failed && await approvals.HasAsync("Purchasing.Approve", ct))
            await MarkApprovedAsync(id, me.UserId, ct);
        return await PoAsync(id, ct);
    }

    public async Task<PurchaseOrderDto> ApprovePoAsync(Guid id, CancellationToken ct)
    {
        if (await db.WorkflowInstances.AnyAsync(i => i.Entity == "PurchaseOrder" && i.RecordId == id && i.Status == WorkflowInstanceStatus.WaitingApproval, ct))
            throw new BadRequestException("This order is waiting in an approval workflow. Decide it from the approval inbox.");
        await MarkApprovedAsync(id, me.UserId, ct);
        return await PoAsync(id, ct);
    }

    public async Task MarkApprovedAsync(Guid id, Guid? approvedBy, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purchase order", id);
        if (po.Status != PurchaseOrderStatus.PendingApproval) return;
        po.Status = PurchaseOrderStatus.Approved;
        po.ApprovedBy = approvedBy;
        po.ApprovedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<PurchaseOrderDto> RejectPoAsync(Guid id, string? reason, CancellationToken ct)
    {
        await MarkRejectedAsync(id, reason, ct);
        return await PoAsync(id, ct);
    }

    public async Task MarkRejectedAsync(Guid id, string? reason, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purchase order", id);
        if (po.Status != PurchaseOrderStatus.PendingApproval) return;
        po.Status = PurchaseOrderStatus.Rejected;
        po.RejectReason = reason;
        await db.SaveChangesAsync(ct);
    }

    public async Task<PurchaseOrderDto> SetPoStatusAsync(Guid id, PurchaseOrderStatus target, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purchase order", id);
        var allowed = (po.Status, target) switch
        {
            (PurchaseOrderStatus.Approved, PurchaseOrderStatus.Sent) => true,
            (PurchaseOrderStatus.Draft or PurchaseOrderStatus.PendingApproval or PurchaseOrderStatus.Approved or PurchaseOrderStatus.Sent or PurchaseOrderStatus.Rejected,
                PurchaseOrderStatus.Cancelled) => true,
            (PurchaseOrderStatus.PartiallyReceived or PurchaseOrderStatus.Received, PurchaseOrderStatus.Closed) => true,
            _ => false
        };
        if (!allowed) throw new BadRequestException($"An order that is {po.Status} cannot become {target}.");
        po.Status = target;
        if (target == PurchaseOrderStatus.Sent) po.SentAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return await PoAsync(id, ct);
    }

    public async Task<PurchaseOrderDto> PoAsync(Guid id, CancellationToken ct)
    {
        var p = await db.PurchaseOrders.AsNoTracking().Include(x => x.Supplier).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("Purchase order", id);
        return new PurchaseOrderDto(p.Id, p.Number, p.SupplierId, p.Supplier.Name, p.StoreId, p.Status, p.Source, p.OrderDate, p.ExpectedDate, p.Notes,
            p.Subtotal, p.TaxTotal, p.Total, p.CreatedByName, p.ApprovedAt, p.SentAt, p.RejectReason,
            p.Lines.OrderBy(l => l.Name).Select(l => new PoLineDto(l.Id, l.VariantId, l.Sku, l.Name, l.Quantity, l.UnitCost, l.TaxRate, l.LineTotal,
                l.ReceivedQuantity, Math.Max(0, l.Quantity - l.ReceivedQuantity))).ToList());
    }

    public async Task<PagedResult<PurchaseOrderListItemDto>> PosAsync(Guid? supplierId, Guid? storeId, PurchaseOrderStatus? status, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.PurchaseOrders.AsNoTracking().AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(p => allowed.Contains(p.StoreId));
        if (supplierId is Guid s) q = q.Where(p => p.SupplierId == s);
        if (storeId is Guid st) q = q.Where(p => p.StoreId == st);
        if (status is PurchaseOrderStatus ps) q = q.Where(p => p.Status == ps);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(p => p.OrderDate).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new PurchaseOrderListItemDto(p.Id, p.Number, p.Supplier.Name, p.StoreId, p.Status, p.Source, p.OrderDate, p.ExpectedDate, p.Total, p.Lines.Count()))
            .ToListAsync(ct);
        return new PagedResult<PurchaseOrderListItemDto>(rows, page, pageSize, total);
    }

    /// <summary>Workflow step "createPurchaseDraft": adds a low-stock item to the open low-stock draft PO of its supplier (PUR-06).</summary>
    public async Task<string> AddLowStockToDraftAsync(IReadOnlyDictionary<string, object?> ctx, Guid? supplierId, CancellationToken ct)
    {
        if (!Guid.TryParse(ctx.GetValueOrDefault("variantId")?.ToString(), out var variantId) || !Guid.TryParse(ctx.GetValueOrDefault("storeId")?.ToString(), out var storeId))
            return "No item in context; nothing added.";

        // Default supplier: the one who last delivered this item.
        supplierId ??= await db.GoodsReceiptLines.Where(l => l.VariantId == variantId)
            .Join(db.GoodsReceipts, l => l.ReceiptId, g => g.Id, (l, g) => new { g.SupplierId, g.ReceivedAt })
            .OrderByDescending(x => x.ReceivedAt).Select(x => (Guid?)x.SupplierId).FirstOrDefaultAsync(ct);
        if (supplierId is null) return "No supplier has delivered this item yet; set a supplier on the workflow step.";

        var level = await db.StockLevels.AsNoTracking().FirstOrDefaultAsync(l => l.StoreId == storeId && l.VariantId == variantId, ct);
        var qty = level is { ReorderQuantity: > 0 } ? level.ReorderQuantity : Math.Max(1, (level?.ReorderLevel ?? 0) * 2 - (level?.Quantity ?? 0));

        var draft = await db.PurchaseOrders.Include(p => p.Lines)
            .FirstOrDefaultAsync(p => p.SupplierId == supplierId && p.StoreId == storeId && p.Status == PurchaseOrderStatus.Draft && p.Source == PurchaseOrderSource.LowStock, ct);
        if (draft is null)
        {
            var created = await CreatePoAsync(new SavePurchaseOrderRequest(supplierId.Value, storeId, null, "Created automatically for low stock.",
                [new PoLineInput(variantId, qty, null)]), PurchaseOrderSource.LowStock, ct);
            return $"Created draft {created.Number} with {qty:0.###} units.";
        }
        if (draft.Lines.Any(l => l.VariantId == variantId)) return $"Already on draft {draft.Number}.";

        var info = (await inventory.VariantInfoAsync([variantId], ct))[variantId];
        draft.Lines.Add(NewPoLine(draft.Id, info, qty, info.CostPrice));
        Recalculate(draft);
        await db.SaveChangesAsync(ct);
        return $"Added {qty:0.###} units to draft {draft.Number}.";
    }

    // ================================================================== goods receipts (PUR-03)
    public async Task<GoodsReceiptDto> ReceiveAsync(CreateGoodsReceiptRequest r, CancellationToken ct)
    {
        var (supplier, store) = await CheckSupplierStoreAsync(r.SupplierId, r.StoreId, ct);
        var variants = await inventory.VariantInfoAsync(r.Lines.Select(l => l.VariantId), ct);
        var warnings = new List<string>();

        PurchaseOrder? po = null;
        if (r.PurchaseOrderId is Guid poId)
        {
            po = await db.PurchaseOrders.Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == poId, ct) ?? throw new NotFoundException("Purchase order", poId);
            if (po.SupplierId != supplier.Id || po.StoreId != store.Id) throw new BadRequestException("The order is for a different supplier or store.");
            if (po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Sent or PurchaseOrderStatus.PartiallyReceived))
                throw new BadRequestException($"Goods cannot be received against an order that is {po.Status}.");
        }

        var grn = new GoodsReceipt
        {
            SupplierId = supplier.Id, StoreId = store.Id, PurchaseOrderId = po?.Id, SupplierInvoiceNo = r.SupplierInvoiceNo?.Trim(), Notes = r.Notes,
            ReceivedAt = DateTime.UtcNow, ReceivedByName = me.UserName ?? "", DueDate = DateTime.UtcNow.AddDays(supplier.PaymentTermsDays)
        };

        var poReceipts = new Dictionary<Guid, decimal>();
        foreach (var l in r.Lines)
        {
            var v = variants[l.VariantId];
            if (v.TrackBatches && string.IsNullOrWhiteSpace(l.BatchNo)) throw new BadRequestException($"{v.Sku} is batch-tracked: enter its batch number.");

            PurchaseOrderLine? poLine = null;
            if (po is not null)
            {
                poLine = l.PurchaseOrderLineId is Guid pl ? po.Lines.FirstOrDefault(x => x.Id == pl) : po.Lines.FirstOrDefault(x => x.VariantId == v.Id);
                if (poLine is null) warnings.Add($"{v.Sku} is not on order {po.Number}.");
                else
                {
                    var remaining = poLine.Quantity - poLine.ReceivedQuantity - poReceipts.GetValueOrDefault(poLine.Id);
                    if (l.Quantity > remaining) warnings.Add($"{v.Sku}: received {l.Quantity:0.###}, only {Math.Max(0, remaining):0.###} left on the order.");
                    if (l.UnitCost != poLine.UnitCost) warnings.Add($"{v.Sku}: cost {l.UnitCost:N2} differs from order cost {poLine.UnitCost:N2}.");
                    poReceipts[poLine.Id] = poReceipts.GetValueOrDefault(poLine.Id) + l.Quantity;
                }
            }
            else if (l.UnitCost != v.CostPrice && v.CostPrice > 0)
            {
                var change = (l.UnitCost - v.CostPrice) / v.CostPrice * 100;
                if (Math.Abs(change) >= 5) warnings.Add($"{v.Sku}: cost {l.UnitCost:N2} is {change:+0;-0}% vs current {v.CostPrice:N2}.");
            }

            var net = Math.Round(l.Quantity * l.UnitCost, 2);
            grn.Lines.Add(new GoodsReceiptLine
            {
                ReceiptId = grn.Id, PurchaseOrderLineId = poLine?.Id, VariantId = v.Id, Sku = v.Sku, Name = v.Name, Quantity = l.Quantity,
                UnitCost = l.UnitCost, OrderedUnitCost = poLine?.UnitCost, TaxRate = v.TaxRate, LineTotal = net,
                BatchNo = l.BatchNo?.Trim(), ExpiryDate = l.ExpiryDate
            });
        }
        grn.Subtotal = grn.Lines.Sum(l => l.LineTotal);
        grn.TaxTotal = Math.Round(grn.Lines.Sum(l => l.LineTotal * l.TaxRate / 100m), 2);
        grn.Total = grn.Subtotal + grn.TaxTotal;
        grn.WarningsJson = warnings.Count > 0 ? JsonSerializer.Serialize(warnings) : null;

        // Weighted average cost across all stores (INV-05), worked out before stock moves.
        var ids = grn.Lines.Select(l => l.VariantId).Distinct().ToList();
        var onHand = await db.StockLevels.Where(s => ids.Contains(s.VariantId)).GroupBy(s => s.VariantId)
            .Select(g => new { g.Key, Qty = g.Sum(s => s.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var tracked = await db.ProductVariants.Where(v => ids.Contains(v.Id)).ToListAsync(ct);
        foreach (var v in tracked)
        {
            var existing = Math.Max(0, onHand.GetValueOrDefault(v.Id));
            var inQty = grn.Lines.Where(l => l.VariantId == v.Id).Sum(l => l.Quantity);
            var inValue = grn.Lines.Where(l => l.VariantId == v.Id).Sum(l => l.Quantity * l.UnitCost);
            if (existing + inQty > 0) v.CostPrice = Math.Round((existing * v.CostPrice + inValue) / (existing + inQty), 2);
        }

        if (po is not null)
        {
            foreach (var (lineId, qty) in poReceipts) po.Lines.First(l => l.Id == lineId).ReceivedQuantity += qty;
            po.Status = po.Lines.All(l => l.ReceivedQuantity >= l.Quantity) ? PurchaseOrderStatus.Received : PurchaseOrderStatus.PartiallyReceived;
        }

        await atomic.RunInTransactionAsync(async () =>
        {
            grn.Number = await atomic.NextNumberAsync(store.TenantId, store.Id, store.Code, DocumentType.GoodsReceipt, ct);
            foreach (var l in grn.Lines)
            {
                await atomic.MoveStockAsync(store.TenantId, store.Id, l.VariantId, l.Quantity, StockMovementType.PurchaseReceipt, l.UnitCost,
                    nameof(GoodsReceipt), grn.Id, grn.Number, supplier.Name, ct);
                if (l.BatchNo is not null)
                    await atomic.AddToBatchAsync(store.TenantId, store.Id, l.VariantId, l.BatchNo, l.ExpiryDate, l.Quantity, l.UnitCost, nameof(GoodsReceipt), grn.Id, ct);
            }

            var balance = await atomic.AdjustSupplierBalanceAsync(supplier.Id, grn.Total, ct);
            db.SupplierLedger.Add(new SupplierLedgerEntry
            {
                TenantId = store.TenantId, SupplierId = supplier.Id, Date = DateTime.UtcNow, Type = SupplierLedgerType.Invoice, Credit = grn.Total,
                BalanceAfter = balance, ReferenceType = nameof(GoodsReceipt), ReferenceId = grn.Id, ReferenceNumber = grn.Number,
                Notes = grn.SupplierInvoiceNo is null ? null : $"Supplier invoice {grn.SupplierInvoiceNo}", DueDate = grn.DueDate
            });

            db.GoodsReceipts.Add(grn);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

        await workflows.TriggerSafelyAsync("GoodsReceipt", WorkflowTrigger.Completed, grn.Id, grn.Number, new Dictionary<string, object?>
        {
            ["number"] = grn.Number, ["supplierName"] = supplier.Name, ["storeName"] = store.Name, ["total"] = grn.Total,
            ["warningCount"] = warnings.Count, ["userName"] = me.UserName
        }, ct);
        return await GrnAsync(grn.Id, ct);
    }

    public async Task<GoodsReceiptDto> GrnAsync(Guid id, CancellationToken ct)
    {
        var g = await db.GoodsReceipts.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Goods receipt", id);
        var supplier = await db.Suppliers.IgnoreQueryFilters().Where(s => s.Id == g.SupplierId).Select(s => s.Name).FirstAsync(ct);
        var poNumber = g.PurchaseOrderId is Guid p ? await db.PurchaseOrders.Where(x => x.Id == p).Select(x => x.Number).FirstOrDefaultAsync(ct) : null;
        return ToDto(g, supplier, poNumber);
    }

    public async Task<PagedResult<GoodsReceiptDto>> GrnsAsync(Guid? supplierId, Guid? storeId, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.GoodsReceipts.AsNoTracking().Include(x => x.Lines).AsQueryable();
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(g => allowed.Contains(g.StoreId));
        if (supplierId is Guid s) q = q.Where(g => g.SupplierId == s);
        if (storeId is Guid st) q = q.Where(g => g.StoreId == st);
        if (from is DateTime f) q = q.Where(g => g.ReceivedAt >= f);
        if (to is DateTime t) q = q.Where(g => g.ReceivedAt <= t);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(g => g.ReceivedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var names = await db.Suppliers.IgnoreQueryFilters().Where(x => rows.Select(r => r.SupplierId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return new PagedResult<GoodsReceiptDto>(rows.Select(g => ToDto(g, names.GetValueOrDefault(g.SupplierId) ?? "", null)).ToList(), page, pageSize, total);
    }

    // ================================================================== purchase returns (PUR-05)
    public async Task<PurchaseReturnDto> ReturnToSupplierAsync(CreatePurchaseReturnRequest r, CancellationToken ct)
    {
        var (supplier, store) = await CheckSupplierStoreAsync(r.SupplierId, r.StoreId, ct);
        var variants = await inventory.VariantInfoAsync(r.Lines.Select(l => l.VariantId), ct);
        GoodsReceipt? grn = null;
        if (r.GoodsReceiptId is Guid gid)
        {
            grn = await db.GoodsReceipts.Include(g => g.Lines).FirstOrDefaultAsync(g => g.Id == gid, ct) ?? throw new NotFoundException("Goods receipt", gid);
            if (grn.SupplierId != supplier.Id || grn.StoreId != store.Id) throw new BadRequestException("The receipt is for a different supplier or store.");
        }

        var ret = new PurchaseReturn
        {
            SupplierId = supplier.Id, StoreId = store.Id, GoodsReceiptId = grn?.Id, Reason = r.Reason.Trim(), Date = DateTime.UtcNow,
            CreatedByName = me.UserName ?? ""
        };
        foreach (var l in r.Lines)
        {
            var v = variants[l.VariantId];
            GoodsReceiptLine? gl = null;
            if (grn is not null)
            {
                gl = l.GoodsReceiptLineId is Guid lid ? grn.Lines.FirstOrDefault(x => x.Id == lid) : grn.Lines.FirstOrDefault(x => x.VariantId == v.Id);
                if (gl is null) throw new BadRequestException($"{v.Sku} is not on receipt {grn.Number}.");
                if (l.Quantity > gl.Quantity - gl.ReturnedQuantity) throw new BadRequestException($"{v.Sku}: only {gl.Quantity - gl.ReturnedQuantity:0.###} can be returned.");
            }
            var cost = l.UnitCost ?? gl?.UnitCost ?? v.CostPrice;
            ret.Lines.Add(new PurchaseReturnLine
            {
                ReturnId = ret.Id, GoodsReceiptLineId = gl?.Id, VariantId = v.Id, Sku = v.Sku, Name = v.Name, Quantity = l.Quantity,
                UnitCost = cost, LineTotal = Math.Round(l.Quantity * cost * (1 + v.TaxRate / 100m), 2), BatchNo = l.BatchNo ?? gl?.BatchNo
            });
            if (gl is not null) gl.ReturnedQuantity += l.Quantity;
        }
        ret.Total = ret.Lines.Sum(l => l.LineTotal);
        var batchTracked = await inventory.BatchTrackedAsync(ret.Lines.Select(l => l.VariantId), ct);

        await atomic.RunInTransactionAsync(async () =>
        {
            ret.Number = await atomic.NextNumberAsync(store.TenantId, store.Id, store.Code, DocumentType.PurchaseReturn, ct);
            foreach (var l in ret.Lines)
            {
                await atomic.MoveStockAsync(store.TenantId, store.Id, l.VariantId, -l.Quantity, StockMovementType.PurchaseReturn, l.UnitCost,
                    nameof(PurchaseReturn), ret.Id, ret.Number, ret.Reason, ct);
                if (l.BatchNo is not null)
                {
                    if (!await atomic.ConsumeBatchAsync(store.Id, l.VariantId, l.BatchNo, l.Quantity, ct))
                        throw new BadRequestException($"Batch {l.BatchNo} of {l.Sku} does not have {l.Quantity:0.###}.");
                }
                else if (batchTracked.Contains(l.VariantId)) await atomic.ConsumeFefoAsync(store.Id, l.VariantId, l.Quantity, ct);
            }
            var balance = await atomic.AdjustSupplierBalanceAsync(supplier.Id, -ret.Total, ct);
            db.SupplierLedger.Add(new SupplierLedgerEntry
            {
                TenantId = store.TenantId, SupplierId = supplier.Id, Date = DateTime.UtcNow, Type = SupplierLedgerType.Return, Debit = ret.Total,
                BalanceAfter = balance, ReferenceType = nameof(PurchaseReturn), ReferenceId = ret.Id, ReferenceNumber = ret.Number, Notes = ret.Reason
            });
            db.PurchaseReturns.Add(ret);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

        return new PurchaseReturnDto(ret.Id, ret.Number, ret.SupplierId, ret.StoreId, ret.GoodsReceiptId, ret.Reason, ret.Total, ret.Date, ret.CreatedByName,
            ret.Lines.Select(l => new GrnLineDto(l.Id, l.VariantId, l.Sku, l.Name, l.Quantity, l.UnitCost, null, 0, l.LineTotal, l.BatchNo, null, 0)).ToList());
    }

    // ================================================================== helpers
    private async Task<(Supplier Supplier, Store Store)> CheckSupplierStoreAsync(Guid supplierId, Guid storeId, CancellationToken ct)
    {
        var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == supplierId, ct) ?? throw new NotFoundException("Supplier", supplierId);
        if (!supplier.IsActive) throw new BadRequestException("This supplier is inactive.");
        await storeAccess.EnsureCanAccessAsync(storeId, ct);
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct) ?? throw new NotFoundException("Store", storeId);
        return (supplier, store);
    }

    private async Task SetPoLinesAsync(PurchaseOrder po, List<PoLineInput> lines, CancellationToken ct)
    {
        var variants = await inventory.VariantInfoAsync(lines.Select(l => l.VariantId), ct);
        foreach (var g in lines.GroupBy(l => l.VariantId))
        {
            var v = variants[g.Key];
            po.Lines.Add(NewPoLine(po.Id, v, g.Sum(x => x.Quantity), g.Last().UnitCost ?? v.CostPrice));
        }
        Recalculate(po);
    }

    private static PurchaseOrderLine NewPoLine(Guid poId, InventoryService.VariantInfo v, decimal qty, decimal cost) => new()
    {
        PurchaseOrderId = poId, VariantId = v.Id, Sku = v.Sku, Name = v.Name, Quantity = qty, UnitCost = cost, TaxRate = v.TaxRate,
        LineTotal = Math.Round(qty * cost, 2)
    };

    private static void Recalculate(PurchaseOrder po)
    {
        foreach (var l in po.Lines) l.LineTotal = Math.Round(l.Quantity * l.UnitCost, 2);
        po.Subtotal = po.Lines.Sum(l => l.LineTotal);
        po.TaxTotal = Math.Round(po.Lines.Sum(l => l.LineTotal * l.TaxRate / 100m), 2);
        po.Total = po.Subtotal + po.TaxTotal;
    }

    private static Dictionary<string, object?> PoContext(PurchaseOrder po) => new()
    {
        ["number"] = po.Number, ["supplierId"] = po.SupplierId.ToString(), ["supplierName"] = po.Supplier?.Name, ["storeId"] = po.StoreId.ToString(),
        ["total"] = po.Total, ["subtotal"] = po.Subtotal, ["lineCount"] = po.Lines.Count, ["source"] = po.Source.ToString(), ["createdBy"] = po.CreatedByName
    };

    private static SupplierDto ToDto(Supplier s, ICustomFieldReader reader) => new(s.Id, s.Code, s.Name, s.ContactPerson, s.Phone, s.Email, s.Address,
        s.City, s.TaxNumber, s.PaymentTermsDays, s.LeadTimeDays, s.Balance, s.IsActive, s.Notes, reader.Read(s.CustomFields));

    private static GoodsReceiptDto ToDto(GoodsReceipt g, string supplierName, string? poNumber) => new(
        g.Id, g.Number, g.SupplierId, supplierName, g.StoreId, g.PurchaseOrderId, poNumber, g.SupplierInvoiceNo, g.ReceivedAt, g.ReceivedByName,
        g.Subtotal, g.TaxTotal, g.Total, g.DueDate, g.Notes,
        g.WarningsJson is null ? [] : JsonSerializer.Deserialize<List<string>>(g.WarningsJson) ?? [],
        g.Lines.Select(l => new GrnLineDto(l.Id, l.VariantId, l.Sku, l.Name, l.Quantity, l.UnitCost, l.OrderedUnitCost, l.TaxRate, l.LineTotal,
            l.BatchNo, l.ExpiryDate, l.ReturnedQuantity)).ToList());
}
