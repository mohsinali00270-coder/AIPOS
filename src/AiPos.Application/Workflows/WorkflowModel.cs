using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AiPos.Application.CustomFields;
using AiPos.Application.DTOs;
using AiPos.Domain.Enums;

namespace AiPos.Application.Workflows;

public sealed record ConditionRule(string Field, string Op, string? Value);

/// <summary>All rules must hold AND at least one Any rule (when given) must hold.</summary>
public sealed record ConditionGroup(List<ConditionRule>? All, List<ConditionRule>? Any);

/// <summary>
/// One step. Fields used depend on Type:
/// approval (Title, ApproverRoleNames/Ids, ApproverUserIds, Mode any|all, TimeoutHours, OnTimeout escalate|reject|approve, EscalateToRoleNames),
/// notify (ToRoleNames/Ids, ToUserIds, Channels InApp|Sms|WhatsApp|Email, Title, Message with {placeholders}),
/// setField (Field = custom field key, Value with {placeholders}),
/// webhook (Url, Headers) — runs in the background with retries,
/// wait (Minutes), block (Message; only for "Completing" triggers), createPurchaseDraft (SupplierId optional).
/// Any step may have When: it is skipped when the condition is false.
/// </summary>
public sealed record WorkflowStep(
    string Type,
    string? Name = null,
    ConditionGroup? When = null,
    string? Title = null,
    List<string>? ApproverRoleNames = null,
    List<Guid>? ApproverRoleIds = null,
    List<Guid>? ApproverUserIds = null,
    string? Mode = null,
    int? TimeoutHours = null,
    string? OnTimeout = null,
    List<string>? EscalateToRoleNames = null,
    List<string>? ToRoleNames = null,
    List<Guid>? ToRoleIds = null,
    List<Guid>? ToUserIds = null,
    List<NotificationChannel>? Channels = null,
    string? Message = null,
    string? Field = null,
    string? Value = null,
    string? Url = null,
    Dictionary<string, string>? Headers = null,
    int? Minutes = null,
    Guid? SupplierId = null);

public sealed record WorkflowDefinitionModel(ConditionGroup? Conditions, List<WorkflowStep> Steps);

public static partial class WorkflowRules
{
    public static readonly string[] StepTypes = ["approval", "notify", "setField", "webhook", "wait", "block", "createPurchaseDraft"];
    public static readonly string[] Entities = ["PurchaseOrder", "StockAdjustment", "StockCount", "StockTransfer", "GoodsReceipt", "Sale", "Return", "Customer", "Product", "Stock", "Daily"];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static WorkflowDefinitionModel Parse(string json)
        => JsonSerializer.Deserialize<WorkflowDefinitionModel>(string.IsNullOrWhiteSpace(json) || json == "{}" ? "{\"steps\":[]}" : json, Json)
           ?? new WorkflowDefinitionModel(null, []);

    public static string Serialize(WorkflowDefinitionModel m) => JsonSerializer.Serialize(m, Json);

    public static bool Evaluate(ConditionGroup? group, IReadOnlyDictionary<string, object?> ctx)
    {
        if (group is null) return true;
        if (group.All is { Count: > 0 } && !group.All.All(r => Check(r, ctx))) return false;
        if (group.Any is { Count: > 0 } && !group.Any.Any(r => Check(r, ctx))) return false;
        return true;
    }

    public static bool Check(ConditionRule r, IReadOnlyDictionary<string, object?> ctx) => r.Op switch
    {
        "gte" => !VisibilityRules.IsVisible(new VisibilityRuleDto(r.Field, "lt", r.Value), ctx),
        "lte" => !VisibilityRules.IsVisible(new VisibilityRuleDto(r.Field, "gt", r.Value), ctx),
        _ => VisibilityRules.IsVisible(new VisibilityRuleDto(r.Field, r.Op, r.Value), ctx)
    };

    /// <summary>Explains each rule for test mode.</summary>
    public static IEnumerable<string> Explain(ConditionGroup? group, IReadOnlyDictionary<string, object?> ctx)
    {
        if (group is null) { yield return "No conditions: always runs."; yield break; }
        foreach (var r in group.All ?? []) yield return $"ALL {r.Field} {r.Op} {r.Value} → {Check(r, ctx)} (value: {Format(ctx.GetValueOrDefault(r.Field))})";
        foreach (var r in group.Any ?? []) yield return $"ANY {r.Field} {r.Op} {r.Value} → {Check(r, ctx)} (value: {Format(ctx.GetValueOrDefault(r.Field))})";
    }

