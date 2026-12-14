using AiPos.Domain.Common;

namespace AiPos.Domain.Entities;

public enum ForecastRunStatus { Queued = 0, Running = 1, Completed = 2, Failed = 3 }
public enum ReorderStatus { Open = 0, Ordered = 1, Dismissed = 2, Expired = 3 }
public enum ReorderUrgency { Normal = 0, High = 1, Critical = 2 }

/// <summary>Per-tenant settings for forecasting and reordering (Phase 6).</summary>
public class ForecastSettings : TenantEntity
{
    /// <summary>Chance of not running out during a replenishment cycle, e.g. 95 (%). Drives safety stock.</summary>
    public decimal ServiceLevelPercent { get; set; } = 95;

    /// <summary>How often orders are placed for an item (days). Order covers lead time + this.</summary>
    public int ReviewPeriodDays { get; set; } = 7;

    public int HorizonDays { get; set; } = 28;
    public int HistoryDays { get; set; } = 365;

    /// <summary>Used when the supplier has no lead time and none can be learned from deliveries.</summary>
    public int DefaultLeadTimeDays { get; set; } = 7;

    /// <summary>Stock covering more than this many days is reported as overstock.</summary>
    public int OverstockDays { get; set; } = 90;

    /// <summary>Local time for the nightly run, "HH:mm".</summary>
    public string RunTime { get; set; } = "02:00";

    /// <summary>After the nightly run, turn critical suggestions into draft purchase orders (source = AI).</summary>
    public bool AutoDraftPurchaseOrders { get; set; }

    /// <summary>Also submit those drafts, so they go through the purchase-order approval workflows.</summary>
    public bool AutoSubmitDrafts { get; set; }

    /// <summary>Write the reason for each suggestion with the AI (plain text is used otherwise).</summary>
    public bool UseAiExplanations { get; set; } = true;

    public DateTime? LastRunAt { get; set; }
}

/// <summary>A period with unusual demand: Ramadan, Eid, school opening, a local mela. Applied to forecasts and removed from history.</summary>
public class ForecastEvent : TenantEntity
{
    public string Name { get; set; } = default!;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }

    /// <summary>+40 = 40% more demand than usual, -30 = 30% less.</summary>
    public decimal UpliftPercent { get; set; }

    /// <summary>Null = all items.</summary>
    public Guid? CategoryId { get; set; }

    /// <summary>Null = all stores.</summary>
    public Guid? StoreId { get; set; }
}

/// <summary>Supplier terms for one item: preferred supplier, pack size, minimum order, own lead time.</summary>
public class ProductSupplier : TenantEntity
{
    public Guid VariantId { get; set; }
    public Guid SupplierId { get; set; }
    public Supplier Supplier { get; set; } = default!;
    public bool IsPreferred { get; set; }
    public string? SupplierSku { get; set; }
    public decimal? LastCost { get; set; }
    public decimal MinOrderQuantity { get; set; }

    /// <summary>Orders are rounded up to whole packs (e.g. carton of 24).</summary>
    public decimal PackSize { get; set; } = 1;

    public int? LeadTimeDays { get; set; }
}

/// <summary>Latest demand forecast for one item in one store. One row per store + item, replaced by every run.</summary>
public class ItemForecast : TenantEntity
{
    public Guid StoreId { get; set; }
    public Guid VariantId { get; set; }
    public Guid? RunId { get; set; }
    public DateTime GeneratedAt { get; set; }
    public DateOnly StartDate { get; set; }

    /// <summary>moving-average | seasonal | holt | croston | none</summary>
    public string Method { get; set; } = default!;

    public int HistoryDays { get; set; }
    public int StockoutDaysExcluded { get; set; }

    /// <summary>JSON arrays of daily values from StartDate: forecast, low and high (80% band).</summary>
    public string DailyJson { get; set; } = "[]";
    public string LowJson { get; set; } = "[]";
    public string HighJson { get; set; } = "[]";

    public decimal DailyAverage { get; set; }
    public decimal DailyStdDev { get; set; }
    public decimal Next7 { get; set; }
    public decimal Next28 { get; set; }

    /// <summary>Change of the recent level vs the level 4 weeks earlier, %.</summary>
    public decimal TrendPercent { get; set; }

    /// <summary>Back-test error (weighted absolute % error on the last 14 days of history). Null when history is too short.</summary>
    public decimal? WapePercent { get; set; }
    public decimal? BiasPercent { get; set; }

    public bool IsIntermittent { get; set; }
    public bool LowConfidence { get; set; }

    /// <summary>A = top 80% of revenue, B = next 15%, C = rest (per store, last 90 days).</summary>
    public string AbcClass { get; set; } = "C";

    public decimal OnHand { get; set; }
    public decimal OnOrder { get; set; }
    public decimal? DaysOfCover { get; set; }
    public DateOnly? StockoutDate { get; set; }

    // Replenishment parameters from this forecast (used by suggestions and "apply reorder levels")
    public Guid? SupplierId { get; set; }
    public int LeadTimeDays { get; set; }
    public decimal SafetyStock { get; set; }
    public decimal ReorderPoint { get; set; }
    public decimal OrderUpTo { get; set; }
}

/// <summary>"Order X of this item now" — produced by each forecast run (6.3).</summary>
public class ReorderSuggestion : TenantEntity
{
    public Guid RunId { get; set; }
    public Guid StoreId { get; set; }
    public Guid VariantId { get; set; }
    public Guid? SupplierId { get; set; }
    public decimal OnHand { get; set; }
    public decimal OnOrder { get; set; }
    public int LeadTimeDays { get; set; }
    public string LeadTimeSource { get; set; } = "default";
    public decimal DemandDuringLeadTime { get; set; }
    public decimal SafetyStock { get; set; }
    public decimal ReorderPoint { get; set; }
    public decimal OrderUpTo { get; set; }
    public decimal SuggestedQuantity { get; set; }

    /// <summary>Quantity actually used (user may edit before ordering).</summary>
    public decimal? ApprovedQuantity { get; set; }

    public decimal UnitCost { get; set; }
    public DateOnly? StockoutDate { get; set; }
    public ReorderUrgency Urgency { get; set; }
    public ReorderStatus Status { get; set; }
    public string Reason { get; set; } = default!;
    public Guid? PurchaseOrderId { get; set; }
    public string? DismissReason { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecidedByName { get; set; }
}

/// <summary>One forecasting run: nightly or started by a user.</summary>
public class ForecastRun : TenantEntity
{
    public ForecastRunStatus Status { get; set; }
    public Guid? StoreId { get; set; }
    public string TriggeredBy { get; set; } = default!;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int Items { get; set; }
    public int Suggestions { get; set; }
    public int CriticalSuggestions { get; set; }
    public int DraftOrders { get; set; }

    /// <summary>Average back-test WAPE of items with enough history.</summary>
    public decimal? BacktestWapePercent { get; set; }

    /// <summary>How the previous run's forecasts did against real sales since then.</summary>
    public decimal? RealizedWapePercent { get; set; }
    public decimal? RealizedBiasPercent { get; set; }
    public int RealizedDays { get; set; }

    public string? Error { get; set; }
}
