using System.ComponentModel.DataAnnotations;
using AiPos.Domain.Enums;

namespace AiPos.Application.DTOs;

// ============================================================ query spec (built by the UI or by the AI — never SQL)
/// <summary>Preset: today, yesterday, last7days, last30days, last90days, thisWeek, lastWeek, thisMonth, lastMonth, thisYear, lastYear, all. Or From/To (local dates).</summary>
public sealed record TimeRangeSpec(string? Preset, DateOnly? From, DateOnly? To);

/// <summary>Op: eq, neq, in, notIn, contains, gt, gte, lt, lte, between. Field = a dimension key (filters) or a measure key (having).</summary>
public sealed record FilterSpec([Required] string Field, [Required] string Op, string? Value, List<string>? Values);

public sealed record SortSpec([Required] string By, bool Desc);

/// <summary>Compare: previousPeriod | lastYear (adds "_prev" and "_change" columns).</summary>
public sealed record QuerySpec(
    [Required] string Dataset,
    [Required, MinLength(1)] List<string> Measures,
    List<string>? Dimensions,
    List<FilterSpec>? Filters,
    List<FilterSpec>? Having,
    TimeRangeSpec? TimeRange,
    List<Guid>? StoreIds,
    List<SortSpec>? Sort,
    [Range(1, 1000)] int? Limit,
    string? Compare);

public sealed record ReportColumnDto(string Key, string Label, string Kind, string Format);

/// <summary>Type: kpi, line, bar, pie, table.</summary>
public sealed record ChartSuggestionDto(string Type, string? X, IReadOnlyList<string> Y);

public sealed record ReportResultDto(
    string Title,
    IReadOnlyList<ReportColumnDto> Columns,
    IReadOnlyList<object?[]> Rows,
    IReadOnlyDictionary<string, object?> Totals,
    QuerySpec? Spec,
    ChartSuggestionDto Chart,
    IReadOnlyList<string> Explain,
    bool Truncated,
    int ElapsedMs,
    DateOnly? From,
    DateOnly? To);

public sealed record SemanticFieldDto(string Key, string Label, string Format, bool Personal, bool NeedsCost);

public sealed record SemanticDatasetDto(string Key, string Label, string Description, bool HasDate,
    IReadOnlyList<SemanticFieldDto> Dimensions, IReadOnlyList<SemanticFieldDto> Measures);

public sealed record StandardReportDto(string Key, string Name, string Category, string Description);

public sealed record RunReportRequest(TimeRangeSpec? TimeRange, Guid? StoreId, int? Limit);

public sealed record ExportRequest([Required] QuerySpec Spec, [Required, RegularExpression("^(xlsx|csv|pdf)$")] string Format, string? Title);

// ============================================================ saved & scheduled reports
public sealed record SavedReportDto(
    Guid Id, string Name, string? Description, QuerySpec Spec, string? ChartType, bool IsShared, bool IsMine, bool PinnedToDashboard,
    int DashboardOrder, ReportFrequency Frequency, string? ScheduleTime, DayOfWeek? ScheduleDay, IReadOnlyList<string> RecipientRoleNames,
    IReadOnlyList<NotificationChannel> Channels, DateTime? LastRunAt);

public sealed record SaveReportRequest(
    [Required, StringLength(150)] string Name,
    [StringLength(500)] string? Description,
    [Required] QuerySpec Spec,
    [StringLength(10)] string? ChartType,
    bool IsShared,
    bool PinnedToDashboard,
    int DashboardOrder,
    ReportFrequency Frequency,
    [RegularExpression(@"^([01]\d|2[0-3]):[0-5]\d$")] string? ScheduleTime,
    DayOfWeek? ScheduleDay,
    List<string>? RecipientRoleNames,
    List<NotificationChannel>? Channels);

// ============================================================ dashboard
public sealed record KpiDto(string Key, string Label, decimal? Value, decimal? Previous, decimal? ChangePercent, string Format);