    [GeneratedRegex(@"\{([A-Za-z0-9_.]+)\}")]
    private static partial Regex Placeholder();

    /// <summary>Replaces {field} with values from the context; money is shown with 2 decimals.</summary>
    public static string Render(string? template, IReadOnlyDictionary<string, object?> ctx)
        => string.IsNullOrEmpty(template) ? "" : Placeholder().Replace(template, m => ctx.TryGetValue(m.Groups[1].Value, out var v) ? Format(v) : m.Value);

    public static string Format(object? v) => v switch
    {
        null => "",
        decimal d => d.ToString("N2", CultureInfo.InvariantCulture),
        double d => d.ToString("N2", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? ""
    };

    public static List<string> Validate(WorkflowDefinitionModel m, WorkflowTrigger trigger)
    {
        var errors = new List<string>();
        if (m.Steps.Count == 0) errors.Add("Add at least one step.");
        foreach (var rule in (m.Conditions?.All ?? []).Concat(m.Conditions?.Any ?? []))
            if (!IsOp(rule.Op)) errors.Add($"Unknown operator '{rule.Op}'.");

        for (var i = 0; i < m.Steps.Count; i++)
        {
            var s = m.Steps[i];
            var at = $"Step {i + 1} ({s.Type})";
            if (!StepTypes.Contains(s.Type)) { errors.Add($"{at}: unknown type. Use: {string.Join(", ", StepTypes)}."); continue; }
            foreach (var rule in (s.When?.All ?? []).Concat(s.When?.Any ?? []))
                if (!IsOp(rule.Op)) errors.Add($"{at}: unknown operator '{rule.Op}'.");

            switch (s.Type)
            {
                case "approval":
                    if ((s.ApproverRoleNames?.Count ?? 0) + (s.ApproverRoleIds?.Count ?? 0) + (s.ApproverUserIds?.Count ?? 0) == 0)
                        errors.Add($"{at}: choose at least one approver role or user.");
                    if (s.Mode is not (null or "any" or "all")) errors.Add($"{at}: mode must be any or all.");
                    if (s.OnTimeout is not (null or "escalate" or "reject" or "approve")) errors.Add($"{at}: onTimeout must be escalate, reject or approve.");
                    if (trigger == WorkflowTrigger.Completing) errors.Add($"{at}: approvals cannot run in a 'Completing' (blocking) workflow.");
                    break;
                case "notify":
                    if ((s.ToRoleNames?.Count ?? 0) + (s.ToRoleIds?.Count ?? 0) + (s.ToUserIds?.Count ?? 0) == 0)
                        errors.Add($"{at}: choose who to notify.");
                    if (string.IsNullOrWhiteSpace(s.Message)) errors.Add($"{at}: message is required.");
                    break;
                case "setField":
                    if (string.IsNullOrWhiteSpace(s.Field) || !Regex.IsMatch(s.Field, "^[a-z][a-z0-9_]{1,39}$"))
                        errors.Add($"{at}: field must be a custom field key.");
                    break;
                case "webhook":
                    if (!Uri.TryCreate(s.Url, UriKind.Absolute, out var u) || u.Scheme != "https")
                        errors.Add($"{at}: webhook URL must be https.");
                    break;
                case "wait":
                    if (s.Minutes is null or < 1 or > 60 * 24 * 30) errors.Add($"{at}: minutes must be 1 to 43200.");
                    break;
                case "block":
                    if (trigger != WorkflowTrigger.Completing) errors.Add($"{at}: block steps only work with the 'Completing' trigger.");
                    if (string.IsNullOrWhiteSpace(s.Message)) errors.Add($"{at}: message is required.");
                    break;
            }
        }
        return errors;
    }

    private static bool IsOp(string op) => op is "gte" or "lte" || VisibilityRules.IsValidOperator(op);
}

public sealed record WorkflowTemplate(string Key, string Name, string Description, string Entity, WorkflowTrigger Trigger,
    string? ScheduleTime, WorkflowDefinitionModel Model);

/// <summary>Ready-made workflows (WF-08). Role names are resolved per tenant at run time.</summary>
public static class WorkflowTemplates
{
    private static readonly List<string> Owner = ["Owner"];
    private static readonly List<string> Managers = ["Store Manager", "Owner"];

