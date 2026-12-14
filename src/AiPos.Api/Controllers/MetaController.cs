using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.CustomFields;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Api.Controllers;

/// <summary>
/// Metadata the clients use to render dynamic forms and grids: entity list, fields for the current user
/// (with edit rights) and saved grid views.
/// </summary>
[ApiController]
[Route("api/meta")]
[Authorize]
public sealed class MetaController(AppDbContext db, ICustomFieldService fields, ICurrentUser me, IPermissionService permissions) : ControllerBase
{
    [HttpGet("entities")]
    public async Task<IReadOnlyList<EntityInfoDto>> Entities(CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == me.TenantId, ct);
        var max = CustomFieldAdminService.MaxFieldsPerEntity(tenant.Plan);
        var counts = await db.FieldDefinitions.Where(f => !f.IsRetired).GroupBy(f => f.Entity)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        return Enum.GetValues<CustomFieldEntity>()
            .Select(e => new EntityInfoDto(e, e.ToString(), CustomFieldAdminService.IsAvailable(e), counts.GetValueOrDefault(e), max))
            .ToList();
    }

    /// <summary>Fields to render on a form or grid for this user (hidden fields left out, read-only marked).</summary>
    [HttpGet("{entity}/fields")]
    public async Task<IReadOnlyList<FormFieldDto>> Fields(CustomFieldEntity entity, [FromQuery] string? placement, CancellationToken ct)
    {
        var list = await fields.GetFormFieldsAsync(entity, ct);
        IEnumerable<(FieldDefinition Field, bool CanEdit)> q = list;
        q = placement?.ToLowerInvariant() switch
        {
            "pos" => q.Where(x => x.Field.ShowOnPos),
            "receipt" => q.Where(x => x.Field.ShowOnReceipt),
            "grid" => q.Where(x => x.Field.ShowInGrid),
            "filter" => q.Where(x => x.Field.IsFilterable),
            "import" => q.Where(x => x.Field.IncludeInImport),
            _ => q
        };
        return q.Select(x => new FormFieldDto(CustomFieldAdminService.ToDto(x.Field), x.CanEdit)).ToList();
    }

    // ------------------------------------------------------------------ grid views (DYN-11)
    [HttpGet("{entity}/grid-views")]
    public async Task<IReadOnlyList<GridViewDto>> GridViews(CustomFieldEntity entity, CancellationToken ct)
    {
        var views = await db.GridViews.AsNoTracking()
            .Where(v => v.Entity == entity && (v.OwnerUserId == null || v.OwnerUserId == me.UserId))
            .OrderByDescending(v => v.OwnerUserId == me.UserId).ThenBy(v => v.Name)
            .ToListAsync(ct);
        return views.Select(ToDto).ToList();
    }

    [HttpPost("{entity}/grid-views")]
    public async Task<GridViewDto> CreateGridView(CustomFieldEntity entity, SaveGridViewRequest r, CancellationToken ct)
    {
        if (r.IsShared) await EnsureCanShareAsync(ct);
        var view = new GridView { Entity = entity };
        await ApplyAsync(view, r, ct);
        db.GridViews.Add(view);
        await db.SaveChangesAsync(ct);
        return ToDto(view);
    }

    [HttpPut("grid-views/{id:guid}")]
    public async Task<GridViewDto> UpdateGridView(Guid id, SaveGridViewRequest r, CancellationToken ct)
    {
        var view = await LoadOwnOrSharedAsync(id, ct);
        if (view.OwnerUserId is null || r.IsShared) await EnsureCanShareAsync(ct);
        await ApplyAsync(view, r, ct);
        await db.SaveChangesAsync(ct);
        return ToDto(view);
    }

    [HttpDelete("grid-views/{id:guid}")]
    public async Task<IActionResult> DeleteGridView(Guid id, CancellationToken ct)
    {
        var view = await LoadOwnOrSharedAsync(id, ct);
        if (view.OwnerUserId is null) await EnsureCanShareAsync(ct);
        db.GridViews.Remove(view);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task<GridView> LoadOwnOrSharedAsync(Guid id, CancellationToken ct)
        => await db.GridViews.FirstOrDefaultAsync(v => v.Id == id && (v.OwnerUserId == null || v.OwnerUserId == me.UserId), ct)
           ?? throw new NotFoundException("Grid view", id);

    private async Task EnsureCanShareAsync(CancellationToken ct)
    {
        if (me.UserId is not Guid uid || !await permissions.HasPermissionAsync(uid, "CustomFields.Edit", ct))
            throw new ForbiddenException("You need CustomFields.Edit to manage shared views.");
    }

    private async Task ApplyAsync(GridView view, SaveGridViewRequest r, CancellationToken ct)
    {
        view.Name = r.Name.Trim();
        view.OwnerUserId = r.IsShared ? null : me.UserId;
        view.ColumnsJson = r.Columns?.GetRawText();
        view.FiltersJson = r.Filters?.GetRawText();
        view.SortJson = r.Sort?.GetRawText();
        view.IsDefault = r.IsDefault;

        if (r.IsDefault)
        {
            // Only one default per entity per scope (personal or shared).
            var others = await db.GridViews
                .Where(v => v.Entity == view.Entity && v.Id != view.Id && v.IsDefault && v.OwnerUserId == view.OwnerUserId)
                .ToListAsync(ct);
            foreach (var o in others) o.IsDefault = false;
        }
    }

    private GridViewDto ToDto(GridView v) => new(
        v.Id, v.Entity, v.Name, v.OwnerUserId is null, v.IsDefault, v.OwnerUserId == me.UserId,
        Parse(v.ColumnsJson), Parse(v.FiltersJson), Parse(v.SortJson));

    private static JsonElement? Parse(string? json)
        => string.IsNullOrWhiteSpace(json) ? null : JsonDocument.Parse(json).RootElement.Clone();
}
