using System.Text.RegularExpressions;
using AiPos.Api.Infrastructure;
using AiPos.Application.DTOs;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Ai;
using AiPos.Infrastructure.Reporting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/reports")]
public sealed partial class ReportsController(ReportEngine engine, StandardReports standard, SavedReportService saved) : ControllerBase
{
    /// <summary>Datasets, groupings and measures the current user may use (custom fields included).</summary>
    [HttpGet("model"), HasPermission("Reports.View")]
    public Task<IReadOnlyList<SemanticDatasetDto>> Model(CancellationToken ct) => engine.ModelAsync(ct);

    /// <summary>Report builder: run any spec (dataset + measures + groupings + filters + period + compare).</summary>
    [HttpPost("query"), HasPermission("Reports.View")]
    public Task<ReportResultDto> Query(QuerySpec spec, [FromQuery] string? title, CancellationToken ct) => engine.RunAsync(spec, title, ct);

    [HttpPost("export"), HasPermission("Reports.Export")]
    public async Task<IActionResult> Export(ExportRequest r, CancellationToken ct)
        => FileOf(await engine.RunAsync(r.Spec, r.Title, ct), r.Format);

    [HttpGet("standard"), HasPermission("Reports.View")]
    public IReadOnlyList<StandardReportDto> Standard()
        => StandardReports.All.Select(x => new StandardReportDto(x.Key, x.Name, x.Category, x.Description)).ToList();

    [HttpPost("standard/{key}"), HasPermission("Reports.View")]
    public Task<ReportResultDto> RunStandard(string key, RunReportRequest r, CancellationToken ct) => standard.RunAsync(key, r, ct);

    [HttpPost("standard/{key}/export"), HasPermission("Reports.Export")]
    public async Task<IActionResult> ExportStandard(string key, RunReportRequest r, [FromQuery] string format, CancellationToken ct)
        => FileOf(await standard.RunAsync(key, r, ct), format);

    // ---- saved reports
    [HttpGet("saved"), HasPermission("Reports.View")]
    public Task<IReadOnlyList<SavedReportDto>> Saved(CancellationToken ct) => saved.ListAsync(ct);

    [HttpGet("saved/{id:guid}"), HasPermission("Reports.View")]
    public Task<SavedReportDto> GetSaved(Guid id, CancellationToken ct) => saved.GetAsync(id, ct);

    [HttpPost("saved"), HasPermission("Reports.View")]
    public Task<SavedReportDto> CreateSaved(SaveReportRequest r, CancellationToken ct) => saved.CreateAsync(r, null, ct);

    [HttpPut("saved/{id:guid}"), HasPermission("Reports.View")]
    public Task<SavedReportDto> UpdateSaved(Guid id, SaveReportRequest r, CancellationToken ct) => saved.UpdateAsync(id, r, ct);

    [HttpDelete("saved/{id:guid}"), HasPermission("Reports.View")]
    public async Task<IActionResult> DeleteSaved(Guid id, CancellationToken ct)
    {
        await saved.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("saved/{id:guid}/run"), HasPermission("Reports.View")]
    public Task<ReportResultDto> RunSaved(Guid id, RunReportRequest? r, CancellationToken ct) => saved.RunAsync(id, r, ct);

    [HttpPost("saved/{id:guid}/export"), HasPermission("Reports.Export")]
    public async Task<IActionResult> ExportSaved(Guid id, [FromQuery] string format, CancellationToken ct)
        => FileOf(await saved.RunAsync(id, null, ct), format);

    /// <summary>Sends a scheduled report to its recipients now (to check how it looks).</summary>
    [HttpPost("saved/{id:guid}/send-now"), HasPermission("Reports.Edit")]
    public async Task<IActionResult> SendNow(Guid id, CancellationToken ct)
    {
        var report = await saved.EntityAsync(id, ct);
        await ReportingWorker.DeliverAsync(HttpContext.RequestServices, report, ct);
        return NoContent();
    }

    private FileContentResult FileOf(ReportResultDto result, string format)
    {
        if (format is not ("xlsx" or "csv" or "pdf")) throw new AiPos.Application.Common.BadRequestException("Format must be xlsx, csv or pdf.");
        var (content, type, ext) = ReportExporter.Export(result, format);
        var name = SafeName().Replace(result.Title, "-").Trim('-');
        return File(content, type, $"{(name.Length > 80 ? name[..80] : name)}-{DateTime.UtcNow:yyyyMMdd-HHmm}.{ext}");
    }

    [GeneratedRegex("[^A-Za-z0-9]+")]
    private static partial Regex SafeName();
}

[ApiController]
[Route("api/dashboard")]
public sealed class DashboardController(DashboardService dashboard) : ControllerBase
{
    [HttpGet, HasPermission("Reports.View")]
    public Task<DashboardDto> Get([FromQuery] Guid? storeId, [FromQuery] DateOnly? date, CancellationToken ct) => dashboard.GetAsync(storeId, date, ct);
}

[ApiController]
[Route("api/ai")]
public sealed class AiController(AiQueryService ai, SavedReportService saved) : ControllerBase
{
    /// <summary>Ask in English, Urdu or Roman Urdu. Reuse conversationId for follow-ups ("and last month?").</summary>
    [HttpPost("ask"), HasPermission("Ai.View"), EnableRateLimiting("ai")]
    public Task<AiAnswerDto> Ask(AiQuestionRequest r, CancellationToken ct) => ai.AskAsync(r, ct);

