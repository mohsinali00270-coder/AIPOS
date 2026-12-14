using AiPos.Api.Infrastructure;
using AiPos.Application.DTOs;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Purchasing;
using Microsoft.AspNetCore.Mvc;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/suppliers")]
public sealed class SuppliersController(PurchasingService purchasing) : ControllerBase
{
    [HttpGet, HasPermission("Suppliers.View")]
    public Task<PagedResult<SupplierDto>> List([FromQuery] string? search, [FromQuery] bool? withBalance, [FromQuery] bool? isActive,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => purchasing.SuppliersAsync(search, withBalance, isActive, page, pageSize, ct);

    [HttpGet("{id:guid}"), HasPermission("Suppliers.View")]
    public Task<SupplierDto> Get(Guid id, CancellationToken ct) => purchasing.SupplierAsync(id, ct);

    [HttpPost, HasPermission("Suppliers.Create")]
    public Task<SupplierDto> Create(SaveSupplierRequest r, CancellationToken ct) => purchasing.SaveSupplierAsync(null, r, ct);

    [HttpPut("{id:guid}"), HasPermission("Suppliers.Edit")]
    public Task<SupplierDto> Update(Guid id, SaveSupplierRequest r, CancellationToken ct) => purchasing.SaveSupplierAsync(id, r, ct);

    [HttpDelete("{id:guid}"), HasPermission("Suppliers.Delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await purchasing.DeleteSupplierAsync(id, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/ledger"), HasPermission("Suppliers.View")]
    public Task<PagedResult<SupplierLedgerDto>> Ledger(Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = 100, CancellationToken ct = default)
        => purchasing.SupplierLedgerAsync(id, page, pageSize, ct);

    [HttpPost("{id:guid}/payments"), HasPermission("Purchasing.Approve")]
    public Task<SupplierLedgerDto> Pay(Guid id, SupplierPaymentRequest r, CancellationToken ct) => purchasing.PaySupplierAsync(id, r, ct);
}

[ApiController]
[Route("api/purchase-orders")]
public sealed class PurchaseOrdersController(PurchasingService purchasing) : ControllerBase
{
    [HttpGet, HasPermission("Purchasing.View")]
    public Task<PagedResult<PurchaseOrderListItemDto>> List([FromQuery] Guid? supplierId, [FromQuery] Guid? storeId, [FromQuery] PurchaseOrderStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => purchasing.PosAsync(supplierId, storeId, status, page, pageSize, ct);

    [HttpGet("{id:guid}"), HasPermission("Purchasing.View")]
    public Task<PurchaseOrderDto> Get(Guid id, CancellationToken ct) => purchasing.PoAsync(id, ct);

    [HttpPost, HasPermission("Purchasing.Create")]
    public Task<PurchaseOrderDto> Create(SavePurchaseOrderRequest r, CancellationToken ct) => purchasing.CreatePoAsync(r, PurchaseOrderSource.Manual, ct);

    [HttpPut("{id:guid}"), HasPermission("Purchasing.Edit")]
    public Task<PurchaseOrderDto> Update(Guid id, SavePurchaseOrderRequest r, CancellationToken ct) => purchasing.UpdatePoAsync(id, r, ct);

    /// <summary>Send for approval: workflow if one matches, otherwise approved at once for users with Purchasing.Approve.</summary>
    [HttpPost("{id:guid}/submit"), HasPermission("Purchasing.Create")]
    public Task<PurchaseOrderDto> Submit(Guid id, CancellationToken ct) => purchasing.SubmitPoAsync(id, ct);

    [HttpPost("{id:guid}/approve"), HasPermission("Purchasing.Approve")]
    public Task<PurchaseOrderDto> Approve(Guid id, CancellationToken ct) => purchasing.ApprovePoAsync(id, ct);

    [HttpPost("{id:guid}/reject"), HasPermission("Purchasing.Approve")]
    public Task<PurchaseOrderDto> Reject(Guid id, DecisionRequest r, CancellationToken ct) => purchasing.RejectPoAsync(id, r.Comment, ct);

    [HttpPost("{id:guid}/send"), HasPermission("Purchasing.Edit")]
    public Task<PurchaseOrderDto> MarkSent(Guid id, CancellationToken ct) => purchasing.SetPoStatusAsync(id, PurchaseOrderStatus.Sent, ct);

    [HttpPost("{id:guid}/cancel"), HasPermission("Purchasing.Edit")]
    public Task<PurchaseOrderDto> Cancel(Guid id, CancellationToken ct) => purchasing.SetPoStatusAsync(id, PurchaseOrderStatus.Cancelled, ct);

    [HttpPost("{id:guid}/close"), HasPermission("Purchasing.Edit")]
    public Task<PurchaseOrderDto> Close(Guid id, CancellationToken ct) => purchasing.SetPoStatusAsync(id, PurchaseOrderStatus.Closed, ct);
}

[ApiController]
[Route("api/goods-receipts")]
public sealed class GoodsReceiptsController(PurchasingService purchasing) : ControllerBase
{
    [HttpGet, HasPermission("Purchasing.View")]
    public Task<PagedResult<GoodsReceiptDto>> List([FromQuery] Guid? supplierId, [FromQuery] Guid? storeId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => purchasing.GrnsAsync(supplierId, storeId, from, to, page, pageSize, ct);

    [HttpGet("{id:guid}"), HasPermission("Purchasing.View")]
    public Task<GoodsReceiptDto> Get(Guid id, CancellationToken ct) => purchasing.GrnAsync(id, ct);

    /// <summary>Receive goods (with or without a PO): stock in, batches, weighted-average cost, supplier payable.</summary>
    [HttpPost, HasPermission("Inventory.Create")]
    public Task<GoodsReceiptDto> Receive(CreateGoodsReceiptRequest r, CancellationToken ct) => purchasing.ReceiveAsync(r, ct);
}

[ApiController]
[Route("api/purchase-returns")]
public sealed class PurchaseReturnsController(PurchasingService purchasing) : ControllerBase
{
    [HttpPost, HasPermission("Purchasing.Create")]
    public Task<PurchaseReturnDto> Create(CreatePurchaseReturnRequest r, CancellationToken ct) => purchasing.ReturnToSupplierAsync(r, ct);
}
