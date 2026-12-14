using AiPos.Api.Infrastructure;
using AiPos.Application.CustomFields;
using AiPos.Application.DTOs;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.CustomFields;
using Microsoft.AspNetCore.Mvc;

namespace AiPos.Api.Controllers;

/// <summary>Admin screens for dynamic columns (definitions, order, retire, templates).</summary>
[ApiController]
[Route("api/custom-fields")]
public sealed class CustomFieldsController(CustomFieldAdminService admin) : ControllerBase
{
    [HttpGet, HasPermission("CustomFields.View")]
    public Task<IReadOnlyList<FieldDefinitionDto>> List([FromQuery] CustomFieldEntity? entity, [FromQuery] bool includeRetired = false, CancellationToken ct = default)
        => admin.ListAsync(entity, includeRetired, ct);

    [HttpGet("{id:guid}"), HasPermission("CustomFields.View")]
    public Task<FieldDefinitionDto> Get(Guid id, CancellationToken ct) => admin.GetAsync(id, ct);

    [HttpPost, HasPermission("CustomFields.Create")]
    public async Task<ActionResult<FieldDefinitionDto>> Create(SaveFieldRequest r, CancellationToken ct)
    {
        var dto = await admin.CreateAsync(r, ct);
        return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
    }

    [HttpPut("{id:guid}"), HasPermission("CustomFields.Edit")]
    public Task<FieldDefinitionDto> Update(Guid id, SaveFieldRequest r, CancellationToken ct) => admin.UpdateAsync(id, r, ct);

    [HttpPost("{id:guid}/retire"), HasPermission("CustomFields.Edit")]
    public async Task<IActionResult> Retire(Guid id, CancellationToken ct)
    {
        await admin.RetireAsync(id, true, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/restore"), HasPermission("CustomFields.Edit")]
    public async Task<IActionResult> Restore(Guid id, CancellationToken ct)
    {
        await admin.RetireAsync(id, false, ct);
        return NoContent();
    }

    /// <summary>Delete works only when no record holds a value; otherwise use retire.</summary>
    [HttpDelete("{id:guid}"), HasPermission("CustomFields.Delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await admin.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPut("order/{entity}"), HasPermission("CustomFields.Edit")]
    public async Task<IActionResult> Reorder(CustomFieldEntity entity, ReorderFieldsRequest r, CancellationToken ct)
    {
        await admin.ReorderAsync(entity, r.OrderedIds, ct);
        return NoContent();
    }

    [HttpGet("templates"), HasPermission("CustomFields.View")]
    public IReadOnlyList<FieldTemplateInfoDto> Templates()
        => FieldTemplates.ByIndustry.Select(t => new FieldTemplateInfoDto(t.Key, t.Value.Select(f => $"{f.Entity}.{f.Key} ({f.Type})").ToList())).ToList();

    [HttpPost("templates/{industry}/apply"), HasPermission("CustomFields.Create")]
    public Task<ApplyTemplateResultDto> ApplyTemplate(string industry, CancellationToken ct) => admin.ApplyTemplateAsync(industry, ct);
}
