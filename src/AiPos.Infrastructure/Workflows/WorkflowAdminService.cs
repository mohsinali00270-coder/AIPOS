using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Application.Workflows;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Inventory;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Purchasing;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Workflows;

/// <summary>Designer back end: drafts, validation, publish/version (WF-01..03, 07, 08).</summary>
public sealed class WorkflowAdminService(AppDbContext db, ICurrentUser me, WorkflowEngine engine)
{
    public async Task<IReadOnlyList<WorkflowDto>> ListAsync(string? entity, CancellationToken ct)
    {
        var q = db.WorkflowDefinitions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(entity)) q = q.Where(d => d.Entity == entity);
        var defs = await q.OrderBy(d => d.Entity).ThenBy(d => d.Name).ToListAsync(ct);
        var published = await PublishedJsonAsync(defs.Select(d => d.Id).ToList(), ct);
        return defs.Select(d => ToDto(d, published.GetValueOrDefault(d.Id))).ToList();
    }

    public async Task<WorkflowDto> GetAsync(Guid id, CancellationToken ct)
    {
        var d = await db.WorkflowDefinitions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Workflow", id);
        return ToDto(d, (await PublishedJsonAsync([id], ct)).GetValueOrDefault(id));
    }

    public async Task<WorkflowDto> SaveAsync(Guid? id, SaveWorkflowRequest r, CancellationToken ct)
    {
        if (!WorkflowRules.Entities.Contains(r.Entity)) throw new BadRequestException($"Entity must be one of: {string.Join(", ", WorkflowRules.Entities)}.");
        if (r.Trigger == WorkflowTrigger.Schedule && r.ScheduleTime is null) throw new BadRequestException("Set a daily time (HH:mm) for a scheduled workflow.");
        var errors = WorkflowRules.Validate(r.Definition, r.Trigger);
        if (errors.Count > 0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["definition"] = errors.ToArray() });

        var d = id is Guid wid ? await db.WorkflowDefinitions.FirstOrDefaultAsync(x => x.Id == wid, ct) ?? throw new NotFoundException("Workflow", wid) : new WorkflowDefinition();
        d.Name = r.Name.Trim();
        d.Description = r.Description;
        d.Entity = r.Entity;
        d.Trigger = r.Trigger;
        d.IsActive = r.IsActive;
        d.ScheduleTime = r.ScheduleTime;
        d.DraftJson = WorkflowRules.Serialize(r.Definition);
        if (id is null) db.WorkflowDefinitions.Add(d);
        await db.SaveChangesAsync(ct);
        return await GetAsync(d.Id, ct);
    }

    /// <summary>Publishes the draft as a new version. Running instances keep the version they started with (WF-02).</summary>
    public async Task<WorkflowDto> PublishAsync(Guid id, CancellationToken ct)
    {
        var d = await db.WorkflowDefinitions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Workflow", id);
        var model = WorkflowRules.Parse(d.DraftJson);
        var errors = WorkflowRules.Validate(model, d.Trigger);
        if (errors.Count > 0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["definition"] = errors.ToArray() });

        // Role names must exist in this tenant, otherwise approvals would go nowhere.
        var names = model.Steps.SelectMany(s => (s.ApproverRoleNames ?? []).Concat(s.ToRoleNames ?? []).Concat(s.EscalateToRoleNames ?? [])).Distinct().ToList();
        var known = await db.Roles.Where(r => names.Contains(r.Name)).Select(r => r.Name).ToListAsync(ct);
        var unknown = names.Except(known).ToList();
        if (unknown.Count > 0) throw new BadRequestException($"Unknown role(s): {string.Join(", ", unknown)}.");

        var next = (d.PublishedVersion ?? 0) + 1;
        db.WorkflowVersions.Add(new WorkflowVersion
        {
            DefinitionId = d.Id, Version = next, DefinitionJson = d.DraftJson, PublishedAt = DateTime.UtcNow, PublishedByName = me.UserName ?? ""
        });
        d.PublishedVersion = next;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var d = await db.WorkflowDefinitions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Workflow", id);
        if (await db.WorkflowInstances.AnyAsync(i => i.DefinitionId == id && (i.Status == WorkflowInstanceStatus.WaitingApproval || i.Status == WorkflowInstanceStatus.Running), ct))
            throw new BadRequestException("This workflow has running instances. Deactivate it instead, or cancel them first.");
        db.WorkflowDefinitions.Remove(d);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<WorkflowVersionDto>> VersionsAsync(Guid id, CancellationToken ct)
        => (await db.WorkflowVersions.AsNoTracking().Where(v => v.DefinitionId == id).OrderByDescending(v => v.Version).ToListAsync(ct))
            .Select(v => new WorkflowVersionDto(v.Id, v.Version, v.PublishedAt, v.PublishedByName, WorkflowRules.Parse(v.DefinitionJson))).ToList();

    public async Task<WorkflowTestResultDto> TestAsync(Guid id, WorkflowTestRequest r, CancellationToken ct)
    {
        var d = await db.WorkflowDefinitions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Workflow", id);
        return engine.Test(WorkflowRules.Parse(d.DraftJson), d.Trigger, r.Context);
    }

    /// <summary>Starts a published workflow by hand (Manual trigger, or to re-run any workflow for a record).</summary>
    public async Task<WorkflowInstanceDto> RunAsync(Guid id, WorkflowRunRequest r, CancellationToken ct)
    {
        var d = await db.WorkflowDefinitions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Workflow", id);
        if (d.PublishedVersion is null) throw new BadRequestException("Publish the workflow first.");
        var version = await db.WorkflowVersions.AsNoTracking().FirstAsync(v => v.DefinitionId == id && v.Version == d.PublishedVersion, ct);
        var ctx = (r.Context ?? new Dictionary<string, JsonElement>()).ToDictionary(k => k.Key, k => WorkflowEngine.ToObject(k.Value));
        ctx["userName"] = me.UserName;
        var inst = await engine.StartAsync(d, version, WorkflowRules.Parse(version.DefinitionJson), ctx, r.RecordId, r.RecordNumber, ct);
        return await InstanceAsync(inst.Id, ct);
    }

    public async Task<PagedResult<WorkflowInstanceDto>> InstancesAsync(Guid? definitionId, string? entity, Guid? recordId, WorkflowInstanceStatus? status,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.WorkflowInstances.AsNoTracking().AsQueryable();
        if (definitionId is Guid d) q = q.Where(i => i.DefinitionId == d);
        if (!string.IsNullOrWhiteSpace(entity)) q = q.Where(i => i.Entity == entity);
        if (recordId is Guid r) q = q.Where(i => i.RecordId == r);
        if (status is WorkflowInstanceStatus s) q = q.Where(i => i.Status == s);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(i => i.StartedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<WorkflowInstanceDto>(rows.Select(i => ToDto(i, [])).ToList(), page, pageSize, total);
    }

    public async Task<WorkflowInstanceDto> InstanceAsync(Guid id, CancellationToken ct)
    {
        var i = await db.WorkflowInstances.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Workflow instance", id);
        var logs = await db.WorkflowStepLogs.AsNoTracking().Where(l => l.InstanceId == id).OrderBy(l => l.At)
            .Select(l => new WorkflowStepLogDto(l.StepIndex, l.StepType, l.Status, l.Message, l.DurationMs, l.At)).ToListAsync(ct);
        return ToDto(i, logs);
    }

    public async Task<WorkflowInstanceDto> CancelInstanceAsync(Guid id, CancellationToken ct)
    {
        var i = await db.WorkflowInstances.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Workflow instance", id);
        if (i.Status is not (WorkflowInstanceStatus.Running or WorkflowInstanceStatus.WaitingApproval)) throw new BadRequestException($"Instance is {i.Status}.");
        i.Status = WorkflowInstanceStatus.Cancelled;
        i.CompletedAt = DateTime.UtcNow;
        await db.ApprovalRequests.Where(a => a.InstanceId == id && a.Status == ApprovalStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, ApprovalStatus.Cancelled), ct);
        await db.SaveChangesAsync(ct);
        return await InstanceAsync(id, ct);
    }

    public static IReadOnlyList<WorkflowTemplateDto> Templates() => WorkflowTemplates.All
        .Select(t => new WorkflowTemplateDto(t.Key, t.Name, t.Description, t.Entity, t.Trigger, t.ScheduleTime, t.Model)).ToList();

    /// <summary>Copies a template into a new workflow and publishes it.</summary>
    public async Task<WorkflowDto> ApplyTemplateAsync(string key, bool publish, CancellationToken ct)
    {
        var t = WorkflowTemplates.All.FirstOrDefault(x => x.Key == key) ?? throw new NotFoundException("Workflow template", key);
        var created = await SaveAsync(null, new SaveWorkflowRequest(t.Name, t.Description, t.Entity, t.Trigger, true, t.ScheduleTime, t.Model), ct);
        return publish ? await PublishAsync(created.Id, ct) : created;
    }

    // ------------------------------------------------------------------ helpers
    private async Task<Dictionary<Guid, string>> PublishedJsonAsync(List<Guid> ids, CancellationToken ct)
        => await db.WorkflowVersions.AsNoTracking()
            .Where(v => ids.Contains(v.DefinitionId) && db.WorkflowDefinitions.Any(d => d.Id == v.DefinitionId && d.PublishedVersion == v.Version))
            .ToDictionaryAsync(v => v.DefinitionId, v => v.DefinitionJson, ct);

    private static WorkflowDto ToDto(WorkflowDefinition d, string? publishedJson) => new(
        d.Id, d.Name, d.Description, d.Entity, d.Trigger, d.IsActive, d.PublishedVersion, d.ScheduleTime,
        WorkflowRules.Parse(d.DraftJson), publishedJson is null || publishedJson != d.DraftJson, d.CreatedAt);

    private static WorkflowInstanceDto ToDto(WorkflowInstance i, IReadOnlyList<WorkflowStepLogDto> logs) => new(
        i.Id, i.DefinitionId, i.WorkflowName, i.Entity, i.RecordId, i.RecordNumber, i.Status, i.StepIndex, i.StartedAt, i.CompletedAt,
        i.NextRunAt, i.Attempts, i.Error, logs);
}

