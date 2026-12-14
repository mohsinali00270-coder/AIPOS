using AiPos.Api.Infrastructure;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/tenant")]
public sealed class TenantController(AppDbContext db, ICurrentUser me) : ControllerBase
{
    [HttpGet, HasPermission(Perms.TenantView)]
    public async Task<TenantDto> Get(CancellationToken ct)
    {
        var t = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(x => x.Id == me.TenantId, ct)
                ?? throw new NotFoundException("Tenant", me.TenantId!);
        return new TenantDto(t.Id, t.Code, t.Name, t.BusinessType, t.Country, t.CurrencyCode, t.TimeZone,
            t.DefaultLanguage, t.Plan, t.PlanExpiresAt, t.MaxStores, t.MaxRegisters, t.MaxUsers, t.Settings);
    }

    [HttpPut, HasPermission(Perms.TenantEdit)]
    public async Task<TenantDto> Update(UpdateTenantRequest r, CancellationToken ct)
    {
        var t = await db.Tenants.FirstOrDefaultAsync(x => x.Id == me.TenantId, ct)
                ?? throw new NotFoundException("Tenant", me.TenantId!);

        t.Name = r.Name.Trim();
        t.BusinessType = r.BusinessType;
        t.TimeZone = r.TimeZone;
        t.DefaultLanguage = r.DefaultLanguage;
        t.CurrencyCode = r.CurrencyCode.ToUpperInvariant();
        t.Settings = r.Settings;
        await db.SaveChangesAsync(ct);

        return await Get(ct);
    }

    // ------------------------------------------------------------------ POS settings (Phase 3)
    [HttpGet("pos-settings"), HasPermission(Perms.TenantView)]
    public async Task<PosSettingsDto> GetPosSettings(CancellationToken ct)
        => AiPos.Infrastructure.Pos.PosSettingsMapper.ToDto(await db.Tenants.AsNoTracking().FirstAsync(x => x.Id == me.TenantId, ct));

    [HttpPut("pos-settings"), HasPermission(Perms.TenantEdit)]
    public async Task<PosSettingsDto> SavePosSettings(PosSettingsDto r, CancellationToken ct)
    {
        var t = await db.Tenants.FirstAsync(x => x.Id == me.TenantId, ct);
        t.PricesIncludeTax = r.PricesIncludeTax;
        t.CashRoundingStep = r.CashRoundingStep;
        t.AllowNegativeStock = r.AllowNegativeStock;
        t.OverShortAlertAmount = r.OverShortAlertAmount;
        t.ReturnDaysLimit = r.ReturnDaysLimit;
        t.ReceiptHeader = r.ReceiptHeader;
        t.ReceiptFooter = r.ReceiptFooter;
        await db.SaveChangesAsync(ct);
        return AiPos.Infrastructure.Pos.PosSettingsMapper.ToDto(t);
    }
}
