using AiPos.Api.Infrastructure;
using AiPos.Application.DTOs;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/inventory")]
public sealed class InventoryController(InventoryService inventory) : ControllerBase
{
    /// <summary>Stock on hand per item for a store (or all your stores), with in-transit and reorder levels.</summary>
    [HttpGet("stock"), HasPermission("Inventory.View")]
    public Task<PagedResult<StockItemDto>> Stock([FromQuery] Guid? storeId, [FromQuery] string? search, [FromQuery] Guid? categoryId,
        [FromQuery] bool lowOnly = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => inventory.StockAsync(storeId, search, categoryId, lowOnly, page, pageSize, ct);

    [HttpPut("reorder-levels"), HasPermission("Inventory.Edit")]
    public async Task<IActionResult> ReorderLevels(List<ReorderLevelInput> items, CancellationToken ct)
    {
        await inventory.SetReorderLevelsAsync(items, ct);
        return NoContent();
    }

    [HttpGet("movements"), HasPermission("Inventory.View")]
    public Task<PagedResult<StockMovementDto>> Movements([FromQuery] Guid? storeId, [FromQuery] Guid? variantId, [FromQuery] StockMovementType? type,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 100, CancellationToken ct = default)
        => inventory.MovementsAsync(storeId, variantId, type, from, to, page, pageSize, ct);

    [HttpGet("batches"), HasPermission("Inventory.View")]
    public Task<IReadOnlyList<BatchDto>> Batches([FromQuery] Guid? storeId, [FromQuery] Guid? variantId, [FromQuery] int? expiringWithinDays,
        [FromQuery] bool includeEmpty = false, CancellationToken ct = default)
        => inventory.BatchesAsync(storeId, variantId, expiringWithinDays, includeEmpty, ct);

    /// <summary>Write off expired or damaged units of a batch.</summary>
    [HttpPost("batches/{id:guid}/write-off"), HasPermission("Inventory.Approve")]
    public Task<BatchDto> WriteOff(Guid id, BatchWriteOffRequest r, CancellationToken ct) => inventory.WriteOffBatchAsync(id, r, ct);

    /// <summary>Low stock, negative stock, near-expiry and expired batches.</summary>
    [HttpGet("alerts"), HasPermission("Inventory.View")]
    public Task<InventoryAlertsDto> Alerts([FromQuery] Guid? storeId, [FromQuery] int expiryDays = 30, CancellationToken ct = default)
        => inventory.AlertsAsync(storeId, expiryDays, ct);

    [HttpGet("valuation"), HasPermission("Inventory.View")]
    public Task<ValuationDto> Valuation([FromQuery] Guid? storeId, CancellationToken ct) => inventory.ValuationAsync(storeId, ct);
}

[ApiController]
[Route("api/stock-adjustments")]
public sealed class StockAdjustmentsController(InventoryService inventory) : ControllerBase
{
    [HttpGet, HasPermission("Inventory.View")]
    public Task<PagedResult<AdjustmentDto>> List([FromQuery] Guid? storeId, [FromQuery] AdjustmentStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => inventory.AdjustmentsAsync(storeId, status, page, pageSize, ct);

    [HttpGet("{id:guid}"), HasPermission("Inventory.View")]
    public Task<AdjustmentDto> Get(Guid id, CancellationToken ct) => inventory.GetAdjustmentAsync(id, ct);

    /// <summary>Create (and optionally submit). Positive quantities add stock, negative remove it.</summary>
    [HttpPost, HasPermission("Inventory.Create")]
    public Task<AdjustmentDto> Create(CreateAdjustmentRequest r, CancellationToken ct) => inventory.CreateAdjustmentAsync(r, ct);

    [HttpPost("{id:guid}/submit"), HasPermission("Inventory.Create")]
    public Task<AdjustmentDto> Submit(Guid id, CancellationToken ct) => inventory.SubmitAdjustmentAsync(id, ct);

    [HttpPost("{id:guid}/approve"), HasPermission("Inventory.Approve")]
    public Task<AdjustmentDto> Approve(Guid id, CancellationToken ct) => inventory.ApproveAdjustmentAsync(id, ct);

    [HttpPost("{id:guid}/reject"), HasPermission("Inventory.Approve")]
    public Task<AdjustmentDto> Reject(Guid id, DecisionRequest r, CancellationToken ct) => inventory.RejectAdjustmentAsync(id, r.Comment, ct);
}

[ApiController]
[Route("api/transfers")]
public sealed class TransfersController(InventoryService inventory) : ControllerBase
{
    [HttpGet, HasPermission("Inventory.View")]
    public Task<PagedResult<TransferDto>> List([FromQuery] Guid? storeId, [FromQuery] TransferStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => inventory.TransfersAsync(storeId, status, page, pageSize, ct);

    [HttpGet("{id:guid}"), HasPermission("Inventory.View")]
    public Task<TransferDto> Get(Guid id, CancellationToken ct) => inventory.GetTransferAsync(id, ct);

    [HttpPost, HasPermission("Inventory.Create")]
    public Task<TransferDto> Create(CreateTransferRequest r, CancellationToken ct) => inventory.CreateTransferAsync(r, ct);

    /// <summary>Sending store ships the goods (stock leaves, shows as in transit).</summary>
    [HttpPost("{id:guid}/dispatch"), HasPermission("Inventory.Edit")]
    public Task<TransferDto> Dispatch(Guid id, TransferQuantitiesRequest r, CancellationToken ct) => inventory.DispatchTransferAsync(id, r, ct);

    /// <summary>Receiving store confirms what arrived; differences are noted.</summary>
    [HttpPost("{id:guid}/receive"), HasPermission("Inventory.Edit")]
    public Task<TransferDto> Receive(Guid id, TransferQuantitiesRequest r, CancellationToken ct) => inventory.ReceiveTransferAsync(id, r, ct);

    [HttpPost("{id:guid}/cancel"), HasPermission("Inventory.Edit")]
    public Task<TransferDto> Cancel(Guid id, CancellationToken ct) => inventory.CancelTransferAsync(id, ct);
}

[ApiController]
[Route("api/stock-counts")]
public sealed class StockCountsController(StockCountService counts) : ControllerBase
{
    [HttpGet, HasPermission("Inventory.View")]
    public Task<PagedResult<StockCountDto>> List([FromQuery] Guid? storeId, [FromQuery] StockCountStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => counts.ListAsync(storeId, status, page, pageSize, ct);

    [HttpGet("{id:guid}"), HasPermission("Inventory.View")]
    public Task<StockCountDto> Get(Guid id, CancellationToken ct) => counts.GetAsync(id, ct);

    [HttpPost, HasPermission("Inventory.Create")]
    public Task<StockCountDto> Start(StartCountRequest r, CancellationToken ct) => counts.StartAsync(r, ct);

    /// <summary>Enter counts by id, SKU or barcode. Add=true for scan-and-count.</summary>
    [HttpPost("{id:guid}/entries"), HasPermission("Inventory.Edit")]
    public Task<StockCountDto> Enter(Guid id, EnterCountsRequest r, CancellationToken ct) => counts.EnterAsync(id, r, ct);

    [HttpPost("{id:guid}/submit"), HasPermission("Inventory.Edit")]
    public Task<StockCountDto> Submit(Guid id, CancellationToken ct) => counts.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/approve"), HasPermission("Inventory.Approve")]
    public Task<StockCountDto> Approve(Guid id, CancellationToken ct) => counts.ApproveAsync(id, ct);

    [HttpPost("{id:guid}/reject"), HasPermission("Inventory.Approve")]
    public Task<StockCountDto> Reject(Guid id, DecisionRequest r, CancellationToken ct) => counts.RejectAsync(id, r.Comment, ct);

    [HttpPost("{id:guid}/cancel"), HasPermission("Inventory.Edit")]
    public Task<StockCountDto> Cancel(Guid id, CancellationToken ct) => counts.CancelAsync(id, ct);
}
