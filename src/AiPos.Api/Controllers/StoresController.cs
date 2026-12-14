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
[Route("api/stores")]
public sealed class StoresController(AppDbContext db, ICurrentUser me, IStoreAccess access) : ControllerBase
{
    [HttpGet, HasPermission(Perms.StoresView)]
    public async Task<IReadOnlyList<StoreDto>> List([FromQuery] bool includeInactive = false, CancellationToken ct = default)
    {
        var q = db.Stores.AsNoTracking();
        if (!includeInactive) q = q.Where(s => s.IsActive);

        var allowed = await access.GetAllowedStoreIdsAsync(ct);
        if (allowed is not null) q = q.Where(s => allowed.Contains(s.Id));

        return await q.OrderBy(s => s.Name).Select(ToDto).ToListAsync(ct);
    }

    [HttpGet("{id:guid}"), HasPermission(Perms.StoresView)]
    public async Task<StoreDto> Get(Guid id, CancellationToken ct)
    {
        await access.EnsureCanAccessAsync(id, ct);
        return await db.Stores.AsNoTracking().Where(s => s.Id == id).Select(ToDto).FirstOrDefaultAsync(ct)
               ?? throw new NotFoundException("Store", id);
    }

    [HttpPost, HasPermission(Perms.StoresCreate)]
    public async Task<ActionResult<StoreDto>> Create(CreateStoreRequest r, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == me.TenantId, ct);
        if (await db.Stores.CountAsync(ct) >= tenant.MaxStores)
            throw new ForbiddenException($"Your plan allows {tenant.MaxStores} store(s). Upgrade to add more.");

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Stores.AnyAsync(s => s.Code == code, ct))
            throw new ConflictException($"Store code '{code}' already exists.");

        var store = new Store
        {
            Code = code,
            Name = r.Name.Trim(),
            Address = r.Address,
            City = r.City,
            Phone = r.Phone,
            Email = r.Email,
            TaxNumber = r.TaxNumber
        };
        db.Stores.Add(store);
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(Get), new { id = store.Id }, await Get(store.Id, ct));
    }

    [HttpPut("{id:guid}"), HasPermission(Perms.StoresEdit)]
    public async Task<StoreDto> Update(Guid id, UpdateStoreRequest r, CancellationToken ct)
    {
        await access.EnsureCanAccessAsync(id, ct);
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Store", id);

        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Stores.AnyAsync(s => s.Code == code && s.Id != id, ct))
            throw new ConflictException($"Store code '{code}' already exists.");

        store.Code = code;
        store.Name = r.Name.Trim();
        store.Address = r.Address;
        store.City = r.City;
        store.Phone = r.Phone;
        store.Email = r.Email;
        store.TaxNumber = r.TaxNumber;
        store.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);

        return await Get(id, ct);
    }

    [HttpDelete("{id:guid}"), HasPermission(Perms.StoresDelete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await access.EnsureCanAccessAsync(id, ct);
        var store = await db.Stores.Include(s => s.Registers).FirstOrDefaultAsync(s => s.Id == id, ct)
                    ?? throw new NotFoundException("Store", id);

        if (await db.Stores.CountAsync(ct) <= 1)
            throw new BadRequestException("You cannot delete the only store.");

        // Soft delete the store and its registers (history is kept).
        db.Registers.RemoveRange(store.Registers);
        db.Stores.Remove(store);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static readonly System.Linq.Expressions.Expression<Func<Store, StoreDto>> ToDto = s =>
        new StoreDto(s.Id, s.Code, s.Name, s.Address, s.City, s.Phone, s.Email, s.TaxNumber, s.IsActive,
            s.Registers.Count(), s.CustomFields);
}
