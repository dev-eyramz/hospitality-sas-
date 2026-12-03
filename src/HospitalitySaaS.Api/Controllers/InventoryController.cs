using System.Text.Json.Serialization;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Inventory;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record InventoryItemDto(Guid Id, string Name, string Unit, decimal CurrentQuantity, decimal ReorderThreshold, Guid? InventoryCategoryId, string? Sku = null);
public record CreateInventoryItemDto(
    Guid VenueId,
    string Name,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] StockUnit Unit,
    decimal ReorderThreshold,
    Guid? InventoryCategoryId = null,
    string? Sku = null);
public record AdjustStockDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] StockMovementType MovementType,
    decimal QuantityDelta,
    string? Notes);
public record RecordWasteDto(decimal Quantity, string Reason);
public record UpdateInventoryItemDto(
    string? Name,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] StockUnit? Unit,
    decimal? ReorderThreshold,
    decimal? UnitCost,
    Guid? InventoryCategoryId,
    bool ClearInventoryCategory = false,
    string? Sku = null,
    bool ClearSku = false);

[ApiController]
[Route("api/v1/inventory-items")]
[RequireModuleEntitlement("inventory_stock")]
public class InventoryController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly InventoryService _inventoryService;

    public InventoryController(AppDbContext db, ITenantContext tenantContext, InventoryService inventoryService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _inventoryService = inventoryService;
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? venueId,
        [FromQuery] bool lowStockOnly,
        [FromQuery] string? search,
        [FromQuery] PageRequest page,
        CancellationToken ct)
    {
        var query = _db.Set<InventoryItem>().AsNoTracking().Where(i => i.IsActive);
        if (venueId is not null)
            query = query.Where(i => i.VenueId == venueId);
        if (lowStockOnly)
            query = query.Where(i => i.CurrentQuantity <= i.ReorderThreshold);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(item => EF.Functions.ILike(item.Name, $"%{term}%") ||
                                        (item.Sku != null && EF.Functions.ILike(item.Sku, $"%{term}%")));
        }

        var result = await query
            .OrderBy(i => i.Name)
            .ThenBy(i => i.Id)
            .Select(i => new InventoryItemDto(i.Id, i.Name, i.Unit.ToString(), i.CurrentQuantity, i.ReorderThreshold, i.InventoryCategoryId, i.Sku))
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateInventoryItemDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");
        var sku = string.IsNullOrWhiteSpace(dto.Sku) ? null : dto.Sku.Trim();
        if (sku?.Length > 100)
            return BadRequest(new { error = "SKU cannot exceed 100 characters." });
        if (sku is not null && await _db.InventoryItems.AnyAsync(
                item => item.VenueId == dto.VenueId && item.Sku != null && item.Sku.ToLower() == sku.ToLower(), ct))
            return Conflict(new { error = "An inventory item with this SKU already exists for the venue." });
        if (dto.InventoryCategoryId is not null
            && !await _db.Set<InventoryCategory>().AnyAsync(c => c.Id == dto.InventoryCategoryId && c.VenueId == dto.VenueId, ct))
            return BadRequest(new { error = "Inventory category must belong to the selected venue." });

        var item = new InventoryItem
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Name = dto.Name,
            Sku = sku,
            Unit = dto.Unit,
            ReorderThreshold = dto.ReorderThreshold,
            InventoryCategoryId = dto.InventoryCategoryId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<InventoryItem>().Add(item);
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(List), new { id = item.Id });
    }

    [HttpPost("{id:guid}/adjust")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Adjust(Guid id, [FromBody] AdjustStockDto dto, CancellationToken ct)
    {
        var result = await _inventoryService.AdjustAsync(id, dto.MovementType, dto.QuantityDelta, dto.Notes, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    /// <summary>
    /// Closes "Waste tracking" — a thin, purpose-named wrapper around
    /// the same AdjustAsync(MovementType.Wasted, ...) call Adjust
    /// above already supports generically; that capability already
    /// existed (StockMovementType.Wasted has been in the enum since
    /// this table's original migration), there was just no dedicated
    /// endpoint for it. Requiring Reason and always negating Quantity
    /// (a caller passes a positive "how much was wasted" number, not a
    /// signed delta) makes waste logging less error-prone than
    /// expecting every caller to remember to pass MovementType.Wasted
    /// and a negative number through the generic endpoint.
    /// </summary>
    [HttpPost("{id:guid}/waste")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Waste(Guid id, [FromBody] RecordWasteDto dto, CancellationToken ct)
    {
        if (dto.Quantity <= 0)
            return BadRequest(new { error = "Quantity must be greater than zero." });

        var result = await _inventoryService.AdjustAsync(id, StockMovementType.Wasted, -dto.Quantity, dto.Reason, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var item = await _db.Set<InventoryItem>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null || !item.IsActive)
            return NotFound();

        return Ok(new
        {
            item.Id, item.VenueId, item.Name, Unit = item.Unit.ToString(),
            item.CurrentQuantity, item.ReorderThreshold, item.InventoryCategoryId, item.Sku, item.CreatedAt
        });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateInventoryItemDto dto, CancellationToken ct)
    {
        // Deliberately does NOT touch CurrentQuantity — that's owned
        // exclusively by InventoryService.AdjustAsync, which also
        // writes the StockMovement audit row. Letting a plain field
        // update silently move the stock counter would break that
        // ledger's "every change has a movement record" guarantee.
        var item = await _db.Set<InventoryItem>().FirstOrDefaultAsync(i => i.Id == id && i.IsActive, ct);
        if (item is null)
            return NotFound();

        if (dto.InventoryCategoryId is not null
            && !await _db.Set<InventoryCategory>().AnyAsync(c => c.Id == dto.InventoryCategoryId && c.VenueId == item.VenueId, ct))
            return BadRequest(new { error = "Inventory category must belong to the item's venue." });

        var sku = dto.ClearSku || string.IsNullOrWhiteSpace(dto.Sku) ? null : dto.Sku.Trim();
        if (sku?.Length > 100)
            return BadRequest(new { error = "SKU cannot exceed 100 characters." });
        if (sku is not null && await _db.InventoryItems.AnyAsync(candidate =>
                candidate.Id != id && candidate.VenueId == item.VenueId
                && candidate.Sku != null && candidate.Sku.ToLower() == sku.ToLower(), ct))
            return Conflict(new { error = "An inventory item with this SKU already exists for the venue." });

        if (dto.Name is not null) item.Name = dto.Name;
        if (dto.ClearSku || dto.Sku is not null) item.Sku = sku;
        if (dto.Unit is not null) item.Unit = dto.Unit.Value;
        if (dto.ReorderThreshold is not null) item.ReorderThreshold = dto.ReorderThreshold.Value;
        if (dto.UnitCost is not null) item.UnitCost = dto.UnitCost.Value;
        if (dto.ClearInventoryCategory) item.InventoryCategoryId = null;
        else if (dto.InventoryCategoryId is not null) item.InventoryCategoryId = dto.InventoryCategoryId.Value;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var rowsAffected = await _db.Set<InventoryItem>().Where(i => i.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(i => i.IsActive, false), ct);

        return rowsAffected == 0 ? NotFound() : Ok();
    }

    /// <summary>
    /// Read side of the StockMovement ledger AdjustAsync writes to —
    /// this is what makes that ledger actually queryable instead of
    /// write-only.
    /// </summary>
    [HttpGet("{id:guid}/movements")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListMovements(Guid id, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.Set<StockMovement>().AsNoTracking()
            .Where(m => m.InventoryItemId == id)
            .OrderByDescending(m => m.CreatedAt)
            .Select(m => new
            {
                m.Id, MovementType = m.MovementType.ToString(), m.QuantityDelta,
                m.Notes, m.ReferenceOrderId, m.CreatedAt
            });

        return Ok(await query.ToPagedResultAsync(page, ct));
    }
}
