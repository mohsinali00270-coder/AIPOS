using AiPos.Api.Infrastructure;
using AiPos.Application.DTOs;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Pos;
using Microsoft.AspNetCore.Mvc;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/sales")]
public sealed class SalesController(SaleService sales, ReceiptService receipts) : ControllerBase
{
    /// <summary>Price the cart (promotions, coupon, tax, rounding, approvals needed) without saving.</summary>
    [HttpPost("calculate"), HasPermission("Sales.Create")]
    public Task<SaleCalculationDto> Calculate(SaleRequest r, CancellationToken ct) => sales.CalculateAsync(r, ct);

    /// <summary>Complete a sale with payments. Re-sending the same Id returns the saved sale (200) instead of charging twice.</summary>
    [HttpPost, HasPermission("Sales.Create")]
    public async Task<ActionResult<SaleDto>> Complete(SaleRequest r, CancellationToken ct)
    {
        var (sale, duplicate) = await sales.CompleteAsync(r, offline: false, ct);
        return duplicate ? Ok(sale) : CreatedAtAction(nameof(Get), new { id = sale.Id }, sale);
    }

    [HttpPost("hold"), HasPermission("Sales.Create")]
    public Task<SaleDto> Hold(SaleRequest r, CancellationToken ct) => sales.HoldAsync(r, ct);

    [HttpGet("held"), HasPermission("Sales.Create")]
    public Task<IReadOnlyList<SaleListItemDto>> Held([FromQuery] Guid registerId, CancellationToken ct) => sales.HeldAsync(registerId, ct);