public sealed record DashboardDto(
    DateOnly Date, Guid? StoreId, IReadOnlyList<KpiDto> Kpis, ReportResultDto Trend, ReportResultDto ByHour, ReportResultDto TopItems,
    ReportResultDto Payments, int LowStockItems, int ExpiringSoon, int PendingApprovals, int OpenShifts, int OpenInsights,
    decimal? Receivables, decimal? Payables, IReadOnlyList<PinnedReportDto> Pinned);

public sealed record PinnedReportDto(Guid Id, string Name, string? ChartType, ReportResultDto? Result, string? Error);

// ============================================================ AI
public sealed record AiQuestionRequest(
    [Required, StringLength(500, MinimumLength = 3)] string Question,
    Guid? ConversationId,
    [StringLength(10)] string? Language,
    Guid? StoreId);

public sealed record AiAnswerDto(
    Guid QueryId, Guid ConversationId, AiQueryStatus Status, string? Clarification, string? Title, string? Summary,
    ReportResultDto? Result, string? Error);

public sealed record AiFeedbackRequest(bool Helpful, [StringLength(500)] string? Comment);

public sealed record AiHistoryItemDto(Guid Id, Guid ConversationId, DateTime At, string Question, AiQueryStatus Status, string? Title,
    string? Summary, int RowCount, bool? Helpful);

public sealed record AiSettingsDto(
    bool IsEnabled, AiProvider Provider, string? Model, string? BaseUrl, bool HasApiKey, long MonthlyTokenQuota, bool AllowPersonalData,
    string BriefingTime, bool UsingPlatformDefault);

public sealed record SaveAiSettingsRequest(
    bool IsEnabled,
    AiProvider Provider,
    [StringLength(100)] string? Model,
    [Url, StringLength(300)] string? BaseUrl,
    [StringLength(300)] string? ApiKey,
    [Range(0, long.MaxValue)] long MonthlyTokenQuota,
    bool AllowPersonalData,
    [RegularExpression(@"^([01]\d|2[0-3]):[0-5]\d$")] string BriefingTime);

public sealed record AiUsageByFeatureDto(string Feature, int Calls, long Tokens);

public sealed record AiUsageDto(string Month, long TokensUsed, long Quota, int Calls, int Failures, IReadOnlyList<AiUsageByFeatureDto> ByFeature);

// ============================================================ insights
public sealed record InsightDto(Guid Id, InsightType Type, InsightSeverity Severity, string Title, string Body, Guid? StoreId,
    string? Entity, Guid? RecordId, string? Link, DateOnly Date, bool IsDismissed, DateTime CreatedAt);

public sealed record TopMoverDto(string Sku, string Name, decimal Quantity, decimal NetSales);

public sealed record BriefingDto(
    DateOnly Date, decimal NetSales, int Transactions, decimal AverageBasket, decimal UsualNetSales, decimal? ChangeVsUsualPercent,
    IReadOnlyList<TopMoverDto> TopItems, int LowStockItems, int ExpiringIn7Days, int OpenAnomalies, int PendingApprovals,
    decimal Receivables, decimal? GrossProfit, string Narrative, bool NarrativeByAi);

public sealed record BasketPairDto(Guid VariantA, string SkuA, string NameA, Guid VariantB, string SkuB, string NameB,
    int Together, decimal Support, decimal Confidence, decimal Lift);

public sealed record UpsellRequest([Required, MinLength(1)] List<Guid> VariantIds, Guid? StoreId, [Range(1, 10)] int? Take);

public sealed record UpsellSuggestionDto(Guid VariantId, string Sku, string Name, decimal Price, decimal Confidence, string BecauseOf);

public sealed record SegmentMemberDto(Guid CustomerId, string Name, string? Phone, int RecencyDays, int Frequency, decimal Monetary);

public sealed record CustomerSegmentDto(string Segment, string Description, int Count, IReadOnlyList<SegmentMemberDto> Customers);

public sealed record PriceSuggestionDto(Guid VariantId, string Sku, string Name, decimal Cost, decimal Price, decimal? CurrentMarginPercent,
    decimal SuggestedPrice, decimal SuggestedMarginPercent, decimal SoldLast30Days);
