using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record InventoryCategoryDto(Guid Id, Guid VenueId, string Name);
public record CreateInventoryCategoryDto(Guid VenueId, string Name);
public record UpdateInventoryCategoryDto(string Name);

/// <summary>Closes "Category management" for inventory items.</summary>
[ApiController]
[Route("api/v1/inventory-categories")]
[RequireModuleEntitlement("inventory_stock")]
public class InventoryCategoriesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public InventoryCategoriesController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid venueId, CancellationToken ct)
    {
        var categories = await _db.Set<InventoryCategory>().AsNoTracking()
            .Where(c => c.VenueId == venueId)
            .OrderBy(c => c.Name)
            .Select(c => new InventoryCategoryDto(c.Id, c.VenueId, c.Name))
            .ToListAsync(ct);

        return Ok(categories);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateInventoryCategoryDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });

        var nameTaken = await _db.Set<InventoryCategory>().AsNoTracking()
            .AnyAsync(c => c.VenueId == dto.VenueId && c.Name == dto.Name, ct);
        if (nameTaken)
            return Conflict(new { error = "A category with this name already exists for this venue." });

        var category = new InventoryCategory
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Name = dto.Name,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<InventoryCategory>().Add(category);
        await _db.SaveChangesAsync(ct);

        return Ok(new { id = category.Id });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateInventoryCategoryDto dto, CancellationToken ct)
    {
        var category = await _db.Set<InventoryCategory>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null)
            return NotFound();

        category.Name = dto.Name;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var category = await _db.Set<InventoryCategory>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null)
            return NotFound();

        _db.Set<InventoryCategory>().Remove(category);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }
}
