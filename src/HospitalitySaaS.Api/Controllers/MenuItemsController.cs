using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using HospitalitySaaS.Api.Storefront;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record MenuItemDto(
    Guid Id, string Name, string? Category, decimal Price, bool IsAvailable,
    Guid? KitchenStationId, string? PhotoUrl, Guid? MenuCategoryId,
    string? Sku = null, string? Description = null, string? CurrencyCode = null);
public record CreateMenuItemDto(Guid VenueId, string Name, string? Description, string? Category, decimal Price, Guid? KitchenStationId, Guid? MenuCategoryId = null, string? Sku = null);
public record AddIngredientDto(Guid InventoryItemId, decimal QuantityRequired);
public record SetAvailabilityDto(bool IsAvailable, string? Reason);
public record UpdateMenuItemDto(string? Name, string? Description, string? Category, decimal? Price, Guid? KitchenStationId, Guid? MenuCategoryId = null, bool ClearMenuCategory = false, string? Sku = null, bool ClearSku = false);
public record BulkPriceUpdateLineDto(Guid MenuItemId, decimal NewPrice);
public record BulkPriceUpdateDto(List<BulkPriceUpdateLineDto> Updates);

[ApiController]
[Route("api/v1/menu-items")]
[RequireModuleEntitlement("menu_catalog")]
public class MenuItemsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly FileUploadService _fileUploadService;
    private readonly TenantStorageQuotaService _storageQuota;
    private readonly StorefrontChannelSyncService _channelSync;

    public MenuItemsController(
        AppDbContext db,
        ITenantContext tenantContext,
        FileUploadService fileUploadService,
        TenantStorageQuotaService storageQuota,
        StorefrontChannelSyncService channelSync)
    {
        _db = db;
        _tenantContext = tenantContext;
        _fileUploadService = fileUploadService;
        _storageQuota = storageQuota;
        _channelSync = channelSync;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? venueId, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.Set<MenuItem>().AsNoTracking().Where(m => m.IsActive);
        if (venueId is not null)
            query = query.Where(m => m.VenueId == venueId);

        var result = await query
            .OrderBy(m => m.Category).ThenBy(m => m.Name)
            .Select(m => new MenuItemDto(
                m.Id, m.Name, m.Category, m.Price, m.IsAvailable, m.KitchenStationId,
                m.PhotoUrl, m.MenuCategoryId, m.Sku, m.Description,
                m.Venue!.CurrencyCode ?? _db.Tenants
                    .Where(tenant => tenant.Id == m.TenantId)
                    .Select(tenant => tenant.CurrencyCode)
                    .FirstOrDefault()))
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateMenuItemDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");
        var sku = string.IsNullOrWhiteSpace(dto.Sku) ? null : dto.Sku.Trim();
        if (sku?.Length > 100)
            return BadRequest(new { error = "SKU cannot exceed 100 characters." });
        if (sku is not null && await _db.MenuItems.AnyAsync(
                item => item.VenueId == dto.VenueId && item.Sku != null && item.Sku.ToLower() == sku.ToLower(), ct))
            return Conflict(new { error = "A menu item with this SKU already exists for the venue." });
        if (dto.MenuCategoryId is not null
            && !await _db.Set<MenuCategory>().AnyAsync(c => c.Id == dto.MenuCategoryId && c.VenueId == dto.VenueId, ct))
            return BadRequest(new { error = "Menu category must belong to the selected venue." });

        var item = new MenuItem
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Name = dto.Name,
            Sku = sku,
            Description = dto.Description,
            Category = dto.Category,
            MenuCategoryId = dto.MenuCategoryId,
            Price = dto.Price,
            KitchenStationId = dto.KitchenStationId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<MenuItem>().Add(item);
        await _channelSync.StageMenuItemChangeAsync(item, "upsert", ct);
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(Get), new { id = item.Id }, new { id = item.Id });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var item = await _db.Set<MenuItem>().AsNoTracking()
            .Where(menuItem => menuItem.Id == id && menuItem.IsActive)
            .Select(menuItem => new
            {
                menuItem.Id,
                menuItem.VenueId,
                menuItem.Name,
                menuItem.Description,
                menuItem.Category,
                menuItem.MenuCategoryId,
                menuItem.Price,
                menuItem.IsAvailable,
                menuItem.KitchenStationId,
                menuItem.PhotoUrl,
                menuItem.Sku,
                CurrencyCode = menuItem.Venue!.CurrencyCode ?? _db.Tenants
                    .Where(tenant => tenant.Id == menuItem.TenantId)
                    .Select(tenant => tenant.CurrencyCode)
                    .FirstOrDefault(),
                menuItem.CreatedAt
            })
            .FirstOrDefaultAsync(ct);
        if (item is null)
            return NotFound();

        return Ok(item);
    }

    /// <summary>
    /// Same "old upload row/file left behind, only the pointer moves"
    /// posture as StaffMembersController.UploadPhoto — see
    /// 043_file_uploads.sql's doc comment.
    /// </summary>
    [HttpPost("{id:guid}/photos")]
    [Authorize(Roles = "Owner,Manager")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadPhoto(Guid id, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "No file was uploaded." });

        var item = await _db.Set<MenuItem>().FirstOrDefaultAsync(m => m.Id == id && m.IsActive, ct);
        if (item is null)
            return NotFound();

        await using var stream = file.OpenReadStream();
        var result = await _fileUploadService.UploadAsync(null, file.FileName, file.ContentType, file.Length, stream, ct);
        if (!result.Success)
            return result.QuotaExceeded
                ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.Error })
                : BadRequest(new { error = result.Error });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(item.TenantId, ct);
        item.PhotoUrl = result.Url;
        await _channelSync.StageMenuItemChangeAsync(item, "upsert", ct);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Ok(new { photoUrl = result.Url });
    }

    /// <summary>
    /// Clears the photo pointer — mirrors the audit's
    /// "DELETE /menu-items/{id}/photos/{photoId}" shape loosely (this
    /// codebase only ever tracks ONE current photo per menu item, not
    /// a gallery, so there's no photoId to disambiguate — this just
    /// removes the one that's set).
    /// </summary>
    [HttpDelete("{id:guid}/photos")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> DeletePhoto(Guid id, CancellationToken ct)
    {
        var item = await _db.Set<MenuItem>().FirstOrDefaultAsync(m => m.Id == id && m.IsActive, ct);
        if (item is null)
            return NotFound();

        item.PhotoUrl = null;
        await _channelSync.StageMenuItemChangeAsync(item, "upsert", ct);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateMenuItemDto dto, CancellationToken ct)
    {
        var item = await _db.Set<MenuItem>().FirstOrDefaultAsync(m => m.Id == id && m.IsActive, ct);
        if (item is null)
            return NotFound();

        if (dto.MenuCategoryId is not null
            && !await _db.Set<MenuCategory>().AnyAsync(c => c.Id == dto.MenuCategoryId && c.VenueId == item.VenueId, ct))
            return BadRequest(new { error = "Menu category must belong to the item's venue." });

        var sku = dto.ClearSku || string.IsNullOrWhiteSpace(dto.Sku) ? null : dto.Sku.Trim();
        if (sku?.Length > 100)
            return BadRequest(new { error = "SKU cannot exceed 100 characters." });
        if (sku is not null && await _db.MenuItems.AnyAsync(candidate =>
                candidate.Id != id && candidate.VenueId == item.VenueId
                && candidate.Sku != null && candidate.Sku.ToLower() == sku.ToLower(), ct))
            return Conflict(new { error = "A menu item with this SKU already exists for the venue." });

        if (dto.Name is not null) item.Name = dto.Name;
        if (dto.ClearSku || dto.Sku is not null) item.Sku = sku;
        if (dto.Description is not null) item.Description = dto.Description;
        if (dto.Category is not null) item.Category = dto.Category;
        if (dto.Price is not null) item.Price = dto.Price.Value;
        if (dto.KitchenStationId is not null) item.KitchenStationId = dto.KitchenStationId;
        if (dto.ClearMenuCategory) item.MenuCategoryId = null;
        else if (dto.MenuCategoryId is not null) item.MenuCategoryId = dto.MenuCategoryId;

        await _channelSync.StageMenuItemChangeAsync(item, "upsert", ct);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// Soft-delete via IsActive, same flag SetAvailability toggles for
    /// "86'd but still on the menu" — the distinction is List() already
    /// filters IsActive but not IsAvailable, so a deleted item
    /// disappears from listings entirely while an 86'd one still shows
    /// as unavailable. Existing order history keeps its
    /// MenuItemNameSnapshot regardless (see OrderLineItem), so this
    /// never corrupts past orders.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var item = await _db.Set<MenuItem>().FirstOrDefaultAsync(m => m.Id == id && m.IsActive, ct);
        if (item is null) return NotFound();
        item.IsActive = false;
        await _channelSync.StageMenuItemChangeAsync(item, "delete", ct);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPost("{id:guid}/ingredients")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> AddIngredient(Guid id, [FromBody] AddIngredientDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");

        var menuItem = await _db.Set<MenuItem>().AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (menuItem is null)
            return NotFound();

        var ingredient = new MenuItemIngredient
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            MenuItemId = id,
            InventoryItemId = dto.InventoryItemId,
            QuantityRequired = dto.QuantityRequired
        };

        _db.Set<MenuItemIngredient>().Add(ingredient);
        await _db.SaveChangesAsync(ct);

        return Ok(new { id = ingredient.Id });
    }

    /// <summary>
    /// Closes "Recipe / ingredient management (GET .../recipe)" —
    /// AddIngredient above already covered the POST half; this is the
    /// read side that was missing (a menu item's ingredients were
    /// write-only before this).
    /// </summary>
    [HttpGet("{id:guid}/recipe")]
    public async Task<IActionResult> GetRecipe(Guid id, CancellationToken ct)
    {
        var exists = await _db.Set<MenuItem>().AsNoTracking().AnyAsync(m => m.Id == id, ct);
        if (!exists)
            return NotFound();

        var ingredients = await _db.Set<MenuItemIngredient>().AsNoTracking()
            .Where(i => i.MenuItemId == id)
            .Join(_db.Set<InventoryItem>(), i => i.InventoryItemId, inv => inv.Id, (i, inv) => new
            {
                i.Id, i.InventoryItemId, InventoryItemName = inv.Name, Unit = inv.Unit.ToString(), i.QuantityRequired
            })
            .ToListAsync(ct);

        return Ok(ingredients);
    }

    [HttpDelete("{id:guid}/ingredients/{ingredientId:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RemoveIngredient(Guid id, Guid ingredientId, CancellationToken ct)
    {
        var ingredient = await _db.Set<MenuItemIngredient>()
            .FirstOrDefaultAsync(i => i.Id == ingredientId && i.MenuItemId == id, ct);
        if (ingredient is null)
            return NotFound();

        _db.Set<MenuItemIngredient>().Remove(ingredient);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// Sums QuantityRequired * InventoryItem.UnitCost across every
    /// ingredient. UnitCost is nullable (see
    /// 048_menu_and_inventory_costing.sql — an item never received via
    /// a PO and never manually priced has no cost basis), so
    /// MissingCostIngredientCount surfaces how many ingredients
    /// couldn't be priced rather than silently treating an unknown
    /// cost as zero (which would understate the total and make an
    /// incomplete recipe look artificially cheap). TotalCost is null,
    /// not a partial sum, whenever any ingredient is missing a cost —
    /// a partial number that LOOKS complete is worse than an honest
    /// "can't compute this yet."
    /// </summary>
    [HttpGet("{id:guid}/cost")]
    public async Task<IActionResult> GetCost(Guid id, CancellationToken ct)
    {
        var exists = await _db.Set<MenuItem>().AsNoTracking().AnyAsync(m => m.Id == id, ct);
        if (!exists)
            return NotFound();

        var ingredients = await _db.Set<MenuItemIngredient>().AsNoTracking()
            .Where(i => i.MenuItemId == id)
            .Join(_db.Set<InventoryItem>(), i => i.InventoryItemId, inv => inv.Id, (i, inv) => new
            {
                InventoryItemName = inv.Name, i.QuantityRequired, inv.UnitCost
            })
            .ToListAsync(ct);

        var missingCostCount = ingredients.Count(i => i.UnitCost is null);
        decimal? totalCost = missingCostCount == 0
            ? ingredients.Sum(i => i.QuantityRequired * i.UnitCost!.Value)
            : null;

        return Ok(new
        {
            TotalCost = totalCost,
            MissingCostIngredientCount = missingCostCount,
            Ingredients = ingredients.Select(i => new
            {
                i.InventoryItemName, i.QuantityRequired,
                LineCost = i.UnitCost is null ? (decimal?)null : i.QuantityRequired * i.UnitCost.Value
            })
        });
    }

    /// <summary>
    /// All-or-nothing within one transaction (EF's default
    /// SaveChangesAsync behavior — either every price in the batch
    /// updates or none do) rather than applying each line
    /// independently and reporting partial success, since a bulk price
    /// change is usually a single business decision (e.g. "10% price
    /// increase across the menu") that shouldn't half-apply.
    /// </summary>
    [HttpPost("bulk-price-update")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> BulkPriceUpdate([FromBody] BulkPriceUpdateDto dto, CancellationToken ct)
    {
        if (dto.Updates.Count == 0)
            return BadRequest(new { error = "No updates provided." });

        var ids = dto.Updates.Select(u => u.MenuItemId).ToList();
        var items = await _db.Set<MenuItem>().Where(m => ids.Contains(m.Id) && m.IsActive).ToListAsync(ct);

        if (items.Count != ids.Distinct().Count())
            return Conflict(new { error = "One or more menu item ids were not found or are not active." });

        var priceById = dto.Updates.ToDictionary(u => u.MenuItemId, u => u.NewPrice);
        foreach (var item in items)
            item.Price = priceById[item.Id];

        await _channelSync.StageMenuItemsChangeAsync(items, "upsert", ct);
        await _db.SaveChangesAsync(ct);
        return Ok(new { updatedCount = items.Count });
    }

    /// <summary>
    /// "Can we still sell this right now" — explodes the recipe and
    /// checks current stock against it, WITHOUT reserving anything.
    /// This is advisory for a menu display; the authoritative check
    /// happens transactionally inside OrderService.PlaceOrderAsync, so
    /// stock can still change between this call and an actual order.
    /// </summary>
    [HttpGet("{id:guid}/availability")]
    public async Task<IActionResult> CheckAvailability(Guid id, CancellationToken ct)
    {
        var menuItem = await _db.Set<MenuItem>().AsNoTracking()
            .Include(m => m.Ingredients)
            .FirstOrDefaultAsync(m => m.Id == id, ct);

        if (menuItem is null)
            return NotFound();

        if (!menuItem.IsActive || !menuItem.IsAvailable)
            return Ok(new { available = false, reason = "Manually marked unavailable." });

        foreach (var ingredient in menuItem.Ingredients)
        {
            var stock = await _db.Set<InventoryItem>().AsNoTracking()
                .Where(i => i.Id == ingredient.InventoryItemId)
                .Select(i => (decimal?)i.CurrentQuantity)
                .FirstOrDefaultAsync(ct);

            if (stock is null || stock < ingredient.QuantityRequired)
                return Ok(new { available = false, reason = $"Insufficient stock for ingredient {ingredient.InventoryItemId}." });
        }

        return Ok(new { available = true, reason = (string?)null });
    }

    /// <summary>
    /// The kitchen-facing "86 this" action — flips IsAvailable off
    /// (or back on) independent of actual stock levels, for cases
    /// stock tracking can't cover (the fryer broke, the special sold
    /// out faster than the recipe's ingredient count implied, etc).
    /// Publishes an outbox event so a live menu/POS display can react —
    /// same real-time-vs-polling caveat as Kitchen.TicketFired: the
    /// outbox's 5-second poll is fine for "update the online menu",
    /// not truly instant for a busy dinner service.
    ///
    /// Deliberately NOT role-gated to Owner/Manager like the other
    /// mutating endpoints in this controller — a line cook needs to be
    /// able to 86 an item the moment the walk-in runs out, without
    /// waiting for a manager to be free. Any authenticated staff
    /// member (the global fallback policy already requires that much)
    /// can call this.
    /// </summary>
    [HttpPost("{id:guid}/availability")]
    public async Task<IActionResult> SetAvailability(Guid id, [FromBody] SetAvailabilityDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");

        var item = await _db.Set<MenuItem>().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (item is null)
            return NotFound();
        item.IsAvailable = dto.IsAvailable;
        await _channelSync.StageMenuItemChangeAsync(item, "upsert", ct);

        _db.PublishOutboxEvent(_tenantContext.TenantId.Value, dto.IsAvailable ? "MenuItem.Restored" : "MenuItem.EightySixed", new
        {
            MenuItemId = id,
            dto.Reason
        });
        await _db.SaveChangesAsync(ct);

        return Ok();
    }
}