    public static readonly IReadOnlyList<WorkflowTemplate> All =
    [
        new("po-approval", "PO approval above Rs 50,000",
            "Purchase orders over Rs 50,000 need the owner's approval; escalates after 24 hours.",
            "PurchaseOrder", WorkflowTrigger.Submitted, null,
            new(new([new("total", "gt", "50000")], null),
            [
                new("approval", Title: "Approve PO {number} – {supplierName} – Rs {total}", ApproverRoleNames: Owner, Mode: "any",
                    TimeoutHours: 24, OnTimeout: "escalate", EscalateToRoleNames: Owner),
                new("notify", ToRoleNames: Managers, Title: "PO approved", Message: "PO {number} for Rs {total} was approved.")
            ])),

        new("ai-po-approval", "AI purchase orders need a manager",
            "Purchase orders drafted from the demand forecast (source = AI) need a store manager's or the owner's approval before they are sent.",
            "PurchaseOrder", WorkflowTrigger.Submitted, null,
            new(new([new("source", "eq", "Ai")], null),
            [
                new("approval", Title: "Approve AI-suggested PO {number} – {supplierName} – Rs {total} ({lineCount} items)", ApproverRoleNames: Managers, Mode: "any",
                    TimeoutHours: 24, OnTimeout: "escalate", EscalateToRoleNames: Owner),
                new("notify", ToRoleNames: Managers, Title: "AI purchase order approved", Message: "PO {number} for Rs {total} is approved and can be sent to {supplierName}.")
            ])),

        new("refund-alert", "Large refund alert",
            "WhatsApp and in-app alert to the owner when a refund is over Rs 5,000.",
            "Return", WorkflowTrigger.Created, null,
            new(new([new("refundTotal", "gt", "5000")], null),
            [
                new("notify", ToRoleNames: Owner, Channels: [NotificationChannel.InApp, NotificationChannel.WhatsApp],
                    Title: "Large refund", Message: "Refund {number} of Rs {refundTotal} by {userName} at {storeName}. Reason: {reason}")
            ])),

        new("low-stock-po", "Low stock → draft purchase order",
            "When stock falls to the reorder level, add the item to a draft PO for its last supplier and tell the store manager.",
            "Stock", WorkflowTrigger.BelowReorder, null,
            new(null,
            [
                new("createPurchaseDraft"),
                new("notify", ToRoleNames: Managers, Title: "Low stock", Message: "{sku} {name} is at {quantity} (reorder level {reorderLevel}) in {storeName}. Added to draft PO.")
            ])),

        new("big-sale-needs-customer", "Large sales need a customer",
            "Blocks sales over Rs 200,000 that have no customer selected.",
            "Sale", WorkflowTrigger.Completing, null,
            new(new([new("total", "gt", "200000"), new("customerId", "empty", null)], null),
            [
                new("block", Message: "Sales over Rs 200,000 need a customer (name and CNIC/NTN) for tax records.")
            ])),

        new("adjustment-approval", "Stock write-off approval",
            "Stock adjustments that lose more than Rs 10,000 of value need the owner's approval.",
            "StockAdjustment", WorkflowTrigger.Submitted, null,
            new(new([new("valueChange", "lt", "-10000")], null),
            [
                new("approval", Title: "Approve adjustment {number}: Rs {valueChange} ({reason})", ApproverRoleNames: Owner, Mode: "any", TimeoutHours: 48, OnTimeout: "reject")
            ])),

        new("daily-summary", "Daily sales summary to owner",
            "Every day at 21:30 the owner gets today's sales, refunds and cash summary.",
            "Daily", WorkflowTrigger.Schedule, "21:30",
            new(null,
            [
                new("notify", ToRoleNames: Owner, Channels: [NotificationChannel.InApp, NotificationChannel.WhatsApp], Title: "Today's summary",
                    Message: "{date}: {salesCount} sales, Rs {netSales} net, {returnsCount} returns (Rs {refundTotal}), avg bill Rs {averageBasket}.")
            ]))
    ];
}
