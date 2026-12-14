using AiPos.Api.Infrastructure;
using AiPos.Application.DTOs;
using AiPos.Domain.Entities;
using AiPos.Infrastructure.Forecasting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/forecasts")]
public sealed class ForecastsController(ForecastService forecasts) : ControllerBase
{
    /// <summary>Headline numbers: items at risk, open suggestions, expiry and overstock value, accuracy.</summary>
    [HttpGet("overview"), HasPermission("Inventory.View")]
    public Task<ForecastOverviewDto> Overview([FromQuery] Guid? storeId, CancellationToken ct) => forecasts.OverviewAsync(storeId, ct);

    /// <summary>risk = stockout | overstock | lowConfidence | trendingUp | trendingDown; sort = stockout | cover | trend | error (default: biggest demand).</summary>
    [HttpGet, HasPermission("Inventory.View")]
    public Task<PagedResult<ForecastListItemDto>> List([FromQuery] Guid? storeId, [FromQuery] Guid? categoryId, [FromQuery] string? search,
        [FromQuery] string? abc, [FromQuery] string? risk, [FromQuery] string? sort, [FromQuery] int page = 1, [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
        => forecasts.ListAsync(storeId, categoryId, search, abc, risk, sort, page, pageSize, ct);

    /// <summary>Chart data (90 days actual + forecast with 80% band), explanation and the open suggestion.</summary>
    [HttpGet("{storeId:guid}/{variantId:guid}"), HasPermission("Inventory.View")]
    public Task<ForecastDetailDto> Detail(Guid storeId, Guid variantId, CancellationToken ct) => forecasts.DetailAsync(storeId, variantId, ct);

    [HttpPost("{storeId:guid}/{variantId:guid}/explain"), HasPermission("Inventory.View"), EnableRateLimiting("ai")]
    public Task<ExplanationDto> Explain(Guid storeId, Guid variantId, ExplainRequest r, CancellationToken ct)
        => forecasts.ExplainAsync(storeId, variantId, r.Language, ct);

    // ---- runs
    /// <summary>Queues a run (the worker starts it within a minute). Without storeId: all stores (owners only).</summary>
    [HttpPost("runs"), HasPermission("Inventory.Edit")]
    public async Task<ActionResult<ForecastRunDto>> StartRun(StartForecastRunRequest r, CancellationToken ct)
    {
        var run = await forecasts.StartRunAsync(r, ct);
        return AcceptedAtAction(nameof(GetRun), new { id = run.Id }, run);
    }

    [HttpGet("runs"), HasPermission("Inventory.View")]
    public Task<IReadOnlyList<ForecastRunDto>> Runs([FromQuery] int take = 20, CancellationToken ct = default) => forecasts.RunsAsync(take, ct);

    [HttpGet("runs/{id:guid}"), HasPermission("Inventory.View")]
    public Task<ForecastRunDto> GetRun(Guid id, CancellationToken ct) => forecasts.RunAsync(id, ct);

    [HttpGet("accuracy"), HasPermission("Inventory.View")]
    public Task<ForecastAccuracyDto> Accuracy([FromQuery] Guid? storeId, CancellationToken ct) => forecasts.AccuracyAsync(storeId, ct);

    // ---- risks
    [HttpGet("risks/stockouts"), HasPermission("Inventory.View")]
    public Task<IReadOnlyList<StockoutRiskDto>> Stockouts([FromQuery] Guid? storeId, [FromQuery] int withinDays = 14, CancellationToken ct = default)
        => forecasts.StockoutRisksAsync(storeId, withinDays, ct);

    [HttpGet("risks/expiry"), HasPermission("Inventory.View")]
    public Task<IReadOnlyList<ExpiryRiskDto>> Expiry([FromQuery] Guid? storeId, [FromQuery] int withinDays = 60, CancellationToken ct = default)
        => forecasts.ExpiryRisksAsync(storeId, withinDays, ct);

    [HttpGet("risks/overstock"), HasPermission("Inventory.View")]
    public Task<IReadOnlyList<OverstockDto>> Overstock([FromQuery] Guid? storeId, CancellationToken ct) => forecasts.OverstockAsync(storeId, ct);

    [HttpGet("transfer-suggestions"), HasPermission("Inventory.View")]
    public Task<IReadOnlyList<TransferSuggestionDto>> Transfers(CancellationToken ct) => forecasts.TransferSuggestionsAsync(ct);

    // ---- settings and events
    [HttpGet("settings"), HasPermission("Inventory.View")]
    public Task<ForecastSettingsDto> Settings(CancellationToken ct) => forecasts.GetSettingsAsync(ct);

    [HttpPut("settings"), HasPermission("Inventory.Approve")]
    public Task<ForecastSettingsDto> SaveSettings(SaveForecastSettingsRequest r, CancellationToken ct) => forecasts.SaveSettingsAsync(r, ct);

    [HttpGet("events"), HasPermission("Inventory.View")]
    public Task<IReadOnlyList<ForecastEventDto>> Events(CancellationToken ct) => forecasts.EventsAsync(ct);

    [HttpPost("events"), HasPermission("Inventory.Edit")]
    public Task<ForecastEventDto> CreateEvent(SaveForecastEventRequest r, CancellationToken ct) => forecasts.SaveEventAsync(null, r, ct);

    [HttpPut("events/{id:guid}"), HasPermission("Inventory.Edit")]
    public Task<ForecastEventDto> UpdateEvent(Guid id, SaveForecastEventRequest r, CancellationToken ct) => forecasts.SaveEventAsync(id, r, ct);

    [HttpDelete("events/{id:guid}"), HasPermission("Inventory.Edit")]
    public async Task<IActionResult> DeleteEvent(Guid id, CancellationToken ct)
    {
        await forecasts.DeleteEventAsync(id, ct);
        return NoContent();
    }

    /// <summary>Writes forecast reorder points into stock levels, so low-stock alerts and the "low stock → draft PO" workflow follow demand.</summary>
    [HttpPost("apply-reorder-levels"), HasPermission("Inventory.Edit")]
    public Task<ApplyReorderLevelsResultDto> ApplyReorderLevels(ApplyReorderLevelsRequest r, CancellationToken ct) => forecasts.ApplyReorderLevelsAsync(r, ct);
}

[ApiController]
[Route("api/reorder-suggestions")]
public sealed class ReorderSuggestionsController(ForecastService forecasts) : ControllerBase
{
    [HttpGet, HasPermission("Inventory.View")]
    public Task<PagedResult<ReorderSuggestionDto>> List([FromQuery] Guid? storeId, [FromQuery] Guid? supplierId, [FromQuery] ReorderStatus? status,
        [FromQuery] ReorderUrgency? urgency, [FromQuery] int page = 1, [FromQuery] int pageSize = 100, CancellationToken ct = default)
        => forecasts.SuggestionsAsync(storeId, supplierId, status, urgency, page, pageSize, ct);

    /// <summary>Change the quantity or supplier before ordering.</summary>
    [HttpPut("{id:guid}"), HasPermission("Purchasing.Create")]
    public Task<ReorderSuggestionDto> Update(Guid id, UpdateSuggestionRequest r, CancellationToken ct) => forecasts.UpdateSuggestionAsync(id, r, ct);

    [HttpPost("dismiss"), HasPermission("Purchasing.Create")]
    public async Task<object> Dismiss(DismissSuggestionsRequest r, CancellationToken ct) => new { dismissed = await forecasts.DismissAsync(r, ct) };

    /// <summary>One draft PO per supplier and store (source = AI). submit=true sends them into the PO approval workflows.</summary>
    [HttpPost("create-orders"), HasPermission("Purchasing.Create")]
    public Task<CreatedOrdersDto> CreateOrders(CreateOrdersFromSuggestionsRequest r, CancellationToken ct) => forecasts.CreateOrdersAsync(r, ct);
}

[ApiController]
[Route("api/product-suppliers")]
public sealed class ProductSuppliersController(ForecastService forecasts) : ControllerBase
{
    [HttpGet, HasPermission("Suppliers.View")]
    public Task<IReadOnlyList<ProductSupplierDto>> List([FromQuery] Guid? variantId, [FromQuery] Guid? supplierId, CancellationToken ct)
        => forecasts.ProductSuppliersAsync(variantId, supplierId, ct);

    /// <summary>Create or update the terms for one item + supplier (pack size, minimum order, own lead time, preferred).</summary>
    [HttpPut, HasPermission("Suppliers.Edit")]
    public Task<ProductSupplierDto> Save(SaveProductSupplierRequest r, CancellationToken ct) => forecasts.SaveProductSupplierAsync(r, ct);

    [HttpDelete("{id:guid}"), HasPermission("Suppliers.Edit")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await forecasts.DeleteProductSupplierAsync(id, ct);
        return NoContent();
    }

    /// <summary>Configured vs actual lead time and on-time delivery per supplier.</summary>
    [HttpGet("lead-times"), HasPermission("Suppliers.View")]
    public Task<IReadOnlyList<SupplierLeadTimeDto>> LeadTimes(CancellationToken ct) => forecasts.SupplierLeadTimesAsync(ct);
}
