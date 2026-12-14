using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Application.Workflows;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Workflows;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Ai;

public sealed record WorkflowDraftRequest([Required, StringLength(1000, MinimumLength = 10)] string Description, bool Save);

public sealed record WorkflowDraftDto(SaveWorkflowRequest? Draft, string? Explanation, IReadOnlyList<string> Problems, Guid? SavedWorkflowId);

/// <summary>
/// AI workflow builder (12.1 POST /ai/workflow-draft): "If a refund is over Rs 5,000, ask the store manager and tell
/// the owner on WhatsApp" → a workflow definition, validated like a hand-made one. Saved only as an inactive draft:
/// a person reviews, tests and publishes it.
/// </summary>
public sealed partial class AiWorkflowDrafter(AppDbContext db, AiGateway ai, WorkflowAdminService workflows)
{
    [GeneratedRegex(@"\{([A-Za-z0-9_.]+)\}")]
    private static partial Regex Placeholder();

    public async Task<WorkflowDraftDto> DraftAsync(WorkflowDraftRequest r, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().OrderBy(x => x.Name).Select(x => x.Name).ToListAsync(ct);
        var system = Prompt(roles);
        var messages = new List<AiMessage> { new("user", r.Description.Trim()) };

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var reply = await ai.CompleteAsync("workflow-draft", system, messages, json: true, maxTokens: 1500, ct);
            using var doc = AiGateway.ParseJson(reply.Text);
            if (doc is null) { messages.Add(new("assistant", reply.Text)); messages.Add(new("user", "That was not valid JSON. Reply with one JSON object.")); continue; }
            var root = doc.RootElement;
            if (root.TryGetProperty("unsupported", out var un) && un.ValueKind == JsonValueKind.String)
                return new WorkflowDraftDto(null, un.GetString(), ["This cannot be built as a workflow."], null);

            SaveWorkflowRequest? draft = null;
            var problems = new List<string>();
            try { draft = root.GetProperty("workflow").Deserialize<SaveWorkflowRequest>(WorkflowRules.Json); }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { problems.Add("The workflow had a wrong shape: " + ex.Message); }

            if (draft is not null)
            {
                draft = draft with { IsActive = false };
                if (!WorkflowRules.Entities.Contains(draft.Entity)) problems.Add($"Unknown entity '{draft.Entity}'.");
                problems.AddRange(WorkflowRules.Validate(draft.Definition, draft.Trigger));
                var used = draft.Definition.Steps.SelectMany(s => (s.ApproverRoleNames ?? []).Concat(s.ToRoleNames ?? []).Concat(s.EscalateToRoleNames ?? []));
                problems.AddRange(used.Distinct().Where(n => !roles.Contains(n)).Select(n => $"Role '{n}' does not exist."));
            }

            var explanation = root.TryGetProperty("explanation", out var e) ? e.GetString() : null;
            if (problems.Count == 0 && draft is not null)
            {
                Guid? savedId = null;
                if (r.Save) savedId = (await workflows.SaveAsync(null, draft, ct)).Id;
                return new WorkflowDraftDto(draft, explanation, [], savedId);
            }
            if (attempt == 0)
            {
                messages.Add(new("assistant", reply.Text.Length > 4000 ? reply.Text[..4000] : reply.Text));
                messages.Add(new("user", "Fix these problems and reply again with the full JSON: " + string.Join(" ", problems)));
                continue;
            }
            return new WorkflowDraftDto(draft, explanation, problems, null);
        }
        return new WorkflowDraftDto(null, null, ["The AI could not produce a valid workflow. Try describing it more simply."], null);
    }

    private static string Prompt(List<string> roles)
    {
        // Fields and placeholders each document type offers, learned from the built-in templates.
        var fields = WorkflowTemplates.All.GroupBy(t => t.Entity).ToDictionary(g => g.Key, g => g.SelectMany(t =>
                (t.Model.Conditions?.All ?? []).Concat(t.Model.Conditions?.Any ?? []).Select(c => c.Field)
                .Concat(t.Model.Steps.SelectMany(s => Placeholder().Matches($"{s.Title} {s.Message}").Select(m => m.Groups[1].Value))))
            .Distinct().OrderBy(x => x).ToList());

        var sb = new StringBuilder();
        sb.AppendLine("You design approval and notification workflows for a retail POS. Reply with ONE JSON object:");
        sb.AppendLine("""{"workflow":{"name":"...","description":"...","entity":"Sale","trigger":"Completed","isActive":false,"scheduleTime":null,"definition":{"conditions":{"all":[{"field":"total","op":"gt","value":"50000"}],"any":null},"steps":[...]}},"explanation":"one or two sentences"}""");
        sb.AppendLine("""or {"unsupported":"why"} when it cannot be done with the building blocks below.""");
        sb.AppendLine($"Entities: {string.Join(", ", WorkflowRules.Entities)}.");
        sb.AppendLine("Triggers: Created, Updated, Submitted (document sent for approval: PurchaseOrder, StockAdjustment, StockCount), Completed (sale completed, goods received), " +
                      "Completing (before a sale is saved; only 'block' steps), BelowReorder (entity Stock), Schedule (entity Daily, needs scheduleTime HH:mm), Manual.");
        sb.AppendLine("Condition ops: eq, neq, gt, gte, lt, lte, contains, empty, notEmpty, in (comma-separated value). Values are strings.");
        sb.AppendLine("Step types and their fields:");
        sb.AppendLine("- approval: title, approverRoleNames, mode any|all, timeoutHours, onTimeout escalate|reject|approve, escalateToRoleNames");
        sb.AppendLine("- notify: toRoleNames, channels [InApp, WhatsApp, Sms, Email], title, message (may use {placeholders})");
        sb.AppendLine("- setField: field (custom field key, lower_snake_case), value");
        sb.AppendLine("- webhook: url (https), headers");
        sb.AppendLine("- wait: minutes");
        sb.AppendLine("- block: message (Completing trigger only)");
        sb.AppendLine("- createPurchaseDraft: supplierId optional (entity Stock, trigger BelowReorder)");
        sb.AppendLine("Any step may have when: {all:[...], any:[...]}.");
        sb.AppendLine($"Roles that exist (use these names exactly): {string.Join(", ", roles)}.");
        foreach (var (entity, list) in fields) sb.AppendLine($"Known fields for {entity}: {string.Join(", ", list)}.");
        sb.AppendLine("Amounts are in PKR. Keep workflows small and clear. Never invent roles or fields; if a needed field is unknown, say so in explanation.");
        return sb.ToString();
    }
}
