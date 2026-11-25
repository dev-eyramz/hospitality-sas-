using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record TaxRateDto(Guid Id, string? Category, decimal RatePercentage, bool IsActive);
public record SetTaxRateDto(string? Category, decimal RatePercentage);
public record UpdateTaxRateDto(decimal RatePercentage);

/// <summary>
/// Owner/Manager only — a wrong tax rate here has real financial and
/// compliance consequences for the venue, same sensitivity class as
/// compensation data elsewhere in this API.
/// </summary>
[ApiController]
[Route("api/v1/tax-rates")]
[Authorize(Roles = "Owner,Manager")]
[RequireModuleEntitlement("finance_accounting")]
public class TaxRatesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public TaxRatesController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid venueId, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var result = await _db.Set<TaxRate>().AsNoTracking()
            .Where(r => r.VenueId == venueId)
            .OrderBy(r => r.Category ?? "")
            .Select(r => new TaxRateDto(r.Id, r.Category, r.RatePercentage, r.IsActive))
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    /// <summary>
    /// Upsert by (venue, category) — setting a rate for a category
    /// that already has one updates it rather than erroring, since
    /// "change our tax rate" is the common case, not "reject because
    /// one already exists" (mirrors how StaffManagementService.SetCompensationAsync
    /// treats a new compensation record as the normal path, not an
    /// error case the exclusion constraint should reject).
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Set([FromBody] SetTaxRateDto dto, [FromQuery] Guid venueId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");

        if (dto.RatePercentage < 0 || dto.RatePercentage > 1)
            return BadRequest("Rate must be between 0 and 1 (e.g. 0.0825 for 8.25%).");

        var existing = await _db.Set<TaxRate>()
            .FirstOrDefaultAsync(r => r.VenueId == venueId && r.Category == dto.Category, ct);

        if (existing is not null)
        {
            existing.RatePercentage = dto.RatePercentage;
            existing.IsActive = true;
        }
        else
        {
            _db.Set<TaxRate>().Add(new TaxRate
            {
                Id = Guid.NewGuid(),
                TenantId = _tenantContext.TenantId.Value,
                VenueId = venueId,
                Category = dto.Category,
                RatePercentage = dto.RatePercentage,
                IsActive = true,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var rate = await _db.Set<TaxRate>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rate is null)
            return NotFound();

        return Ok(new TaxRateDto(rate.Id, rate.Category, rate.RatePercentage, rate.IsActive));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        var rate = await _db.Set<TaxRate>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rate is null)
            return NotFound();

        rate.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTaxRateDto dto, CancellationToken ct)
    {
        if (dto.RatePercentage < 0 || dto.RatePercentage > 1)
            return BadRequest("Rate must be between 0 and 1 (e.g. 0.0825 for 8.25%).");

        var rate = await _db.Set<TaxRate>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rate is null)
            return NotFound();

        rate.RatePercentage = dto.RatePercentage;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }
}
