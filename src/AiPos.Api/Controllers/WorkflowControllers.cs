using AiPos.Api.Infrastructure;
using AiPos.Application.DTOs;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Workflows;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/workflows")]
public sealed class WorkflowsController(WorkflowAdminService admin) : ControllerBase
{
    [HttpGet, HasPermission("Workflows.View")]
    public Task<IReadOnlyList<WorkflowDto>> List([FromQuery] string? entity, CancellationToken ct) => admin.ListAsync(entity, ct);

    [HttpGet("{id:guid}"), HasPermission("Workflows.View")]
    public Task<WorkflowDto> Get(Guid id, CancellationToken ct) => admin.GetAsync(id, ct);

    /// <summary>Saves the draft. Running workflows are not affected until you publish.</summary>
    [HttpPost, HasPermission("Workflows.Create")]
    public Task<WorkflowDto> Create(SaveWorkflowRequest r, CancellationToken ct) => admin.SaveAsync(null, r, ct);

    [HttpPut("{id:guid}"), HasPermission("Workflows.Edit")]
    public Task<WorkflowDto> Update(Guid id, SaveWorkflowRequest r, CancellationToken ct) => admin.SaveAsync(id, r, ct);

    [HttpDelete("{id:guid}"), HasPermission("Workflows.Delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await admin.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/publish"), HasPermission("Workflows.Approve")]
    public Task<WorkflowDto> Publish(Guid id, CancellationToken ct) => admin.PublishAsync(id, ct);

    [HttpGet("{id:guid}/versions"), HasPermission("Workflows.View")]
    public Task<IReadOnlyList<WorkflowVersionDto>> Versions(Guid id, CancellationToken ct) => admin.VersionsAsync(id, ct);

    /// <summary>Dry run of the draft against sample data: conditions, which steps run, rendered messages. No side effects.</summary>
    [HttpPost("{id:guid}/test"), HasPermission("Workflows.View")]
    public Task<WorkflowTestResultDto> Test(Guid id, WorkflowTestRequest r, CancellationToken ct) => admin.TestAsync(id, r, ct);

    [HttpPost("{id:guid}/run"), HasPermission("Workflows.Edit")]
    public Task<WorkflowInstanceDto> Run(Guid id, WorkflowRunRequest r, CancellationToken ct) => admin.RunAsync(id, r, ct);

    [HttpGet("templates"), HasPermission("Workflows.View")]
    public IReadOnlyList<WorkflowTemplateDto> Templates() => WorkflowAdminService.Templates();

    [HttpPost("templates/{key}/apply"), HasPermission("Workflows.Create")]
    public Task<WorkflowDto> ApplyTemplate(string key, [FromQuery] bool publish = true, CancellationToken ct = default)
        => admin.ApplyTemplateAsync(key, publish, ct);

    [HttpGet("instances"), HasPermission("Workflows.View")]
    public Task<PagedResult<WorkflowInstanceDto>> Instances([FromQuery] Guid? definitionId, [FromQuery] string? entity, [FromQuery] Guid? recordId,
        [FromQuery] WorkflowInstanceStatus? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => admin.InstancesAsync(definitionId, entity, recordId, status, page, pageSize, ct);

    /// <summary>Execution log of one run (WF-07).</summary>
    [HttpGet("instances/{id:guid}"), HasPermission("Workflows.View")]
    public Task<WorkflowInstanceDto> Instance(Guid id, CancellationToken ct) => admin.InstanceAsync(id, ct);

    [HttpPost("instances/{id:guid}/cancel"), HasPermission("Workflows.Edit")]
    public Task<WorkflowInstanceDto> CancelInstance(Guid id, CancellationToken ct) => admin.CancelInstanceAsync(id, ct);
}

/// <summary>Approval inbox for managers on web and mobile (WF-05). Who may decide is set on each request.</summary>
[ApiController]
[Route("api/approvals")]
[Authorize]
public sealed class ApprovalsController(WorkflowEngine engine) : ControllerBase
{
    [HttpGet("inbox")]
    public Task<IReadOnlyList<ApprovalRequestDto>> Inbox([FromQuery] bool includeDecided = false, CancellationToken ct = default)
        => engine.InboxAsync(includeDecided, ct);

    [HttpGet("{id:guid}")]
    public Task<ApprovalRequestDto> Get(Guid id, CancellationToken ct) => engine.GetApprovalAsync(id, ct);

    [HttpPost("{id:guid}/decide")]
    public Task<ApprovalRequestDto> Decide(Guid id, ApprovalDecisionRequest r, CancellationToken ct) => engine.DecideAsync(id, r.Approve, r.Comment, ct);
}

[ApiController]
[Route("api/notifications")]
[Authorize]
public sealed class NotificationsController(NotificationService notifications) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<NotificationDto>> Mine([FromQuery] bool unreadOnly = false, [FromQuery] int take = 50, CancellationToken ct = default)
        => notifications.MineAsync(unreadOnly, take, ct);

    [HttpGet("unread-count")]
    public Task<int> UnreadCount(CancellationToken ct) => notifications.UnreadCountAsync(ct);

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct)
    {
        await notifications.MarkReadAsync(id, ct);
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> ReadAll(CancellationToken ct)
    {
        await notifications.MarkReadAsync(null, ct);
        return NoContent();
    }
}
