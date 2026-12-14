using System.ComponentModel.DataAnnotations;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;

namespace AiPos.Application.DTOs;

// ---------------------------------------------------------------- settings, events, supplier terms
public sealed record ForecastSettingsDto(
    decimal ServiceLevelPercent, int ReviewPeriodDays, int HorizonDays, int HistoryDays, int DefaultLeadTimeDays, int OverstockDays,
    string RunTime, bool AutoDraftPurchaseOrders, bool AutoSubmitDrafts, bool UseAiExplanations, DateTime? LastRunAt);

public sealed record SaveForecastSettingsRequest(
    [Range(50, 99.9)] decimal ServiceLevelPercent,
    [Range(1, 60)] int ReviewPeriodDays,
    [Range(7, 90)] int HorizonDays,
    [Range(28, 1095)] int HistoryDays,
    [Range(1, 120)] int DefaultLeadTimeDays,
    [Range(14, 730)] int OverstockDays,
    [Required, RegularExpression("^([01][0-9]|2[0-3]):[0-5][0-9]$")] string RunTime,
    bool AutoDraftPurchaseOrders,
    bool AutoSubmitDrafts,
    bool UseAiExplanations);

public sealed record ForecastEventDto(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate, decimal UpliftPercent, Guid? CategoryId, string? CategoryName,
    Guid? StoreId);

public sealed record SaveForecastEventRequest(
    [Required, MaxLength(100)] string Name,
    DateOnly StartDate,
    DateOnly EndDate,
    [Range(-90, 500)] decimal UpliftPercent,
    Guid? CategoryId,
    Guid? StoreId);

public sealed record ProductSupplierDto(Guid Id, Guid VariantId, string Sku, string ItemName, Guid SupplierId, string SupplierName, bool IsPreferred,
    string? SupplierSku, decimal? LastCost, decimal MinOrderQuantity, decimal PackSize, int? LeadTimeDays);

public sealed record SaveProductSupplierRequest(
    [Required] Guid VariantId,
    [Required] Guid SupplierId,
    bool IsPreferred,
    [MaxLength(50)] string? SupplierSku,
    [Range(0, double.MaxValue)] decimal? LastCost,
    [Range(0, double.MaxValue)] decimal MinOrderQuantity,
    [Range(0.001, double.MaxValue)] decimal PackSize,
    [Range(1, 180)] int? LeadTimeDays);

public sealed record SupplierLeadTimeDto(Guid SupplierId, string SupplierName, int ConfiguredDays, decimal? LearnedDays, int Deliveries, decimal? OnTimePercent);

// ---------------------------------------------------------------- runs
public sealed record StartForecastRunRequest(Guid? StoreId);

public sealed record ForecastRunDto(Guid Id, ForecastRunStatus Status, Guid? StoreId, string TriggeredBy, DateTime CreatedAt, DateTime? StartedAt,
    DateTime? CompletedAt, int Items, int Suggestions, int CriticalSuggestions, int DraftOrders, decimal? BacktestWapePercent,
    decimal? RealizedWapePercent, decimal? RealizedBiasPercent, int RealizedDays, string? Error);

// ---------------------------------------------------------------- forecasts
public sealed record ForecastListItemDto(
    Guid StoreId, string StoreName, Guid VariantId, string Sku, string Name, string? Category, string AbcClass, string Method,
    decimal DailyAverage, decimal Next7, decimal Next28, decimal TrendPercent, decimal OnHand, decimal OnOrder, decimal? DaysOfCover,
    DateOnly? StockoutDate, decimal? WapePercent, bool LowConfidence, bool IsIntermittent, DateTime GeneratedAt);

public sealed record ForecastPointDto(DateOnly Date, decimal? Actual, decimal? Forecast, decimal? Low, decimal? High, bool StockOut, string? Event);

public sealed record ForecastDetailDto(
    ForecastListItemDto Summary, IReadOnlyList<ForecastPointDto> Points, decimal DailyStdDev, decimal? BiasPercent, int HistoryDays,
    int StockoutDaysExcluded, IReadOnlyList<string> Explanation, ReorderSuggestionDto? Suggestion);

