using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Api.Storefront;

namespace HospitalitySaaS.Api.Controllers;

public record MenuCategoryDto(Guid Id, Guid VenueId, string Name, int DisplayOrder);
public record CreateMenuCategoryDto(Guid VenueId, string Name, int DisplayOrder);
public record UpdateMenuCategoryDto(string? Name, int? DisplayOrder);

/// <summary>
/// Closes "Menu categories CRUD". See
/// 048_menu_and_inventory_costing.sql's doc comment for how this
/// relates to (and doesn't replace) menu_items.Category's existing
/// free-text field.
/// </summary>
[ApiController]
[Route("api/v1/menu-categories")]
[RequireModuleEntitlement("menu_catalog")]
public class MenuCategoriesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly StorefrontChannelSyncService _channelSync;

    public MenuCategoriesController(
        AppDbContext db, ITenantContext tenantContext, StorefrontChannelSyncService channelSync)
    {
        _db = db;
        _tenantContext = tenantContext;
        _channelSync = channelSync;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid venueId, CancellationToken ct)
    {
        var categories = await _db.Set<MenuCategory>().AsNoTracking()
            .Where(c => c.VenueId == venueId)
            .OrderBy(c => c.DisplayOrder)
            .Select(c => new MenuCategoryDto(c.Id, c.VenueId, c.Name, c.DisplayOrder))
            .ToListAsync(ct);

        return Ok(categories);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateMenuCategoryDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });

        var nameTaken = await _db.Set<MenuCategory>().AsNoTracking()
            .AnyAsync(c => c.VenueId == dto.VenueId && c.Name == dto.Name, ct);
        if (nameTaken)
            return Conflict(new { error = "A category with this name already exists for this venue." });

        var category = new MenuCategory
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Name = dto.Name,
            DisplayOrder = dto.DisplayOrder,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<MenuCategory>().Add(category);
        await _db.SaveChangesAsync(ct);

        return Ok(new { id = category.Id });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateMenuCategoryDto dto, CancellationToken ct)
    {
        var category = await _db.Set<MenuCategory>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null)
            return NotFound();

        var nameChanged = dto.Name is not null && !string.Equals(category.Name, dto.Name, StringComparison.Ordinal);
        if (dto.Name is not null) category.Name = dto.Name;
        if (dto.DisplayOrder is not null) category.DisplayOrder = dto.DisplayOrder.Value;

        if (nameChanged)
        {
            var items = await _db.MenuItems.Where(item => item.MenuCategoryId == id).ToListAsync(ct);
            await _channelSync.StageMenuItemsChangeAsync(items, "upsert", ct);
        }
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// Menu items pointed at this category are NOT deleted or blocked
    /// — the FK is ON DELETE SET NULL (see the migration), so they
    /// just lose their category assignment. See migration doc comment
    /// for why that's the right call here (same reasoning as
    /// inventory_items.inventory_category_id).
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var category = await _db.Set<MenuCategory>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null)
            return NotFound();

        var items = await _db.MenuItems.Where(item => item.MenuCategoryId == id).ToListAsync(ct);
        foreach (var item in items)
            item.MenuCategoryId = null;
        await _channelSync.StageMenuItemsChangeAsync(items, "upsert", ct);
        _db.Set<MenuCategory>().Remove(category);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }
}