    [HttpGet("history"), HasPermission("Ai.View")]
    public Task<IReadOnlyList<AiHistoryItemDto>> History([FromQuery] Guid? conversationId, [FromQuery] int take = 50, CancellationToken ct = default)
        => ai.HistoryListAsync(conversationId, take, ct);

    /// <summary>Runs a past answer again on today's data (no AI call, no tokens).</summary>
    [HttpPost("history/{id:guid}/rerun"), HasPermission("Ai.View")]
    public Task<ReportResultDto> Rerun(Guid id, CancellationToken ct) => ai.RerunAsync(id, ct);

    [HttpPost("history/{id:guid}/feedback"), HasPermission("Ai.View")]
    public async Task<IActionResult> Feedback(Guid id, AiFeedbackRequest r, CancellationToken ct)
    {
        await ai.FeedbackAsync(id, r, ct);
        return NoContent();
    }

    /// <summary>Turns an AI answer into a saved report (optionally pinned or scheduled).</summary>
    [HttpPost("history/{id:guid}/save"), HasPermission("Reports.View")]
    public async Task<SavedReportDto> SaveAsReport(Guid id, SaveReportRequest r, CancellationToken ct)
        => await saved.CreateAsync(r with { Spec = await ai.SpecOfAsync(id, ct) }, id, ct);

    [HttpGet("settings"), HasPermission("Ai.Edit")]
    public Task<AiSettingsDto> Settings(CancellationToken ct) => ai.GetSettingsAsync(ct);

    /// <summary>ApiKey: null = keep the current key, "" = remove it. The key is encrypted and never returned.</summary>
    [HttpPut("settings"), HasPermission("Ai.Edit")]
    public Task<AiSettingsDto> SaveSettings(SaveAiSettingsRequest r, CancellationToken ct) => ai.SaveSettingsAsync(r, ct);

    [HttpPost("settings/test"), HasPermission("Ai.Edit"), EnableRateLimiting("ai")]
    public async Task<object> Test(CancellationToken ct) => new { reply = await ai.TestAsync(ct) };

    [HttpGet("usage"), HasPermission("Ai.Edit")]
    public Task<AiUsageDto> Usage([FromQuery] int? year, [FromQuery] int? month, CancellationToken ct) => ai.UsageAsync(year, month, ct);
}

[ApiController]
[Route("api/insights")]
public sealed class InsightsController(InsightsService insights) : ControllerBase
{
    [HttpGet, HasPermission("Reports.View")]
    public Task<IReadOnlyList<InsightDto>> List([FromQuery] InsightType? type, [FromQuery] bool includeDismissed = false, [FromQuery] int days = 14,
        CancellationToken ct = default) => insights.ListAsync(type, includeDismissed, days, ct);

    [HttpPost("{id:guid}/dismiss"), HasPermission("Reports.View")]
    public async Task<IActionResult> Dismiss(Guid id, [FromQuery] bool dismissed = true, CancellationToken ct = default)
    {
        await insights.DismissAsync(id, dismissed, ct);
        return NoContent();
    }

    /// <summary>Daily briefing for a date (default yesterday). ai=false skips the AI narrative.</summary>
    [HttpGet("briefing"), HasPermission("Reports.View"), EnableRateLimiting("ai")]
    public Task<BriefingDto> Briefing([FromQuery] DateOnly? date, [FromQuery] bool ai = true, CancellationToken ct = default)
        => insights.BriefingAsync(date, ai, save: false, ct);

    /// <summary>Runs the anomaly and margin-leak detectors now (the worker runs them daily).</summary>
    [HttpPost("scan"), HasPermission("Reports.Approve")]
    public async Task<object> Scan([FromQuery] DateOnly? date, CancellationToken ct) => new { added = await insights.ScanAsync(date, ct) };

    [HttpGet("basket-pairs"), HasPermission("Reports.View")]
    public Task<IReadOnlyList<BasketPairDto>> BasketPairs([FromQuery] int days = 90, [FromQuery] int take = 50, CancellationToken ct = default)
        => insights.BasketPairsAsync(days, take, ct);

    /// <summary>For the POS screen: "customers also buy" based on the cart.</summary>
    [HttpPost("upsell"), HasPermission("Sales.Create")]
    public Task<IReadOnlyList<UpsellSuggestionDto>> Upsell(UpsellRequest r, CancellationToken ct) => insights.UpsellAsync(r, ct);

    [HttpGet("customer-segments"), HasPermission("Customers.View")]
    public Task<IReadOnlyList<CustomerSegmentDto>> Segments([FromQuery] int perSegment = 50, CancellationToken ct = default)
        => insights.SegmentsAsync(perSegment, ct);

    [HttpGet("price-suggestions"), HasPermission("Products.ViewCost")]
    public Task<IReadOnlyList<PriceSuggestionDto>> Prices([FromQuery] decimal targetMargin = 25, [FromQuery] int take = 100, CancellationToken ct = default)
        => insights.PriceSuggestionsAsync(targetMargin, take, ct);
}
