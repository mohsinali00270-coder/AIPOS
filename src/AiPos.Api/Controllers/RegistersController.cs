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
[Route("api/registers")]
public sealed class RegistersController(AppDbContext db, ICurrentUser me, IStoreAccess access) : ControllerBase
{
    [HttpGet, HasPermission(Perms.RegistersView)]
    public async Task<IReadOnlyList<RegisterDto>> List([FromQuery] Guid? storeId, CancellationToken ct)
    {
        var q = db.Registers.AsNoTracking();
        if (storeId is Guid sid) q = q.Where(r => r.StoreId == sid);

        var allowed = await access.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(r => allowed.Contains(r.StoreId));

        return await q.OrderBy(r => r.Store.Name).ThenBy(r => r.Code).Select(ToDto).ToListAsync(ct);
    }

    [HttpGet("{id:guid}"), HasPermission(Perms.RegistersView)]
    public async Task<RegisterDto> Get(Guid id, CancellationToken ct)
    {
        var dto = await db.Registers.AsNoTracking().Where(r => r.Id == id).Select(ToDto).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException("Register", id);
        await access.EnsureCanAccessAsync(dto.StoreId, ct);
        return dto;
    }

    [HttpPost, HasPermission(Perms.RegistersCreate)]
    public async Task<ActionResult<RegisterDto>> Create(CreateRegisterRequest r, CancellationToken ct)
    {
        await access.EnsureCanAccessAsync(r.StoreId, ct);
        if (!await db.Stores.AnyAsync(s => s.Id == r.StoreId, ct))
            throw new NotFoundException("Store", r.StoreId);

        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == me.TenantId, ct);
        if (await db.Registers.CountAsync(ct) >= tenant.MaxRegisters)
            throw new ForbiddenException($"Your plan allows {tenant.MaxRegisters} register(s). Upgrade to add more.");

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Registers.AnyAsync(x => x.Code == code, ct))
            throw new ConflictException($"Register code '{code}' already exists.");

        var register = new Register { StoreId = r.StoreId, Code = code, Name = r.Name.Trim(), DeviceId = r.DeviceId };
        db.Registers.Add(register);
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(Get), new { id = register.Id }, await Get(register.Id, ct));
    }

    [HttpPut("{id:guid}"), HasPermission(Perms.RegistersEdit)]
    public async Task<RegisterDto> Update(Guid id, UpdateRegisterRequest r, CancellationToken ct)
    {
        var register = await db.Registers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Register", id);
        await access.EnsureCanAccessAsync(register.StoreId, ct);

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Registers.AnyAsync(x => x.Code == code && x.Id != id, ct))
            throw new ConflictException($"Register code '{code}' already exists.");

        register.Code = code;
        register.Name = r.Name.Trim();
        register.DeviceId = r.DeviceId;
        register.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);

        return await Get(id, ct);
    }

    [HttpDelete("{id:guid}"), HasPermission(Perms.RegistersDelete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var register = await db.Registers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Register", id);
        await access.EnsureCanAccessAsync(register.StoreId, ct);

        db.Registers.Remove(register);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static readonly System.Linq.Expressions.Expression<Func<Register, RegisterDto>> ToDto = r =>
        new RegisterDto(r.Id, r.StoreId, r.Store.Name, r.Code, r.Name, r.DeviceId, r.IsActive, r.LastSeenAt);
}
