using System.Text.Json;
using AiPos.Api.Infrastructure;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Domain.Entities;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Pos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/customers")]
public sealed class CustomersController(CustomerService customers, SaleService sales) : ControllerBase
{
    [HttpGet, HasPermission("Customers.View")]
    public Task<PagedResult<CustomerDto>> Search([FromQuery] string? search, [FromQuery] string? group, [FromQuery] bool? withBalance,
        [FromQuery] bool? isActive, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
        => customers.SearchAsync(search, group, withBalance, isActive, page, pageSize, ct);

    [HttpGet("{id:guid}"), HasPermission("Customers.View")]
    public Task<CustomerDto> Get(Guid id, CancellationToken ct) => customers.GetAsync(id, ct);

    [HttpGet("by-phone/{phone}"), HasPermission("Customers.View")]
    public async Task<ActionResult<CustomerDto>> ByPhone(string phone, CancellationToken ct)
        => await customers.FindByPhoneAsync(phone, ct) is { } c ? Ok(c) : (ActionResult)NotFound();

    [HttpPost, HasPermission("Customers.Create")]
    public async Task<ActionResult<CustomerDto>> Create(SaveCustomerRequest r, CancellationToken ct)
    {
        var c = await customers.CreateAsync(r, ct);
        return CreatedAtAction(nameof(Get), new { id = c.Id }, c);
    }

    /// <summary>Register quick add: phone only; returns the existing customer if the phone is known.</summary>
    [HttpPost("quick-add"), HasPermission("Customers.Create")]
    public async Task<CustomerDto> QuickAdd(QuickAddCustomerRequest r, CancellationToken ct) => (await customers.QuickAddAsync(r, ct)).Customer;

    [HttpPut("{id:guid}"), HasPermission("Customers.Edit")]
    public Task<CustomerDto> Update(Guid id, SaveCustomerRequest r, CancellationToken ct) => customers.UpdateAsync(id, r, ct);

    [HttpDelete("{id:guid}"), HasPermission("Customers.Delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await customers.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/ledger"), HasPermission("Customers.View")]
    public Task<PagedResult<LedgerEntryDto>> Ledger(Guid id, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 100, CancellationToken ct = default)
        => customers.LedgerAsync(id, from, to, page, pageSize, ct);

    /// <summary>Customer pays off udhaar. Send shiftId when cash is taken at a register.</summary>
    [HttpPost("{id:guid}/payments"), HasPermission("Customers.Edit")]
    public Task<LedgerEntryDto> ReceivePayment(Guid id, ReceivePaymentRequest r, CancellationToken ct) => customers.ReceivePaymentAsync(id, r, ct);

    [HttpPost("{id:guid}/adjustments"), HasPermission("Customers.Edit")]
    public Task<LedgerEntryDto> Adjust(Guid id, LedgerAdjustmentRequest r, CancellationToken ct) => customers.AdjustAsync(id, r, ct);

    [HttpGet("{id:guid}/stats"), HasPermission("Customers.View")]
    public Task<CustomerStatsDto> Stats(Guid id, CancellationToken ct) => customers.StatsAsync(id, ct);

    [HttpGet("{id:guid}/loyalty"), HasPermission("Customers.View")]
    public Task<IReadOnlyList<LoyaltyTransactionDto>> Loyalty(Guid id, CancellationToken ct) => customers.LoyaltyHistoryAsync(id, ct);

    [HttpGet("{id:guid}/sales"), HasPermission("Sales.View")]
    public Task<PagedResult<SaleListItemDto>> Sales(Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
        => sales.SearchAsync(null, null, null, id, null, null, null, null, page, pageSize, ct);

    /// <summary>Customers who owe money, largest balance first.</summary>
    [HttpGet("debtors"), HasPermission("Customers.View")]
    public Task<IReadOnlyList<CustomerDto>> Debtors([FromQuery] decimal minBalance = 1, CancellationToken ct = default)
        => customers.DebtorsAsync(minBalance, ct);
}

[ApiController]
[Route("api/loyalty")]
public sealed class LoyaltyController(AppDbContext db) : ControllerBase
{
    [HttpGet("program"), HasPermission("Customers.View")]
    public async Task<LoyaltyProgramDto> Get(CancellationToken ct)
    {
        var p = await db.LoyaltyPrograms.AsNoTracking().FirstOrDefaultAsync(ct) ?? new LoyaltyProgram();
        return new LoyaltyProgramDto(p.IsEnabled, p.SpendPerPoint, p.PointValue, p.MinRedeemPoints, p.MaxRedeemPercent, p.ExpiryDays);
    }

    [HttpPut("program"), HasPermission(Perms.TenantEdit)]
    public async Task<LoyaltyProgramDto> Save(LoyaltyProgramDto r, CancellationToken ct)
    {
        var p = await db.LoyaltyPrograms.FirstOrDefaultAsync(ct);
        if (p is null) db.LoyaltyPrograms.Add(p = new LoyaltyProgram());
        p.IsEnabled = r.IsEnabled;
        p.SpendPerPoint = r.SpendPerPoint;
        p.PointValue = r.PointValue;
        p.MinRedeemPoints = r.MinRedeemPoints;
        p.MaxRedeemPercent = r.MaxRedeemPercent;
        p.ExpiryDays = r.ExpiryDays;
        await db.SaveChangesAsync(ct);
        return await Get(ct);
    }
}

[ApiController]
[Route("api/promotions")]
public sealed class PromotionsController(AppDbContext db) : ControllerBase
{
    [HttpGet, HasPermission("Products.View")]
    public async Task<IReadOnlyList<PromotionDto>> List([FromQuery] bool activeOnly = false, CancellationToken ct = default)
        => (await db.Promotions.AsNoTracking().Where(p => !activeOnly || p.IsActive).OrderByDescending(p => p.Priority).ThenBy(p => p.Name).ToListAsync(ct))
            .Select(PromotionMapper.ToDto).ToList();

    [HttpGet("{id:guid}"), HasPermission("Products.View")]
    public async Task<PromotionDto> Get(Guid id, CancellationToken ct)
        => PromotionMapper.ToDto(await db.Promotions.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Promotion", id));

    [HttpPost, HasPermission("Products.Edit")]
    public async Task<PromotionDto> Create(SavePromotionRequest r, CancellationToken ct)
    {
        var p = new Promotion();
        await ApplyAsync(p, r, ct);
        db.Promotions.Add(p);
        await db.SaveChangesAsync(ct);
        return PromotionMapper.ToDto(p);
    }

    [HttpPut("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<PromotionDto> Update(Guid id, SavePromotionRequest r, CancellationToken ct)
    {
        var p = await db.Promotions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Promotion", id);
        await ApplyAsync(p, r, ct);
        await db.SaveChangesAsync(ct);
        return PromotionMapper.ToDto(p);
    }

    [HttpDelete("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var p = await db.Promotions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Promotion", id);
        db.Promotions.Remove(p);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task ApplyAsync(Promotion p, SavePromotionRequest r, CancellationToken ct)
    {
        switch (r.Type)
        {
            case Domain.Enums.PromotionType.PercentOff when r.Value is <= 0 or > 100:
                throw new BadRequestException("Percent off must be between 0 and 100.");
            case Domain.Enums.PromotionType.BuyXGetYFree when r.BuyQuantity <= 0 || r.GetQuantity <= 0:
                throw new BadRequestException("Set both buy and get quantities.");
            case Domain.Enums.PromotionType.AmountOffBill when r.Value <= 0:
                throw new BadRequestException("Set the amount off.");
        }
        if (r.ValidFrom is DateTime f && r.ValidTo is DateTime t && t < f) throw new BadRequestException("Valid To must be after Valid From.");
        var variantIds = (r.VariantIds ?? []).Distinct().ToList();
        if (variantIds.Count > 0 && await db.ProductVariants.CountAsync(v => variantIds.Contains(v.Id), ct) != variantIds.Count)
            throw new BadRequestException("One or more items do not exist.");
        if (r.CategoryId is Guid cid && !await db.Categories.AnyAsync(c => c.Id == cid, ct)) throw new NotFoundException("Category", cid);

        p.Name = r.Name.Trim();
        p.Type = r.Type;
        p.Value = r.Value;
        p.BuyQuantity = r.BuyQuantity;
        p.GetQuantity = r.GetQuantity;
        p.CategoryId = r.CategoryId;
        p.VariantIdsJson = variantIds.Count > 0 ? JsonSerializer.Serialize(variantIds) : null;
        p.MinSubtotal = r.MinSubtotal;
        p.ValidFrom = r.ValidFrom;
        p.ValidTo = r.ValidTo;
        p.DaysOfWeek = r.DaysOfWeek;
        p.StartTime = r.StartTime;
        p.EndTime = r.EndTime;
        p.StoreId = r.StoreId;
        p.Priority = r.Priority;
        p.IsActive = r.IsActive;
    }
}

[ApiController]
[Route("api/coupons")]
public sealed class CouponsController(AppDbContext db) : ControllerBase
{
    [HttpGet, HasPermission("Products.View")]
    public async Task<IReadOnlyList<CouponDto>> List(CancellationToken ct)
        => await db.Coupons.AsNoTracking().OrderBy(c => c.Code).Select(c => ToDto(c)).ToListAsync(ct);

    /// <summary>Check a code at the register before applying it.</summary>
    [HttpGet("check/{code}"), HasPermission("Sales.Create")]
    public async Task<CouponDto> Check(string code, CancellationToken ct)
    {
        var c = await db.Coupons.AsNoTracking().FirstOrDefaultAsync(x => x.Code == code.Trim().ToUpper(), ct) ?? throw new NotFoundException("Coupon", code);
        var now = DateTime.UtcNow;
        if (!c.IsActive || (c.ValidFrom is DateTime f && now < f) || (c.ValidTo is DateTime t && now > t)) throw new BadRequestException("Coupon is not valid now.");
        if (c.UsageLimit is int l && c.UsedCount >= l) throw new BadRequestException("Coupon has been fully used.");
        return ToDto(c);
    }

    [HttpPost, HasPermission("Products.Edit")]
    public async Task<CouponDto> Create(SaveCouponRequest r, CancellationToken ct)
    {
        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Coupons.AnyAsync(c => c.Code == code, ct)) throw new ConflictException($"Coupon {code} already exists.");
        var c = new Coupon { Code = code };
        Apply(c, r);
        db.Coupons.Add(c);
        await db.SaveChangesAsync(ct);
        return ToDto(c);
    }

    [HttpPut("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<CouponDto> Update(Guid id, SaveCouponRequest r, CancellationToken ct)
    {
        var c = await db.Coupons.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Coupon", id);
        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.Coupons.AnyAsync(x => x.Code == code && x.Id != id, ct)) throw new ConflictException($"Coupon {code} already exists.");
        c.Code = code;
        Apply(c, r);
        await db.SaveChangesAsync(ct);
        return ToDto(c);
    }

    [HttpDelete("{id:guid}"), HasPermission("Products.Edit")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var c = await db.Coupons.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Coupon", id);
        db.Coupons.Remove(c);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static void Apply(Coupon c, SaveCouponRequest r)
    {
        if (r.DiscountType == Domain.Enums.DiscountType.Percent && r.Value > 100) throw new BadRequestException("Percent cannot be above 100.");
        if (r.ValidFrom is DateTime f && r.ValidTo is DateTime t && t < f) throw new BadRequestException("Valid To must be after Valid From.");
        c.Description = r.Description;
        c.DiscountType = r.DiscountType;
        c.Value = r.Value;
        c.MinSubtotal = r.MinSubtotal;
        c.MaxDiscount = r.MaxDiscount;
        c.ValidFrom = r.ValidFrom;
        c.ValidTo = r.ValidTo;
        c.UsageLimit = r.UsageLimit;
        c.IsActive = r.IsActive;
    }

    private static CouponDto ToDto(Coupon c) => new(c.Id, c.Code, c.Description, c.DiscountType, c.Value, c.MinSubtotal, c.MaxDiscount,
        c.ValidFrom, c.ValidTo, c.UsageLimit, c.UsedCount, c.IsActive);
}

[ApiController]
[Route("api/sync")]
public sealed class SyncController(SyncService sync) : ControllerBase
{
    /// <summary>Upload offline work. Safe to resend: items are matched by their client ids.</summary>
    [HttpPost("push"), HasPermission("Sales.Create"), RequestSizeLimit(50 * 1024 * 1024)]
    public Task<SyncPushResult> Push(SyncPushRequest r, CancellationToken ct) => sync.PushAsync(r, ct);

    /// <summary>Download master data changed since the last pull (omit since for a full download).</summary>
    [HttpGet("pull"), HasPermission("Sales.Create")]
    public Task<SyncPullDto> Pull([FromQuery] Guid registerId, [FromQuery] DateTime? since, CancellationToken ct)
        => sync.PullAsync(registerId, since, ct);
}
