using HospitalitySaaS.Application.Inventory;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record InventoryCountDto(Guid Id, Guid VenueId, string Status, string? Notes, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);
public record InventoryCountLineDto(Guid InventoryItemId, string Name, decimal SystemQuantity, decimal CountedQuantity, bool IsCounted);
public record StartInventoryCountDto(Guid VenueId, string? Notes);
public record RecordCountLineDto(decimal CountedQuantity);

/// <summary>Closes "Inventory counts / audits" — see InventoryService's StartCountAsync/RecordCountLineAsync/CompleteCountAsync doc comments.</summary>
[ApiController]
[Route("api/v1/inventory-counts")]
[Authorize(Roles = "Owner,Manager")]
[RequireModuleEntitlement("inventory_stock")]
public class InventoryCountsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly InventoryService _service;

    public InventoryCountsController(AppDbContext db, InventoryService service)
    {
        _db = db;
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid venueId, CancellationToken ct)
    {
        var counts = await _db.Set<InventoryCount>().AsNoTracking()
            .Where(c => c.VenueId == venueId)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new InventoryCountDto(c.Id, c.VenueId, c.Status, c.Notes, c.CreatedAt, c.CompletedAt))
            .ToListAsync(ct);

        return Ok(counts);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var count = await _db.Set<InventoryCount>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (count is null)
            return NotFound();

        var lines = await _db.Set<InventoryCountLine>().AsNoTracking()
            .Where(l => l.InventoryCountId == id)
            .Join(_db.Set<InventoryItem>(), l => l.InventoryItemId, i => i.Id, (l, i) => new InventoryCountLineDto(
                i.Id, i.Name, l.SystemQuantity, l.CountedQuantity, l.IsCounted))
            .ToListAsync(ct);

        return Ok(new { count.Id, count.VenueId, count.Status, count.Notes, count.CreatedAt, count.CompletedAt, Lines = lines });
    }

    [HttpPost]
    public async Task<IActionResult> Start([FromBody] StartInventoryCountDto dto, CancellationToken ct)
    {
        var id = await _service.StartCountAsync(dto.VenueId, dto.Notes, ct);
        return id is null ? NotFound(new { error = "Venue not found." }) : Ok(new { id });
    }

    [HttpPut("{id:guid}/lines/{inventoryItemId:guid}")]
    public async Task<IActionResult> RecordLine(Guid id, Guid inventoryItemId, [FromBody] RecordCountLineDto dto, CancellationToken ct)
    {
        if (dto.CountedQuantity < 0)
            return BadRequest(new { error = "Counted quantity cannot be negative." });

        var result = await _service.RecordCountLineAsync(id, inventoryItemId, dto.CountedQuantity, ct);
        if (result.Success)
            return Ok();
        if (result.NotFound)
            return NotFound(new { error = result.Error });
        return Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id, CancellationToken ct)
    {
        var result = await _service.CompleteCountAsync(id, ct);
        return result.Success ? Ok(new { adjustedLineCount = result.AdjustedLineCount }) : Conflict(new { error = result.Error });
    }
}
