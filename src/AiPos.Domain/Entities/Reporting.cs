using AiPos.Domain.Common;

namespace AiPos.Domain.Enums
{
    public enum AiProvider { None = 0, OpenAI = 1, AzureOpenAI = 2, DeepSeek = 3, Anthropic = 4, OpenAICompatible = 5 }

    public enum AiQueryStatus { Answered = 0, Clarify = 1, Unsupported = 2, Failed = 3 }

    public enum ReportFrequency { None = 0, Daily = 1, Weekly = 2 }

    public enum InsightType { Briefing = 0, Anomaly = 1, MarginLeak = 2, StockRisk = 3, SalesDrop = 4 }

    public enum InsightSeverity { Info = 0, Warning = 1, Critical = 2 }
}

namespace AiPos.Domain.Entities
{
    using AiPos.Domain.Enums;

    /// <summary>Per-tenant AI provider (AIG-01). Without a row, the platform defaults from configuration are used.</summary>
    public class AiSettings : TenantEntity
    {
        public bool IsEnabled { get; set; } = true;
        public AiProvider Provider { get; set; }
        public string? Model { get; set; }
        public string? BaseUrl { get; set; }

        /// <summary>API key protected with ASP.NET Data Protection; never returned by the API.</summary>
        public string? EncryptedApiKey { get; set; }

        /// <summary>Tokens per calendar month (AIG-03). 0 = use plan default.</summary>
        public long MonthlyTokenQuota { get; set; }

        /// <summary>Allow customer names/phones to be sent to the AI provider (AIG-02). Off by default.</summary>
        public bool AllowPersonalData { get; set; }

        /// <summary>Local time for the daily owner briefing, "HH:mm".</summary>
        public string BriefingTime { get; set; } = "08:00";
        public DateTime? LastBriefingAt { get; set; }
        public DateTime? LastInsightsRunAt { get; set; }
    }

    /// <summary>Every AI call: feature, excerpts, tokens, latency (AIG-04).</summary>
    public class AiUsageLog : TenantEntity
    {
        public Guid? UserId { get; set; }
        public string? UserName { get; set; }
        public string Feature { get; set; } = default!;      // nl-query, nl-summary, briefing...
        public AiProvider Provider { get; set; }
        public string? Model { get; set; }
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int LatencyMs { get; set; }
        public bool Success { get; set; }
        public string? Error { get; set; }
        public string? PromptExcerpt { get; set; }
        public string? ResponseExcerpt { get; set; }
    }

    /// <summary>A natural-language question and how it was answered (AIR-01..10).</summary>
    public class AiQueryLog : TenantEntity
    {
        public Guid UserId { get; set; }
        public string UserName { get; set; } = default!;
        public Guid ConversationId { get; set; }
        public string Question { get; set; } = default!;
        public string Language { get; set; } = "en";
        public AiQueryStatus Status { get; set; }
        public string? Title { get; set; }
        public string? SpecJson { get; set; }
        public string? Clarification { get; set; }
        public string? Summary { get; set; }
        public int RowCount { get; set; }
        public int TotalTokens { get; set; }
        public int LatencyMs { get; set; }
        public string? Error { get; set; }
        public bool? Helpful { get; set; }
        public string? FeedbackComment { get; set; }
    }

    /// <summary>A report spec saved from the builder or an AI answer; can be pinned and scheduled (AIR-07).</summary>
    public class SavedReport : TenantEntity
    {
        public string Name { get; set; } = default!;
        public string? Description { get; set; }
        public string SpecJson { get; set; } = default!;
        public string? ChartType { get; set; }
        public Guid? OwnerUserId { get; set; }          // null = shared
        public bool PinnedToDashboard { get; set; }
        public int DashboardOrder { get; set; }
        public ReportFrequency Frequency { get; set; }
        public string? ScheduleTime { get; set; }       // local "HH:mm"
        public DayOfWeek? ScheduleDay { get; set; }     // weekly
        public string? RecipientRoleNamesJson { get; set; }
        public string? ChannelsJson { get; set; }
        public DateTime? LastRunAt { get; set; }
        public Guid? SourceQueryId { get; set; }
    }

    /// <summary>Automated finding: anomaly, margin leak, sales drop, stock risk, daily briefing (AII-01..03).</summary>
    public class Insight : TenantEntity
    {
        public InsightType Type { get; set; }
        public InsightSeverity Severity { get; set; }
        public string Key { get; set; } = default!;     // de-duplication key, e.g. "void-rate:cashier1:2026-12-04"
        public string Title { get; set; } = default!;
        public string Body { get; set; } = default!;
        public Guid? StoreId { get; set; }
        public string? Entity { get; set; }
        public Guid? RecordId { get; set; }
        public string? Link { get; set; }
        public string? DataJson { get; set; }
        public DateOnly Date { get; set; }
        public bool IsDismissed { get; set; }
    }
}
