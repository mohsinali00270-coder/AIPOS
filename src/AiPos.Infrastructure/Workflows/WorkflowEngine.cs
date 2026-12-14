using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Application.Workflows;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.CustomFields;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Pos;
using AiPos.Infrastructure.Purchasing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Workflows;

/// <summary>Failed = a workflow broke (e.g. no approver found); callers must not auto-approve the document then.</summary>
public sealed record WorkflowOutcome(int Started, bool WaitingApproval, bool Rejected, bool Failed = false);

/// <summary>Business documents that react when their workflow approves or rejects them.</summary>
public interface IWorkflowRecordHandler
{
    string Entity { get; }
    Task OnApprovedAsync(Guid recordId, Guid? approvedBy, CancellationToken ct);
    Task OnRejectedAsync(Guid recordId, string? comment, CancellationToken ct);
}

/// <summary>
/// Runs published workflow versions (WF-01..11): trigger → conditions → steps. Approval steps pause the instance
/// until decided; wait and webhook steps continue in the background worker; instances keep the version they started on.
/// </summary>
public sealed class WorkflowEngine(
    AppDbContext db,
    ICurrentUser me,
    NotificationService notifications,
    IServiceProvider services,
    IHttpClientFactory httpFactory,
    ILogger<WorkflowEngine> log)
{
    private const int MaxWebhookAttempts = 5;

    // ================================================================== triggering
    public async Task<WorkflowOutcome> TriggerAsync(string entity, WorkflowTrigger trigger, Guid? recordId, string? recordNumber,
        IDictionary<string, object?> context, CancellationToken ct)
    {
        // Phase 7: the same business events feed webhooks, FBR and online shops (outbox, delivered by a worker).
        if (Integrations.IntegrationEvents.NameFor(entity, trigger) is { } eventName)
            await services.GetRequiredService<Integrations.IntegrationEvents>().RaiseAsync(eventName, recordId, recordNumber, context, save: true, ct);

        int started = 0;
        bool waiting = false, rejected = false, failed = false;
        foreach (var (def, version, model) in await LoadActiveAsync(entity, trigger, ct))
        {
            var ctx = BaseContext(context);
            if (!WorkflowRules.Evaluate(model.Conditions, ctx)) continue;
            var inst = await StartAsync(def, version, model, ctx, recordId, recordNumber, ct);
            started++;
            // Read the stored status: a failed step detaches the in-memory instance.
            var status = await db.WorkflowInstances.AsNoTracking().Where(i => i.Id == inst.Id).Select(i => i.Status).FirstAsync(ct);
            waiting |= status == WorkflowInstanceStatus.WaitingApproval;
            rejected |= status == WorkflowInstanceStatus.Rejected;
            failed |= status == WorkflowInstanceStatus.Failed;
        }
        return new WorkflowOutcome(started, waiting, rejected, failed);
    }

    /// <summary>For follow-up events (sale completed, goods received): a workflow problem never breaks the business action.</summary>
    public async Task TriggerSafelyAsync(string entity, WorkflowTrigger trigger, Guid? recordId, string? recordNumber,
        IDictionary<string, object?> context, CancellationToken ct)
    {
        try { await TriggerAsync(entity, trigger, recordId, recordNumber, context, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Workflow trigger {Entity}.{Trigger} failed for {Record}", entity, trigger, recordNumber);
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Synchronous rules: messages from matching "block" steps of "Completing" workflows (e.g. stop a sale).</summary>
    public async Task<IReadOnlyList<string>> CheckBlockingAsync(string entity, IDictionary<string, object?> context, CancellationToken ct)
    {
        var messages = new List<string>();
        foreach (var (_, _, model) in await LoadActiveAsync(entity, WorkflowTrigger.Completing, ct))
        {
            var ctx = BaseContext(context);
            if (!WorkflowRules.Evaluate(model.Conditions, ctx)) continue;
            messages.AddRange(model.Steps.Where(s => s.Type == "block" && WorkflowRules.Evaluate(s.When, ctx)).Select(s => WorkflowRules.Render(s.Message, ctx)));
        }
        return messages;
    }

    public async Task<WorkflowInstance> StartAsync(WorkflowDefinition def, WorkflowVersion version, WorkflowDefinitionModel model,
        Dictionary<string, object?> ctx, Guid? recordId, string? recordNumber, CancellationToken ct)
    {
        var inst = new WorkflowInstance
        {
            DefinitionId = def.Id, VersionId = version.Id, WorkflowName = def.Name, Entity = def.Entity, RecordId = recordId,
            RecordNumber = recordNumber, Status = WorkflowInstanceStatus.Running, StartedAt = DateTime.UtcNow,
            StartedByName = me.UserName ?? "system", ContextJson = WriteContext(ctx)
        };
        db.WorkflowInstances.Add(inst);
        await db.SaveChangesAsync(ct);
        await RunAsync(inst, model, ctx, background: false, ct);
        return inst;
    }

    // ================================================================== running steps
    public async Task RunAsync(WorkflowInstance inst, WorkflowDefinitionModel model, Dictionary<string, object?> ctx, bool background, CancellationToken ct)
    {
        inst.Status = WorkflowInstanceStatus.Running;
        inst.NextRunAt = null;

        while (inst.StepIndex < model.Steps.Count)
        {
            var step = model.Steps[inst.StepIndex];
            var sw = Stopwatch.StartNew();
            try
            {
                if (!WorkflowRules.Evaluate(step.When, ctx))
                {
                    Log(inst, step, "skipped", "Condition not met.", sw);
                    inst.StepIndex++;
                    continue;
                }

                switch (step.Type)
                {
                    case "approval":
                        var title = await CreateApprovalAsync(inst, step, ctx, ct);
                        inst.Status = WorkflowInstanceStatus.WaitingApproval;
                        Log(inst, step, "waiting", title, sw);
                        await SaveAsync(inst, ctx, ct);
                        return;

                    case "notify":
                        var users = await notifications.ResolveUsersAsync(step.ToRoleNames, step.ToRoleIds, step.ToUserIds, ct);
                        await notifications.SendAsync(users, step.Channels ?? [NotificationChannel.InApp],
                            WorkflowRules.Render(step.Title ?? inst.WorkflowName, ctx), WorkflowRules.Render(step.Message, ctx), inst.Entity, inst.RecordId, ct);
                        Log(inst, step, "done", $"Sent to {users.Count} user(s).", sw);
                        break;

                    case "setField":
                        var value = WorkflowRules.Render(step.Value, ctx);
                        Log(inst, step, "done", await SetCustomFieldAsync(inst.Entity, inst.RecordId, step.Field!, value, ct), sw);
                        ctx[step.Field!] = value;
                        break;

                    case "webhook":
                        if (!background)
                        {
                            inst.NextRunAt = DateTime.UtcNow;
                            Log(inst, step, "queued", "Runs in the background.", sw);
                            await SaveAsync(inst, ctx, ct);
                            return;
                        }
                        var (ok, info) = await CallWebhookAsync(inst, step, ctx, ct);
                        if (!ok)
                        {
                            inst.Attempts++;
                            if (inst.Attempts >= MaxWebhookAttempts)
                            {
                                await FailAsync(inst.Id, step, $"Webhook failed {MaxWebhookAttempts} times: {info}", ct);
                                return;
                            }
                            inst.NextRunAt = DateTime.UtcNow.AddMinutes(Math.Pow(2, inst.Attempts)); // 2, 4, 8, 16 min
                            Log(inst, step, "retry", info, sw);
                            await SaveAsync(inst, ctx, ct);
                            return;
                        }
                        inst.Attempts = 0;
                        Log(inst, step, "done", info, sw);
                        break;

                    case "wait":
                        inst.StepIndex++;
                        inst.NextRunAt = DateTime.UtcNow.AddMinutes(step.Minutes ?? 1);
                        Log(inst, step, "waiting", $"Continues at {inst.NextRunAt:u}.", sw);
                        await SaveAsync(inst, ctx, ct);
                        return;

                    case "block":
                        Log(inst, step, "skipped", "Block steps act only before saving (Completing trigger).", sw);
                        break;

                    case "createPurchaseDraft":
                        var message = await services.GetRequiredService<PurchasingService>().AddLowStockToDraftAsync(ctx, step.SupplierId, ct);
                        Log(inst, step, "done", message, sw);
                        break;

                    default:
                        Log(inst, step, "skipped", "Unknown step type.", sw);
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Workflow {Workflow} step {Step} failed", inst.WorkflowName, inst.StepIndex);
                await FailAsync(inst.Id, step, ex.Message, ct);
                return;
            }
            inst.StepIndex++;
        }

        inst.Status = WorkflowInstanceStatus.Completed;
        inst.CompletedAt = DateTime.UtcNow;
        await SaveAsync(inst, ctx, ct);

        if (ctx.ContainsKey("_approved") && inst.RecordId is Guid recordId)
            await RecordApprovedAsync(inst, recordId, ctx, ct);
    }

    // ================================================================== approvals (WF-05/06)
    private async Task<string> CreateApprovalAsync(WorkflowInstance inst, WorkflowStep step, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var roleIds = await notifications.ResolveRoleIdsAsync(step.ApproverRoleNames, step.ApproverRoleIds, ct);
        var escalateIds = await notifications.ResolveRoleIdsAsync(step.EscalateToRoleNames, null, ct);
        if (roleIds.Count == 0 && (step.ApproverUserIds?.Count ?? 0) == 0)
            throw new InvalidOperationException("No approver role or user found for this approval step.");

        var title = WorkflowRules.Render(step.Title ?? $"Approve {inst.Entity} {inst.RecordNumber}", ctx);
        var req = new ApprovalRequest
        {
            InstanceId = inst.Id, StepIndex = inst.StepIndex, Title = title.Length > 300 ? title[..300] : title,
            Details = string.Join("\n", ctx.Where(k => !k.Key.StartsWith('_') && k.Value is not null).Take(30).Select(k => $"{k.Key}: {WorkflowRules.Format(k.Value)}")),
            Entity = inst.Entity, RecordId = inst.RecordId, RecordNumber = inst.RecordNumber, Mode = step.Mode ?? "any",
            ApproverRoleIdsJson = JsonSerializer.Serialize(roleIds), ApproverUserIdsJson = JsonSerializer.Serialize(step.ApproverUserIds ?? []),
            Status = ApprovalStatus.Pending,
            DueAt = step.TimeoutHours is int h and > 0 ? DateTime.UtcNow.AddHours(h) : null,
            OnTimeout = step.TimeoutHours is > 0 ? step.OnTimeout ?? "escalate" : null,
            EscalateToRoleIdsJson = escalateIds.Count > 0 ? JsonSerializer.Serialize(escalateIds) : null
        };
        db.ApprovalRequests.Add(req);
        await services.GetRequiredService<Integrations.IntegrationEvents>().RaiseAsync("approval.requested", req.Id, inst.RecordNumber,
            new Dictionary<string, object?> { ["title"] = req.Title, ["entity"] = inst.Entity, ["documentId"] = inst.RecordId, ["dueAt"] = req.DueAt }, save: false, ct);

        var users = await notifications.ResolveUsersAsync(null, roleIds, step.ApproverUserIds, ct);
        await notifications.SendAsync(users, [NotificationChannel.InApp], "Approval needed", title, nameof(ApprovalRequest), req.Id, ct, $"/approvals/{req.Id}");
        return title;
    }

    public async Task<IReadOnlyList<ApprovalRequestDto>> InboxAsync(bool includeDecided, CancellationToken ct)
    {
        var uid = me.UserId ?? throw new UnauthorizedException("Not signed in.");
        var myRoles = await db.UserRoles.Where(ur => ur.UserId == uid).Select(ur => ur.RoleId).ToListAsync(ct);
        var q = db.ApprovalRequests.AsNoTracking().AsQueryable();
        if (!includeDecided) q = q.Where(a => a.Status == ApprovalStatus.Pending);
        var rows = await q.OrderByDescending(a => a.CreatedAt).Take(500).ToListAsync(ct);
        return rows.Where(a => me.IsOwner || CanDecide(a, uid, myRoles)).Select(ToDto).ToList();
    }

    public async Task<ApprovalRequestDto> GetApprovalAsync(Guid id, CancellationToken ct)
        => ToDto(await db.ApprovalRequests.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Approval", id));

    public async Task<ApprovalRequestDto> DecideAsync(Guid id, bool approve, string? comment, CancellationToken ct)
    {
        var req = await db.ApprovalRequests.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Approval", id);
        if (req.Status != ApprovalStatus.Pending) throw new BadRequestException($"Already {req.Status}.");
        var uid = me.UserId ?? throw new UnauthorizedException("Not signed in.");
        var myRoles = await db.UserRoles.Where(ur => ur.UserId == uid).Select(ur => ur.RoleId).ToListAsync(ct);
        if (!me.IsOwner && !CanDecide(req, uid, myRoles)) throw new ForbiddenException("You are not an approver for this request.");

        if (approve && req.Mode == "all")
        {
            var decisions = string.IsNullOrEmpty(req.DecisionsJson) ? [] : JsonSerializer.Deserialize<List<Decision>>(req.DecisionsJson) ?? [];
            if (decisions.Any(d => d.UserId == uid)) throw new BadRequestException("You have already approved this.");
            decisions.Add(new Decision(uid, me.UserName ?? "", myRoles, DateTime.UtcNow));
            req.DecisionsJson = JsonSerializer.Serialize(decisions);

            var roles = Ids(req.ApproverRoleIdsJson);
            var users = Ids(req.ApproverUserIdsJson);
            var coveredRoles = decisions.SelectMany(d => d.RoleIds).ToHashSet();
            var coveredUsers = decisions.Select(d => d.UserId).ToHashSet();
            if (!roles.All(coveredRoles.Contains) || !users.All(coveredUsers.Contains))
            {
                await db.SaveChangesAsync(ct);
                return ToDto(req);   // still waiting for the others
            }
        }

        await CompleteApprovalAsync(req, approve, uid, me.UserName, comment, ct);
        return ToDto(req);
    }

    private async Task CompleteApprovalAsync(ApprovalRequest req, bool approve, Guid? by, string? byName, string? comment, CancellationToken ct)
    {
        req.Status = approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        req.DecidedBy = by;
        req.DecidedByName = byName ?? "system";
        req.DecidedAt = DateTime.UtcNow;
        req.Comment = comment;

        var inst = await db.WorkflowInstances.FirstAsync(i => i.Id == req.InstanceId, ct);
        var version = await db.WorkflowVersions.AsNoTracking().FirstAsync(v => v.Id == inst.VersionId, ct);
        var model = WorkflowRules.Parse(version.DefinitionJson);
        var ctx = ReadContext(inst.ContextJson);
        db.WorkflowStepLogs.Add(new WorkflowStepLog
        {
            TenantId = inst.TenantId, InstanceId = inst.Id, StepIndex = req.StepIndex, StepType = "approval", At = DateTime.UtcNow,
            Status = approve ? "approved" : "rejected", Message = $"{req.DecidedByName}: {comment}".TrimEnd(' ', ':')
        });

        if (approve)
        {
            ctx["_approved"] = true;
            ctx["_approvedBy"] = by?.ToString();
            ctx["approvedBy"] = req.DecidedByName;
            inst.StepIndex = req.StepIndex + 1;
            await RunAsync(inst, model, ctx, background: false, ct);
            return;
        }

        inst.Status = WorkflowInstanceStatus.Rejected;
        inst.CompletedAt = DateTime.UtcNow;
        await SaveAsync(inst, ctx, ct);
        if (inst.RecordId is Guid recordId && Handler(inst.Entity) is { } handler)
        {
            try { await handler.OnRejectedAsync(recordId, comment, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Reject handler failed for {Entity} {Record}", inst.Entity, recordId);
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task RecordApprovedAsync(WorkflowInstance inst, Guid recordId, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        // Wait until every workflow on this record has finished; any rejection wins.
        var others = await db.WorkflowInstances.AnyAsync(i => i.Id != inst.Id && i.Entity == inst.Entity && i.RecordId == recordId &&
            (i.Status == WorkflowInstanceStatus.WaitingApproval || i.Status == WorkflowInstanceStatus.Rejected ||
             (i.Status == WorkflowInstanceStatus.Running && i.NextRunAt != null)), ct);
        if (others || Handler(inst.Entity) is not { } handler) return;

        Guid? approvedBy = Guid.TryParse(ctx.GetValueOrDefault("_approvedBy")?.ToString(), out var g) ? g : null;
        try { await handler.OnApprovedAsync(recordId, approvedBy, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Approve handler failed for {Entity} {Record}", inst.Entity, recordId);
            db.ChangeTracker.Clear();
            var owners = await notifications.ResolveUsersAsync(["Owner"], null, null, ct);
            await notifications.SendAsync(owners, [NotificationChannel.InApp], "Approved document could not be posted",
                $"{inst.Entity} {inst.RecordNumber} was approved but posting failed: {ex.Message}", inst.Entity, recordId, ct);
        }
    }

    // ================================================================== background processing (worker)
    public async Task ProcessDueAsync(Guid tenantId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        // 1. Waits finished and webhooks to (re)try
        // Ids first: a failing instance clears the change tracker, so each one is loaded fresh.
        var dueIds = await db.WorkflowInstances.Where(i => i.Status == WorkflowInstanceStatus.Running && i.NextRunAt != null && i.NextRunAt <= now)
            .OrderBy(i => i.NextRunAt).Select(i => i.Id).Take(50).ToListAsync(ct);
        foreach (var instanceId in dueIds)
        {
            var inst = await db.WorkflowInstances.FirstAsync(i => i.Id == instanceId, ct);
            var version = await db.WorkflowVersions.AsNoTracking().FirstAsync(v => v.Id == inst.VersionId, ct);
            await RunAsync(inst, WorkflowRules.Parse(version.DefinitionJson), ReadContext(inst.ContextJson), background: true, ct);
        }

        // 2. Approval timeouts: approve, reject or escalate
        var overdueIds = await db.ApprovalRequests.Where(a => a.Status == ApprovalStatus.Pending && a.DueAt != null && a.DueAt <= now)
            .Select(a => a.Id).Take(50).ToListAsync(ct);
        foreach (var approvalId in overdueIds)
        {
            var a = await db.ApprovalRequests.FirstAsync(x => x.Id == approvalId, ct);
            switch (a.OnTimeout)
            {
                case "approve":
                    await CompleteApprovalAsync(a, true, null, "system (timeout)", "Approved automatically after the time limit.", ct);
                    break;
                case "reject":
                    await CompleteApprovalAsync(a, false, null, "system (timeout)", "Rejected automatically after the time limit.", ct);
                    break;
                default:
                    a.DueAt = null;
                    if (a.EscalatedAt is null && a.EscalateToRoleIdsJson is not null)
                    {
                        var extra = Ids(a.EscalateToRoleIdsJson);
                        a.ApproverRoleIdsJson = JsonSerializer.Serialize(Ids(a.ApproverRoleIdsJson).Concat(extra).Distinct());
                        a.EscalatedAt = now;
                        var users = await notifications.ResolveUsersAsync(null, extra, null, ct);
                        await notifications.SendAsync(users, [NotificationChannel.InApp], "Escalated approval", $"Waiting too long: {a.Title}",
                            nameof(ApprovalRequest), a.Id, ct, $"/approvals/{a.Id}");
                    }
                    await db.SaveChangesAsync(ct);
                    break;
            }
        }

        await RunSchedulesAsync(tenantId, ct);
        await CheckLowStockAsync(ct);
    }

    private async Task RunSchedulesAsync(Guid tenantId, CancellationToken ct)
    {
        var defs = await db.WorkflowDefinitions.Where(d => d.IsActive && d.Trigger == WorkflowTrigger.Schedule && d.PublishedVersion != null && d.ScheduleTime != null).ToListAsync(ct);
        if (defs.Count == 0) return;

        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenantId, ct);
        var tz = ShiftService.FindZone(tenant.TimeZone);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);

        foreach (var def in defs)
        {
            if (!TimeOnly.TryParseExact(def.ScheduleTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            var lastLocal = def.LastScheduledRunAt is DateTime last ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(last, DateTimeKind.Utc), tz) : (DateTime?)null;
            if (TimeOnly.FromDateTime(localNow) < at || lastLocal?.Date == localNow.Date) continue;

            def.LastScheduledRunAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            var version = await db.WorkflowVersions.AsNoTracking().FirstAsync(v => v.DefinitionId == def.Id && v.Version == def.PublishedVersion, ct);
            var model = WorkflowRules.Parse(version.DefinitionJson);
            var ctx = BaseContext(await DailySummaryAsync(tz, DateOnly.FromDateTime(localNow), ct));
            if (WorkflowRules.Evaluate(model.Conditions, ctx))
                await StartAsync(def, version, model, ctx, null, localNow.ToString("yyyy-MM-dd"), ct);
        }
    }

    private async Task<Dictionary<string, object?>> DailySummaryAsync(TimeZoneInfo tz, DateOnly date, CancellationToken ct)
    {
        var from = TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), tz);
        var to = from.AddDays(1);
        SaleStatus[] counted = [SaleStatus.Completed, SaleStatus.PartiallyReturned, SaleStatus.Returned];
        var sales = await db.Sales.Where(s => s.CompletedAt >= from && s.CompletedAt < to && counted.Contains(s.Status))
            .GroupBy(_ => 1).Select(g => new { Count = g.Count(), Net = g.Sum(s => s.Total) }).FirstOrDefaultAsync(ct);
        var returns = await db.SaleReturns.Where(r => r.Date >= from && r.Date < to && !r.IsVoid)
            .GroupBy(_ => 1).Select(g => new { Count = g.Count(), Total = g.Sum(r => r.RefundTotal) }).FirstOrDefaultAsync(ct);
        var count = sales?.Count ?? 0;
        var net = sales?.Net ?? 0;
        return new Dictionary<string, object?>
        {
            ["date"] = date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture), ["salesCount"] = count, ["netSales"] = net,
            ["returnsCount"] = returns?.Count ?? 0, ["refundTotal"] = returns?.Total ?? 0m,
            ["averageBasket"] = count > 0 ? Math.Round(net / count, 2) : 0m
        };
    }

    private async Task CheckLowStockAsync(CancellationToken ct)
    {
        if (!await db.WorkflowDefinitions.AnyAsync(d => d.IsActive && d.Entity == "Stock" && d.Trigger == WorkflowTrigger.BelowReorder && d.PublishedVersion != null, ct))
            return;

        var cutoff = DateTime.UtcNow.AddHours(-24);
        var low = await db.StockLevels.AsNoTracking()
            .Where(l => l.ReorderLevel > 0 && l.Quantity <= l.ReorderLevel && (l.LastLowStockAlertAt == null || l.LastLowStockAlertAt < cutoff))
            .Take(50).ToListAsync(ct);

        foreach (var l in low)
        {
            DateTime? now = DateTime.UtcNow;
            await db.StockLevels.Where(x => x.Id == l.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastLowStockAlertAt, now), ct);
            var v = await db.ProductVariants.AsNoTracking().Where(x => x.Id == l.VariantId)
                .Select(x => new { x.Sku, Name = x.Name == null ? x.Product.Name : x.Product.Name + " " + x.Name }).FirstOrDefaultAsync(ct);
            var store = await db.Stores.AsNoTracking().Where(s => s.Id == l.StoreId).Select(s => s.Name).FirstOrDefaultAsync(ct);
            if (v is null) continue;
            await TriggerSafelyAsync("Stock", WorkflowTrigger.BelowReorder, l.VariantId, v.Sku, new Dictionary<string, object?>
            {
                ["variantId"] = l.VariantId.ToString(), ["storeId"] = l.StoreId.ToString(), ["storeName"] = store, ["sku"] = v.Sku, ["name"] = v.Name,
                ["quantity"] = l.Quantity, ["reorderLevel"] = l.ReorderLevel, ["reorderQuantity"] = l.ReorderQuantity
            }, ct);
        }
    }

    // ================================================================== test mode (WF-03)
    public WorkflowTestResultDto Test(WorkflowDefinitionModel model, WorkflowTrigger trigger, Dictionary<string, JsonElement> sample)
    {
        var ctx = BaseContext(sample.ToDictionary(k => k.Key, k => ToObject(k.Value)));
        var errors = WorkflowRules.Validate(model, trigger);
        var wouldRun = WorkflowRules.Evaluate(model.Conditions, ctx);
        var steps = new List<string>();
        for (var i = 0; i < model.Steps.Count; i++)
        {
            var s = model.Steps[i];
            var runs = wouldRun && WorkflowRules.Evaluate(s.When, ctx);
            var detail = s.Type switch
            {
                "approval" => $"asks {string.Join(", ", s.ApproverRoleNames ?? [])} to approve \"{WorkflowRules.Render(s.Title, ctx)}\" (mode {s.Mode ?? "any"})",
                "notify" => $"tells {string.Join(", ", s.ToRoleNames ?? [])} via {string.Join("/", s.Channels ?? [NotificationChannel.InApp])}: \"{WorkflowRules.Render(s.Message, ctx)}\"",
                "setField" => $"sets {s.Field} = \"{WorkflowRules.Render(s.Value, ctx)}\"",
                "webhook" => $"POSTs to {s.Url}",
                "wait" => $"waits {s.Minutes} min",
                "block" => $"blocks with \"{WorkflowRules.Render(s.Message, ctx)}\"",
                "createPurchaseDraft" => "adds the item to a draft purchase order",
                _ => "unknown"
            };
            steps.Add($"{i + 1}. {(runs ? "RUN" : "SKIP")} {s.Type}: {detail}");
        }
        return new WorkflowTestResultDto(wouldRun, WorkflowRules.Explain(model.Conditions, ctx).ToList(), steps, errors);
    }

    // ================================================================== step helpers
    private async Task<string> SetCustomFieldAsync(string entity, Guid? recordId, string key, string value, CancellationToken ct)
    {
        if (recordId is not Guid id) return "No record to update.";
        if (!Enum.TryParse<CustomFieldEntity>(entity, out var e) || !CustomFieldAdminService.Tables.TryGetValue(e, out var table))
            return $"{entity} has no custom fields; skipped.";
        var def = await db.FieldDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Entity == e && f.Key == key, ct);
        if (def is null) return $"Unknown field '{key}'.";

        var (normalized, error) = services.GetRequiredService<ICustomFieldService>().Normalize(def, JsonSerializer.SerializeToElement(value));
        if (error is not null) return $"Value rejected: {error}";

        // Key is a validated field key, table comes from a fixed map.
        var path = $"$.{def.Key}";
        object? param = normalized?.ValueKind switch
        {
            null => null,
            JsonValueKind.Number => normalized.Value.GetDecimal(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Array => normalized.Value.GetRawText(),
            _ => normalized.Value.GetString()
        };
        var valueSql = normalized?.ValueKind == JsonValueKind.Array ? "JSON_QUERY({0})" : "{0}";
        await db.Database.ExecuteSqlRawAsync(
            $"UPDATE [{table}] SET CustomFields = JSON_MODIFY(ISNULL(CustomFields, N'{{{{}}}}'), '{path}', {valueSql}), UpdatedAt = SYSUTCDATETIME() " +
            "WHERE Id = {1} AND TenantId = {2}",
            [param ?? DBNull.Value, id, me.TenantId!.Value], ct);
        return $"{def.Label} = {value}";
    }

    private async Task<(bool Ok, string Info)> CallWebhookAsync(WorkflowInstance inst, WorkflowStep step, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        try
        {
            var uri = new Uri(step.Url!);
            if (!await IsPublicHostAsync(uri.Host, ct)) return (false, "Webhook host resolves to a private address; blocked.");

            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = JsonContent.Create(new
                {
                    workflow = inst.WorkflowName, instanceId = inst.Id, entity = inst.Entity, recordId = inst.RecordId, recordNumber = inst.RecordNumber,
                    context = ctx.Where(k => !k.Key.StartsWith('_')).ToDictionary(k => k.Key, k => k.Value)
                })
            };
            foreach (var (k, v) in step.Headers ?? new Dictionary<string, string>()) request.Headers.TryAddWithoutValidation(k, WorkflowRules.Render(v, ctx));

            using var response = await httpFactory.CreateClient("workflows").SendAsync(request, ct);
            return (response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or SocketException)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>Blocks webhooks to loopback, private and link-local addresses (SSRF protection).</summary>
    private static Task<bool> IsPublicHostAsync(string host, CancellationToken ct) => Integrations.NetworkGuard.IsPublicHostAsync(host, ct);

    private async Task FailAsync(Guid instanceId, WorkflowStep step, string message, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var inst = await db.WorkflowInstances.FirstAsync(i => i.Id == instanceId, ct);
        inst.Status = WorkflowInstanceStatus.Failed;
        inst.Error = message.Length > 1000 ? message[..1000] : message;
        inst.CompletedAt = DateTime.UtcNow;
        db.WorkflowStepLogs.Add(new WorkflowStepLog { TenantId = inst.TenantId, InstanceId = inst.Id, StepIndex = inst.StepIndex, StepType = step.Type, Status = "failed", Message = inst.Error, At = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);

        var owners = await notifications.ResolveUsersAsync(["Owner"], null, null, ct);
        await notifications.SendAsync(owners, [NotificationChannel.InApp], "Workflow failed", $"{inst.WorkflowName} ({inst.RecordNumber}): {inst.Error}", nameof(WorkflowInstance), inst.Id, ct);
    }

    private void Log(WorkflowInstance inst, WorkflowStep step, string status, string? message, Stopwatch sw)
        => db.WorkflowStepLogs.Add(new WorkflowStepLog
        {
            TenantId = inst.TenantId, InstanceId = inst.Id, StepIndex = inst.StepIndex, StepType = step.Type, Status = status,
            Message = message is { Length: > 1000 } ? message[..1000] : message, DurationMs = (int)sw.ElapsedMilliseconds, At = DateTime.UtcNow
        });

    private async Task SaveAsync(WorkflowInstance inst, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        inst.ContextJson = WriteContext(ctx);
        await db.SaveChangesAsync(ct);
    }

    private async Task<List<(WorkflowDefinition Def, WorkflowVersion Version, WorkflowDefinitionModel Model)>> LoadActiveAsync(
        string entity, WorkflowTrigger trigger, CancellationToken ct)
    {
        var defs = await db.WorkflowDefinitions.AsNoTracking()
            .Where(d => d.IsActive && d.Entity == entity && d.Trigger == trigger && d.PublishedVersion != null).ToListAsync(ct);
        if (defs.Count == 0) return [];
        var ids = defs.Select(d => d.Id).ToList();
        var versions = await db.WorkflowVersions.AsNoTracking()
            .Where(v => ids.Contains(v.DefinitionId) && db.WorkflowDefinitions.Any(d => d.Id == v.DefinitionId && d.PublishedVersion == v.Version))
            .ToListAsync(ct);
        return defs.Select(d => (d, versions.FirstOrDefault(v => v.DefinitionId == d.Id)))
            .Where(x => x.Item2 is not null)
            .Select(x => (x.d, x.Item2!, WorkflowRules.Parse(x.Item2!.DefinitionJson)))
            .ToList();
    }

    private IWorkflowRecordHandler? Handler(string entity) => services.GetServices<IWorkflowRecordHandler>().FirstOrDefault(h => h.Entity == entity);

    private Dictionary<string, object?> BaseContext(IDictionary<string, object?> context)
    {
        var ctx = new Dictionary<string, object?>(context, StringComparer.Ordinal)
        {
            ["userName"] = context.TryGetValue("userName", out var u) && u is not null ? u : me.UserName ?? "system",
            ["now"] = DateTime.UtcNow
        };
        return ctx;
    }

    private static bool CanDecide(ApprovalRequest a, Guid userId, List<Guid> myRoles)
        => Ids(a.ApproverUserIdsJson).Contains(userId) || Ids(a.ApproverRoleIdsJson).Intersect(myRoles).Any();

    private static List<Guid> Ids(string? json) => string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<Guid>>(json) ?? [];

    private static string WriteContext(Dictionary<string, object?> ctx) => JsonSerializer.Serialize(ctx);

    public static Dictionary<string, object?> ReadContext(string json)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(string.IsNullOrWhiteSpace(json) ? "{}" : json) ?? new Dictionary<string, JsonElement>();
        return raw.ToDictionary(k => k.Key, k => ToObject(k.Value), StringComparer.Ordinal);
    }

    public static object? ToObject(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.TryGetDecimal(out var d) ? d : (object)v.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => v.GetRawText()
    };

    public static ApprovalRequestDto ToDto(ApprovalRequest a) => new(a.Id, a.Title, a.Details, a.Entity, a.RecordId, a.RecordNumber, a.Mode,
        a.Status, a.CreatedAt, a.DueAt, a.EscalatedAt is not null, a.DecidedByName, a.DecidedAt, a.Comment, a.InstanceId);

    private sealed record Decision(Guid UserId, string UserName, List<Guid> RoleIds, DateTime At);
}
