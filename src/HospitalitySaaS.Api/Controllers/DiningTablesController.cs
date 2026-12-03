using System.Security.Claims;
using System.Text.Json.Serialization;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record TableDto(Guid Id, string Label, int SeatCapacity, string Status, Guid? SectionId, decimal? PosX, decimal? PosY, string? PhotoUrl);
public record CreateTableDto(Guid VenueId, string Label, int SeatCapacity, Guid? SectionId, decimal? PosX, decimal? PosY);
public record UpdateTableDto(string? Label, int? SeatCapacity, Guid? SectionId, decimal? PosX, decimal? PosY);
public record UpdateTableStatusDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] TableStatus Status);
public record CombineTablesDto(Guid VenueId, List<Guid> DiningTableIds);

[ApiController]
[Route("api/v1/dining-tables")]
[RequireModuleEntitlement("tables_reservations")]
public class DiningTablesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly FileUploadService _fileUploadService;
    private readonly TenantStorageQuotaService _storageQuota;

    public DiningTablesController(
        AppDbContext db,
        ITenantContext tenantContext,
        FileUploadService fileUploadService,
        TenantStorageQuotaService storageQuota)
    {
        _db = db;
        _tenantContext = tenantContext;
        _fileUploadService = fileUploadService;
        _storageQuota = storageQuota;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid venueId, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var result = await _db.Set<DiningTable>().AsNoTracking()
            .Where(t => t.VenueId == venueId && t.IsActive)
            .OrderBy(t => t.Label)
            .Select(t => new TableDto(t.Id, t.Label, t.SeatCapacity, t.Status.ToString(), t.SectionId, t.PosX, t.PosY, t.PhotoUrl))
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var table = await _db.Set<DiningTable>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (table is null || !table.IsActive)
            return NotFound();

        return Ok(new
        {
            table.Id, table.VenueId, table.Label, table.SeatCapacity, Status = table.Status.ToString(),
            table.SectionId, table.PosX, table.PosY, table.PhotoUrl
        });
    }

    [HttpPost("{id:guid}/photos")]
    [Authorize(Roles = "Owner,Manager")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadPhoto(Guid id, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "No file was uploaded." });

        var table = await _db.Set<DiningTable>().FirstOrDefaultAsync(item => item.Id == id && item.IsActive, ct);
        if (table is null)
            return NotFound();

        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        Guid? uploadedBy = Guid.TryParse(userIdValue, out var userId) ? userId : null;
        await using var stream = file.OpenReadStream();
        var result = await _fileUploadService.UploadAsync(
            uploadedBy, file.FileName, file.ContentType, file.Length, stream, ct);
        if (!result.Success || result.Url is null)
            return result.QuotaExceeded
                ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.Error })
                : BadRequest(new { error = result.Error ?? "Table photo upload failed." });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(table.TenantId, ct);
        table.PhotoUrl = result.Url;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(new { photoUrl = result.Url });
    }

    [HttpDelete("{id:guid}/photos")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> DeletePhoto(Guid id, CancellationToken ct)
    {
        var table = await _db.Set<DiningTable>().FirstOrDefaultAsync(item => item.Id == id && item.IsActive, ct);
        if (table is null)
            return NotFound();
        table.PhotoUrl = null;
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateTableDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");

        var table = new DiningTable
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Label = dto.Label,
            SeatCapacity = dto.SeatCapacity,
            SectionId = dto.SectionId,
            PosX = dto.PosX,
            PosY = dto.PosY,
            Status = TableStatus.Available
        };

        _db.Set<DiningTable>().Add(table);
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(List), new { venueId = dto.VenueId }, new { id = table.Id });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTableDto dto, CancellationToken ct)
    {
        var table = await _db.Set<DiningTable>().FirstOrDefaultAsync(t => t.Id == id && t.IsActive, ct);
        if (table is null)
            return NotFound();

        if (dto.Label is not null) table.Label = dto.Label;
        if (dto.SeatCapacity is not null) table.SeatCapacity = dto.SeatCapacity.Value;
        if (dto.SectionId is not null) table.SectionId = dto.SectionId;
        if (dto.PosX is not null) table.PosX = dto.PosX;
        if (dto.PosY is not null) table.PosY = dto.PosY;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Archive(Guid id, CancellationToken ct)
    {
        var rowsAffected = await _db.Set<DiningTable>().Where(t => t.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(t => t.IsActive, false), ct);

        return rowsAffected == 0 ? NotFound() : Ok();
    }

    /// <summary>
    /// The floor-facing "seat this table" / "clear this table" action —
    /// distinct from Update, which edits the table's static
    /// label/capacity, not its live service state. Deliberately not
    /// role-gated: a server marking a table occupied or available is a
    /// normal front-of-house action, not a management one (same
    /// reasoning as MenuItemsController.SetAvailability).
    /// </summary>
    [HttpPost("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateTableStatusDto dto, CancellationToken ct)
    {
        var rowsAffected = await _db.Set<DiningTable>().Where(t => t.Id == id && t.IsActive).ExecuteUpdateAsync(
            s => s.SetProperty(t => t.Status, dto.Status), ct);

        return rowsAffected == 0 ? NotFound() : Ok();
    }

    /// <summary>
    /// Closes "Table combining" — creates a TableCombination linking
    /// every listed table, and marks each Occupied (a combined set is,
    /// by definition, in use for one party). See
    /// 049_dining_sections_table_combining_and_promotions.sql's doc
    /// comment for why this is a separate grouping fact rather than a
    /// change to the tables' own status model. Rejects any table
    /// that's part of an already-active (unreleased) combination —
    /// combining is not transitive/mergeable in this first pass.
    /// </summary>
    [HttpPost("combine")]
    public async Task<IActionResult> Combine([FromBody] CombineTablesDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });
        if (dto.DiningTableIds.Count < 2)
            return BadRequest(new { error = "At least two tables are required to combine." });

        var tables = await _db.Set<DiningTable>()
            .Where(t => dto.DiningTableIds.Contains(t.Id) && t.VenueId == dto.VenueId && t.IsActive)
            .ToListAsync(ct);
        if (tables.Count != dto.DiningTableIds.Distinct().Count())
            return Conflict(new { error = "One or more tables were not found, inactive, or not in this venue." });

        var alreadyCombined = await _db.Set<TableCombinationMember>()
            .Join(_db.Set<TableCombination>(), m => m.TableCombinationId, c => c.Id, (m, c) => new { m, c })
            .Where(x => x.c.ReleasedAt == null && dto.DiningTableIds.Contains(x.m.DiningTableId))
            .AnyAsync(ct);
        if (alreadyCombined)
            return Conflict(new { error = "One or more tables are already part of an active combination." });

        var combination = new TableCombination
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.Set<TableCombination>().Add(combination);

        foreach (var table in tables)
        {
            _db.Set<TableCombinationMember>().Add(new TableCombinationMember { TableCombinationId = combination.Id, DiningTableId = table.Id });
            table.Status = TableStatus.Occupied;
        }

        await _db.SaveChangesAsync(ct);
        return Ok(new { id = combination.Id, combinedCapacity = tables.Sum(t => t.SeatCapacity) });
    }

    /// <summary>
    /// Releases a combination — does NOT automatically change the
    /// member tables' status back to Available, since the party might
    /// still be seated (they've just... not left yet). Releasing the
    /// combination and clearing a table are two independent facts,
    /// same as UpdateStatus already being separate from everything
    /// else on this controller.
    /// </summary>
    [HttpPost("combinations/{id:guid}/release")]
    public async Task<IActionResult> ReleaseCombination(Guid id, CancellationToken ct)
    {
        var rowsAffected = await _db.Set<TableCombination>()
            .Where(c => c.Id == id && c.ReleasedAt == null)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.ReleasedAt, DateTimeOffset.UtcNow), ct);

        return rowsAffected == 0 ? NotFound() : Ok();
    }
}
