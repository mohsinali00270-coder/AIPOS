using AiPos.Api.Infrastructure;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/roles")]
public sealed class RolesController(AppDbContext db, IPermissionService permissions) : ControllerBase
{
    [HttpGet, HasPermission(Perms.RolesView)]
    public async Task<IReadOnlyList<RoleDto>> List(CancellationToken ct)
        => await Project(db.Roles.AsNoTracking().OrderBy(r => r.Name)).ToListAsync(ct);

    [HttpGet("{id:guid}"), HasPermission(Perms.RolesView)]
    public async Task<RoleDto> Get(Guid id, CancellationToken ct)
        => await Project(db.Roles.AsNoTracking().Where(r => r.Id == id)).FirstOrDefaultAsync(ct)
           ?? throw new NotFoundException("Role", id);

    /// <summary>Full permission catalog grouped by module, for the role editor screen.</summary>
    [HttpGet("permissions"), HasPermission(Perms.RolesView)]
    public IReadOnlyList<PermissionGroupDto> Catalog()
        => Perms.All
            .GroupBy(p => p.Module)
            .Select(g => new PermissionGroupDto(g.Key, g.Select(p => new PermissionItemDto(p.Code, p.Action, p.Description)).ToList()))
            .ToList();

    [HttpPost, HasPermission(Perms.RolesCreate)]
    public async Task<ActionResult<RoleDto>> Create(SaveRoleRequest r, CancellationToken ct)
    {
        var name = r.Name.Trim();
        if (await db.Roles.AnyAsync(x => x.Name == name, ct))
            throw new ConflictException($"Role '{name}' already exists.");

        var codes = ValidatePermissions(r.Permissions);
        var role = new Role
        {
            Name = name,
            Description = r.Description,
            MaxDiscountPercent = r.MaxDiscountPercent,
            MaxRefundAmount = r.MaxRefundAmount,
            MaxCashOutAmount = r.MaxCashOutAmount
        };
        foreach (var code in codes) role.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionCode = code });

        db.Roles.Add(role);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = role.Id }, await Get(role.Id, ct));
    }

    /// <summary>Clone a role (e.g. "Cashier" → "Senior Cashier") as a starting point.</summary>
    [HttpPost("{id:guid}/clone"), HasPermission(Perms.RolesCreate)]
    public async Task<ActionResult<RoleDto>> Clone(Guid id, [FromQuery] string name, CancellationToken ct)
    {
        var source = await Get(id, ct);
        return await Create(new SaveRoleRequest(name, source.Description, source.MaxDiscountPercent,
            source.MaxRefundAmount, source.MaxCashOutAmount, source.Permissions.ToList()), ct);
    }

    [HttpPut("{id:guid}"), HasPermission(Perms.RolesEdit)]
    public async Task<RoleDto> Update(Guid id, SaveRoleRequest r, CancellationToken ct)
    {
        var role = await db.Roles.Include(x => x.RolePermissions).FirstOrDefaultAsync(x => x.Id == id, ct)
                   ?? throw new NotFoundException("Role", id);

        if (role.IsSystem && role.Name == DefaultRoles.Owner)
            throw new BadRequestException("The Owner role always has full access and cannot be edited.");

        var name = r.Name.Trim();
        if (role.IsSystem && name != role.Name)
            throw new BadRequestException("Default roles cannot be renamed. Clone the role instead.");
        if (await db.Roles.AnyAsync(x => x.Name == name && x.Id != id, ct))
            throw new ConflictException($"Role '{name}' already exists.");

        var codes = ValidatePermissions(r.Permissions);

        role.Name = name;
        role.Description = r.Description;
        role.MaxDiscountPercent = r.MaxDiscountPercent;
        role.MaxRefundAmount = r.MaxRefundAmount;
        role.MaxCashOutAmount = r.MaxCashOutAmount;

        foreach (var rp in role.RolePermissions.Where(x => !codes.Contains(x.PermissionCode)).ToList())
        {
            role.RolePermissions.Remove(rp);
            db.RolePermissions.Remove(rp);
        }
        var existing = role.RolePermissions.Select(x => x.PermissionCode).ToHashSet();
        foreach (var code in codes.Where(c => !existing.Contains(c)))
            role.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionCode = code });

        await db.SaveChangesAsync(ct);
        await InvalidateUsersOfRoleAsync(id, ct);
        return await Get(id, ct);
    }

    [HttpDelete("{id:guid}"), HasPermission(Perms.RolesDelete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var role = await db.Roles.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Role", id);
        if (role.IsSystem) throw new BadRequestException("Default roles cannot be deleted.");
        if (await db.UserRoles.AnyAsync(ur => ur.RoleId == id && !ur.User.IsDeleted, ct))
            throw new BadRequestException("Remove this role from all users before deleting it.");

        db.Roles.Remove(role); // soft delete
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ helpers
    private static HashSet<string> ValidatePermissions(List<string>? codes)
    {
        var set = (codes ?? []).ToHashSet(StringComparer.Ordinal);
        var unknown = set.Where(c => !Perms.Exists(c)).ToList();
        if (unknown.Count > 0) throw new BadRequestException($"Unknown permission(s): {string.Join(", ", unknown)}");
        return set;
    }

    private async Task InvalidateUsersOfRoleAsync(Guid roleId, CancellationToken ct)
    {
        var userIds = await db.UserRoles.Where(ur => ur.RoleId == roleId).Select(ur => ur.UserId).ToListAsync(ct);
        foreach (var uid in userIds) permissions.Invalidate(uid);
    }

    private static IQueryable<RoleDto> Project(IQueryable<Role> q) => q.Select(r => new RoleDto(
        r.Id, r.Name, r.Description, r.IsSystem, r.MaxDiscountPercent, r.MaxRefundAmount, r.MaxCashOutAmount,
        r.UserRoles.Count(ur => !ur.User.IsDeleted),
        r.RolePermissions.Select(rp => rp.PermissionCode).OrderBy(c => c).ToList()));
}