// ====================================================================== record handlers
public sealed class PurchaseOrderWorkflowHandler(PurchasingService purchasing) : IWorkflowRecordHandler
{
    public string Entity => "PurchaseOrder";
    public Task OnApprovedAsync(Guid recordId, Guid? approvedBy, CancellationToken ct) => purchasing.MarkApprovedAsync(recordId, approvedBy, ct);
    public Task OnRejectedAsync(Guid recordId, string? comment, CancellationToken ct) => purchasing.MarkRejectedAsync(recordId, comment, ct);
}

public sealed class StockAdjustmentWorkflowHandler(InventoryService inventory) : IWorkflowRecordHandler
{
    public string Entity => "StockAdjustment";
    public Task OnApprovedAsync(Guid recordId, Guid? approvedBy, CancellationToken ct) => inventory.PostAdjustmentAsync(recordId, approvedBy, ct);
    public Task OnRejectedAsync(Guid recordId, string? comment, CancellationToken ct) => inventory.RejectFromWorkflowAsync(recordId, comment, ct);
}

public sealed class StockCountWorkflowHandler(StockCountService counts) : IWorkflowRecordHandler
{
    public string Entity => "StockCount";
    public Task OnApprovedAsync(Guid recordId, Guid? approvedBy, CancellationToken ct) => counts.PostAsync(recordId, approvedBy, ct);
    public Task OnRejectedAsync(Guid recordId, string? comment, CancellationToken ct) => counts.SetRejectedAsync(recordId, comment, ct);
}
