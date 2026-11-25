using HospitalitySaaS.Application.Marketing;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record PromotionDto(
    Guid Id, Guid VenueId, string Code, string? Description, string DiscountType, decimal DiscountValue,
    bool IsActive, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, int? MaxRedemptions, int RedemptionCount);
public record CreatePromotionDto(
    Guid VenueId, string Code, string? Description, PromotionDiscountType DiscountType, decimal DiscountValue,
    DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, int? MaxRedemptions);
public record UpdatePromotionDto(string? Description, bool? IsActive, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, int? MaxRedemptions);
public record RedeemPromotionDto(string Code);

[ApiController]
[Route("api/v1/promotions")]
[RequireModuleEntitlement("crm_loyalty_giftcards")]
public class PromotionsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly PromotionService _service;

    public PromotionsController(AppDbContext db, ITenantContext tenantContext, PromotionService service)
    {
        _db = db;
        _tenantContext = tenantContext;
        _service = service;
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> List([FromQuery] Guid venueId, CancellationToken ct)
    {
        var promotions = await _db.Set<Promotion>().AsNoTracking()
            .Where(p => p.VenueId == venueId)
            .OrderByDescending(p => p.CreatedAt)
            .Select(p => new PromotionDto(
                p.Id, p.VenueId, p.Code, p.Description, p.DiscountType.ToString(), p.DiscountValue,
                p.IsActive, p.StartsAt, p.EndsAt, p.MaxRedemptions, p.RedemptionCount))
            .ToListAsync(ct);

        return Ok(promotions);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreatePromotionDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });
        if (dto.DiscountValue <= 0)
            return BadRequest(new { error = "DiscountValue must be greater than zero." });
        if (dto.DiscountType == PromotionDiscountType.Percent && dto.DiscountValue > 100)
            return BadRequest(new { error = "A percent discount cannot exceed 100." });

        var codeTaken = await _db.Set<Promotion>().AsNoTracking()
            .AnyAsync(p => p.VenueId == dto.VenueId && p.Code == dto.Code, ct);
        if (codeTaken)
            return Conflict(new { error = "A promotion with this code already exists for this venue." });

        var promotion = new Promotion
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Code = dto.Code,
            Description = dto.Description,
            DiscountType = dto.DiscountType,
            DiscountValue = dto.DiscountValue,
            IsActive = true,
            StartsAt = dto.StartsAt,
            EndsAt = dto.EndsAt,
            MaxRedemptions = dto.MaxRedemptions,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<Promotion>().Add(promotion);
        await _db.SaveChangesAsync(ct);

        return Ok(new { id = promotion.Id });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdatePromotionDto dto, CancellationToken ct)
    {
        var promotion = await _db.Set<Promotion>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (promotion is null)
            return NotFound();

        if (dto.Description is not null) promotion.Description = dto.Description;
        if (dto.IsActive is not null) promotion.IsActive = dto.IsActive.Value;
        if (dto.StartsAt is not null) promotion.StartsAt = dto.StartsAt;
        if (dto.EndsAt is not null) promotion.EndsAt = dto.EndsAt;
        if (dto.MaxRedemptions is not null) promotion.MaxRedemptions = dto.MaxRedemptions;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var promotion = await _db.Set<Promotion>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (promotion is null)
            return NotFound();

        _db.Set<Promotion>().Remove(promotion);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// Not role-gated — redeeming a promo code at checkout is a normal
    /// front-of-house/customer-facing action, same reasoning as
    /// DiningTablesController.UpdateStatus. See
    /// PromotionService.RedeemAsync's doc comment for the validation
    /// and mutual-exclusivity-with-manual-discounts rules.
    /// </summary>
    [HttpPost("redeem")]
    public async Task<IActionResult> Redeem([FromQuery] Guid orderId, [FromBody] RedeemPromotionDto dto, CancellationToken ct)
    {
        var result = await _service.RedeemAsync(orderId, dto.Code, ct);
        return result.Success ? Ok(new { discountAmount = result.DiscountAmount }) : Conflict(new { error = result.Error });
    }
}