// ---------------------------------------------------------------- reorder suggestions
public sealed record ReorderSuggestionDto(
    Guid Id, Guid StoreId, string StoreName, Guid VariantId, string Sku, string Name, Guid? SupplierId, string? SupplierName,
    decimal OnHand, decimal OnOrder, int LeadTimeDays, string LeadTimeSource, decimal DemandDuringLeadTime, decimal SafetyStock,
    decimal ReorderPoint, decimal OrderUpTo, decimal SuggestedQuantity, decimal? ApprovedQuantity, decimal UnitCost, decimal OrderValue,
    DateOnly? StockoutDate, ReorderUrgency Urgency, ReorderStatus Status, string Reason, Guid? PurchaseOrderId, string? PurchaseOrderNumber,
    DateTime CreatedAt);

public sealed record UpdateSuggestionRequest([Range(0, double.MaxValue)] decimal? ApprovedQuantity, Guid? SupplierId);

public sealed record DismissSuggestionsRequest([Required, MinLength(1)] List<Guid> Ids, [MaxLength(300)] string? Reason);

/// <summary>Creates one draft PO per supplier and store from the chosen suggestions. Submit = send them into the approval workflows.</summary>
public sealed record CreateOrdersFromSuggestionsRequest([Required, MinLength(1)] List<Guid> SuggestionIds, bool Submit, [MaxLength(500)] string? Notes);

public sealed record CreatedOrdersDto(IReadOnlyList<CreatedOrderDto> Orders, IReadOnlyList<string> Skipped);
public sealed record CreatedOrderDto(Guid PurchaseOrderId, string Number, string SupplierName, Guid StoreId, int Lines, decimal Total, PurchaseOrderStatus Status);

/// <summary>Writes the forecast-based reorder point and order quantity into StockLevels, so Phase 4 low-stock alerts use them.</summary>
public sealed record ApplyReorderLevelsRequest(Guid? StoreId, List<Guid>? VariantIds, bool OnlyAbcA);

public sealed record ApplyReorderLevelsResultDto(int Updated, int Skipped);

// ---------------------------------------------------------------- risks
public sealed record StockoutRiskDto(Guid StoreId, string StoreName, Guid VariantId, string Sku, string Name, string AbcClass, decimal OnHand, decimal OnOrder,
    decimal DailyAverage, DateOnly StockoutDate, int DaysLeft, int LeadTimeDays, bool OrderInTime, decimal LostSalesEstimate);

public sealed record ExpiryRiskDto(Guid StoreId, string StoreName, Guid VariantId, string Sku, string Name, string BatchNo, DateOnly ExpiryDate, int DaysLeft,
    decimal Quantity, decimal ExpectedToSell, decimal AtRiskQuantity, decimal AtRiskValue, string Suggestion);

public sealed record OverstockDto(Guid StoreId, string StoreName, Guid VariantId, string Sku, string Name, decimal OnHand, decimal DailyAverage,
    decimal? DaysOfCover, decimal ExcessQuantity, decimal ExcessValue);

public sealed record TransferSuggestionDto(Guid VariantId, string Sku, string Name, Guid FromStoreId, string FromStore, Guid ToStoreId, string ToStore,
    decimal Quantity, decimal FromDaysOfCover, decimal ToDaysOfCover, DateOnly? ToStockoutDate);

public sealed record ForecastAccuracyDto(IReadOnlyList<ForecastRunDto> Runs, IReadOnlyList<MethodAccuracyDto> ByMethod, IReadOnlyList<ClassAccuracyDto> ByAbcClass);
public sealed record MethodAccuracyDto(string Method, int Items, decimal? AverageWapePercent);
public sealed record ClassAccuracyDto(string AbcClass, int Items, decimal? AverageWapePercent, decimal Next28);

public sealed record ForecastOverviewDto(
    DateTime? LastRunAt, int Items, int StockoutsWithinLeadTime, int OpenSuggestions, decimal OpenSuggestionsValue, int CriticalSuggestions,
    int ExpiryRiskBatches, decimal ExpiryRiskValue, int OverstockItems, decimal OverstockValue, decimal? BacktestWapePercent, decimal? RealizedWapePercent);

public sealed record ExplainRequest(string? Language);
public sealed record ExplanationDto(string Text, bool ByAi);