    [HttpDelete("held/{id:guid}"), HasPermission("Sales.Create")]
    public async Task<IActionResult> DiscardHeld(Guid id, CancellationToken ct)
    {
        await sales.DeleteHeldAsync(id, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}"), HasPermission("Sales.View")]
    public Task<SaleDto> Get(Guid id, CancellationToken ct) => sales.GetAsync(id, ct);

    [HttpGet, HasPermission("Sales.View")]
    public Task<PagedResult<SaleListItemDto>> Search(
        [FromQuery] Guid? storeId, [FromQuery] Guid? registerId, [FromQuery] Guid? shiftId, [FromQuery] Guid? customerId,
        [FromQuery] SaleStatus? status, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? number,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => sales.SearchAsync(storeId, registerId, shiftId, customerId, status, from, to, number, page, pageSize, ct);

    /// <summary>Void a completed sale of the current shift. Without Sales.Void a manager PIN is required.</summary>
    [HttpPost("{id:guid}/void"), HasPermission("Sales.Create")]
    public Task<SaleDto> Void(Guid id, VoidSaleRequest r, CancellationToken ct) => sales.VoidAsync(id, r, ct);

    // ------------------------------------------------------------------ receipts
    /// <summary>Receipt data. print=true counts a print; later prints show DUPLICATE.</summary>
    [HttpGet("{id:guid}/receipt"), HasPermission("Sales.View")]
    public Task<ReceiptDto> Receipt(Guid id, [FromQuery] bool print = false, CancellationToken ct = default)
        => receipts.BuildAsync(id, print, ct);

    /// <summary>Plain text for thermal printers: width 48 (80 mm) or 32 (58 mm).</summary>
    [HttpGet("{id:guid}/receipt.txt"), HasPermission("Sales.View")]
    public async Task<IActionResult> ReceiptText(Guid id, [FromQuery] int width = 48, [FromQuery] bool print = true, CancellationToken ct = default)
        => Content(ReceiptService.RenderText(await receipts.BuildAsync(id, print, ct), width), "text/plain; charset=utf-8");

    [HttpGet("{id:guid}/receipt.html"), HasPermission("Sales.View")]
    public async Task<IActionResult> ReceiptHtml(Guid id, [FromQuery] bool print = true, CancellationToken ct = default)
        => Content(ReceiptService.RenderHtml(await receipts.BuildAsync(id, print, ct)), "text/html; charset=utf-8");
}

[ApiController]
[Route("api/returns")]
public sealed class ReturnsController(ReturnService returns, SaleService sales) : ControllerBase
{
    /// <summary>Find the original sale by receipt number or id to start a return.</summary>
    [HttpGet("lookup"), HasPermission("Returns.Create")]
    public async Task<SaleDto> Lookup([FromQuery] string number, CancellationToken ct)
    {
        if (Guid.TryParse(number, out var id)) return await sales.GetAsync(id, ct);
        var page = await sales.SearchAsync(null, null, null, null, null, null, null, number.Trim(), 1, 2, ct);
        var match = page.Items.FirstOrDefault(s => string.Equals(s.Number, number.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? page.Items.FirstOrDefault()
                    ?? throw new Application.Common.NotFoundException("Sale", number);
        return await sales.GetAsync(match.Id, ct);
    }

    [HttpPost, HasPermission("Returns.Create")]
    public async Task<ActionResult<ReturnDto>> Create(ReturnRequest r, CancellationToken ct)
    {
        var (ret, duplicate) = await returns.CreateAsync(r, offline: false, ct);
        return duplicate ? Ok(ret) : CreatedAtAction(nameof(Get), new { id = ret.Id }, ret);
    }

    [HttpGet("{id:guid}"), HasPermission("Returns.View")]
    public Task<ReturnDto> Get(Guid id, CancellationToken ct) => returns.GetAsync(id, ct);

    [HttpGet, HasPermission("Returns.View")]
    public Task<PagedResult<ReturnDto>> Search([FromQuery] Guid? storeId, [FromQuery] Guid? shiftId, [FromQuery] Guid? saleId,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => returns.SearchAsync(storeId, shiftId, saleId, from, to, page, pageSize, ct);
}

[ApiController]
[Route("api/shifts")]
public sealed class ShiftsController(ShiftService shifts) : ControllerBase
{
    [HttpPost("open"), HasPermission("Shifts.Create")]
    public async Task<ShiftDto> Open(OpenShiftRequest r, CancellationToken ct) => (await shifts.OpenAsync(r, false, ct)).Shift;

    [HttpGet("current"), HasPermission("Shifts.View")]
    public async Task<ActionResult<ShiftDto>> Current([FromQuery] Guid registerId, CancellationToken ct)
        => await shifts.CurrentAsync(registerId, ct) is { } s ? Ok(s) : (ActionResult)NoContent();

    [HttpGet("{id:guid}"), HasPermission("Shifts.View")]
    public Task<ShiftDto> Get(Guid id, CancellationToken ct) => shifts.GetAsync(id, ct);

    [HttpGet, HasPermission("Shifts.View")]
    public Task<PagedResult<ShiftDto>> Search([FromQuery] Guid? storeId, [FromQuery] Guid? registerId, [FromQuery] ShiftStatus? status,
        [FromQuery] bool? requiresReview, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => shifts.SearchAsync(storeId, registerId, status, requiresReview, from, to, page, pageSize, ct);

    [HttpPost("{id:guid}/cash"), HasPermission("Shifts.Edit")]
    public async Task<CashMovementDto> Cash(Guid id, CashMovementRequest r, CancellationToken ct) => (await shifts.AddCashMovementAsync(id, r, false, ct)).Movement;

    [HttpGet("{id:guid}/cash"), HasPermission("Shifts.View")]
    public Task<IReadOnlyList<CashMovementDto>> CashList(Guid id, CancellationToken ct) => shifts.CashMovementsAsync(id, ct);

    /// <summary>Blind close: send the counted cash; the response shows expected cash and over/short.</summary>
    [HttpPost("{id:guid}/close"), HasPermission("Shifts.Edit")]
    public async Task<ShiftReportDto> Close(Guid id, CloseShiftRequest r, CancellationToken ct) => (await shifts.CloseAsync(id, r, false, ct)).Report;

    /// <summary>X-report while open, Z-report once closed.</summary>
    [HttpGet("{id:guid}/report"), HasPermission("Shifts.View")]
    public Task<ShiftReportDto> Report(Guid id, CancellationToken ct) => shifts.ReportAsync(id, ct);

    /// <summary>Store end-of-day report for a local calendar date (yyyy-MM-dd).</summary>
    [HttpGet("day-report"), HasPermission("Reports.View")]
    public Task<ShiftReportDto> DayReport([FromQuery] Guid storeId, [FromQuery] DateOnly date, CancellationToken ct)
        => shifts.StoreDayReportAsync(storeId, date, ct);
}
