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
[Route("api/users")]
public sealed class UsersController(
    AppDbContext db,
    ICurrentUser me,
    IPasswordHasher hasher,
    IPermissionService permissions) : ControllerBase
{
    [HttpGet, HasPermission(Perms.UsersView)]
    public async Task<PagedResult<UserDto>> List(
        [FromQuery] string? search, [FromQuery] Guid? roleId, [FromQuery] Guid? storeId, [FromQuery] bool? isActive,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);

        var q = db.Users.AsNoTracking().Where(u => !u.IsServiceAccount);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(u => u.Username.Contains(s) || u.FullName.Contains(s) || (u.Phone != null && u.Phone.Contains(s)) || (u.Email != null && u.Email.Contains(s)));
        }
        if (roleId is Guid rid) q = q.Where(u => u.UserRoles.Any(ur => ur.RoleId == rid));
        if (storeId is Guid sid) q = q.Where(u => u.IsOwner || u.UserStores.Any(us => us.StoreId == sid));
        if (isActive is bool active) q = q.Where(u => u.IsActive == active);

        var total = await q.CountAsync(ct);
        var items = await Project(q.OrderBy(u => u.FullName).Skip((page - 1) * pageSize).Take(pageSize)).ToListAsync(ct);
        return new PagedResult<UserDto>(items, page, pageSize, total);
    }

    [HttpGet("{id:guid}"), HasPermission(Perms.UsersView)]
    public async Task<UserDto> Get(Guid id, CancellationToken ct)
        => await Project(db.Users.AsNoTracking().Where(u => u.Id == id)).FirstOrDefaultAsync(ct)
           ?? throw new NotFoundException("User", id);

    [HttpPost, HasPermission(Perms.UsersCreate)]
    public async Task<ActionResult<UserDto>> Create(CreateUserRequest r, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == me.TenantId, ct);
        if (await db.Users.CountAsync(u => !u.IsServiceAccount, ct) >= tenant.MaxUsers)
            throw new ForbiddenException($"Your plan allows {tenant.MaxUsers} user(s). Upgrade to add more.");

        var username = r.Username.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Username == username, ct))
            throw new ConflictException($"Username '{username}' is already taken.");

        var roleIds = await ValidateRolesAsync(r.RoleIds, ct);
        var storeIds = await ValidateStoresAsync(r.StoreIds, ct);

        var user = new AppUser
        {
            Username = username,
            FullName = r.FullName.Trim(),
            Email = r.Email,
            Phone = r.Phone,
            PasswordHash = hasher.Hash(r.Password),
            PinHash = string.IsNullOrEmpty(r.Pin) ? null : hasher.Hash(r.Pin)
        };
        foreach (var rid in roleIds) user.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = rid });
        foreach (var sid in storeIds) user.UserStores.Add(new UserStore { UserId = user.Id, StoreId = sid });

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = user.Id }, await Get(user.Id, ct));
    }

    [HttpPut("{id:guid}"), HasPermission(Perms.UsersEdit)]
    public async Task<UserDto> Update(Guid id, UpdateUserRequest r, CancellationToken ct)
    {
        var user = await db.Users.Include(u => u.UserRoles).Include(u => u.UserStores)
                       .FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        GuardOwner(user);

        if (user.IsOwner && !r.IsActive)
            throw new BadRequestException("The owner account cannot be disabled.");
        if (user.Id == me.UserId && !r.IsActive)
            throw new BadRequestException("You cannot disable your own account.");

        var roleIds = await ValidateRolesAsync(r.RoleIds, ct);
        var storeIds = await ValidateStoresAsync(r.StoreIds, ct);

        user.FullName = r.FullName.Trim();
        user.Email = r.Email;
        user.Phone = r.Phone;
        user.IsActive = r.IsActive;

        SyncLinks(user.UserRoles, roleIds, x => x.RoleId, rid => new UserRole { UserId = user.Id, RoleId = rid });
        SyncLinks(user.UserStores, storeIds, x => x.StoreId, sid => new UserStore { UserId = user.Id, StoreId = sid });

        await db.SaveChangesAsync(ct);
        permissions.Invalidate(user.Id);
        return await Get(id, ct);
    }

    [HttpPut("{id:guid}/pin"), HasPermission(Perms.UsersEdit)]
    public async Task<IActionResult> SetPin(Guid id, SetPinRequest r, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        GuardOwner(user);
        user.PinHash = hasher.Hash(r.Pin);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPut("{id:guid}/password"), HasPermission(Perms.UsersEdit)]
    public async Task<IActionResult> ResetPassword(Guid id, ResetPasswordRequest r, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        GuardOwner(user);
        user.PasswordHash = hasher.Hash(r.NewPassword);
        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        await db.SaveChangesAsync(ct);

        DateTime? now = DateTime.UtcNow;
        await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/unlock"), HasPermission(Perms.UsersEdit)]
    public async Task<IActionResult> Unlock(Guid id, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("{id:guid}"), HasPermission(Perms.UsersDelete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        if (user.IsOwner) throw new BadRequestException("The owner account cannot be deleted.");
        if (user.Id == me.UserId) throw new BadRequestException("You cannot delete your own account.");

        db.Users.Remove(user); // soft delete
        await db.SaveChangesAsync(ct);
        permissions.Invalidate(user.Id);
        return NoContent();
    }

    // ------------------------------------------------------------------ helpers
    private void GuardOwner(AppUser target)
    {
        if (target.IsOwner && !me.IsOwner)
            throw new ForbiddenException("Only the owner can change the owner account.");
    }

    private async Task<List<Guid>> ValidateRolesAsync(List<Guid>? ids, CancellationToken ct)
    {
        var wanted = (ids ?? []).Distinct().ToList();
        if (wanted.Count == 0) return wanted;

        var found = await db.Roles.Where(r => wanted.Contains(r.Id)).Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        if (found.Count != wanted.Count) throw new BadRequestException("One or more roles do not exist.");
        if (!me.IsOwner && found.Any(r => r.Name == DefaultRoles.Owner))
            throw new ForbiddenException("Only the owner can give the Owner role.");
        return wanted;
    }

    private async Task<List<Guid>> ValidateStoresAsync(List<Guid>? ids, CancellationToken ct)
    {
        var wanted = (ids ?? []).Distinct().ToList();
        if (wanted.Count == 0) return wanted;

        var found = await db.Stores.CountAsync(s => wanted.Contains(s.Id), ct);
        if (found != wanted.Count) throw new BadRequestException("One or more stores do not exist.");
        return wanted;
    }

    /// <summary>Adds missing links and removes extra ones, without touching links that stay.</summary>
    private void SyncLinks<T>(ICollection<T> current, List<Guid> wanted, Func<T, Guid> key, Func<Guid, T> create) where T : class
    {
        foreach (var link in current.Where(l => !wanted.Contains(key(l))).ToList())
        {
            current.Remove(link);
            db.Remove(link);
        }
        var existing = current.Select(key).ToHashSet();
        foreach (var id in wanted.Where(w => !existing.Contains(w)))
            current.Add(create(id));
    }

    private static IQueryable<UserDto> Project(IQueryable<AppUser> q) => q.Select(u => new UserDto(
        u.Id, u.Username, u.FullName, u.Email, u.Phone, u.IsActive, u.IsOwner,
        u.PinHash != null, u.LastLoginAt, u.LockoutEnd != null && u.LockoutEnd > DateTime.UtcNow,
        u.UserRoles.Select(ur => new RoleRefDto(ur.RoleId, ur.Role.Name)).ToList(),
        u.UserStores.Select(us => us.StoreId).ToList()));
}
