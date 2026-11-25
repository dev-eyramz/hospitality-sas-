using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Reservations;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record JoinWaitlistDto(Guid VenueId, string CustomerName, string? CustomerPhone, int PartySize, int? QuotedWaitMinutes);
public record SeatWaitlistDto(Guid DiningTableId);
public record UpdateWaitlistDto(int? PartySize, int? QuotedWaitMinutes, string? CustomerName, string? CustomerPhone);

[ApiController]
[Route("api/v1/waitlist")]
[RequireModuleEntitlement("tables_reservations")]
public class WaitlistController : ControllerBase
{
    private readonly WaitlistService _service;
    private readonly AppDbContext _db;

    public WaitlistController(WaitlistService service, AppDbContext db)
    {
        _service = service;
        _db = db;
    }

    [HttpPost]
    public async Task<IActionResult> Join([FromBody] JoinWaitlistDto dto, CancellationToken ct)
    {
        var result = await _service.JoinAsync(
            new JoinWaitlistRequest(dto.VenueId, dto.CustomerName, dto.CustomerPhone, dto.PartySize, dto.QuotedWaitMinutes), ct);

        return result.Success ? Ok(new { id = result.WaitlistEntryId }) : Conflict(new { error = result.Error });
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid venueId, [FromQuery] bool activeOnly, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.Set<WaitlistEntry>().AsNoTracking().Where(w => w.VenueId == venueId);
        if (activeOnly)
            query = query.Where(w => w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Notified);

        var result = await query
            .OrderBy(w => w.JoinedAt)
            .Select(w => new
            {
                w.Id, w.CustomerName, w.CustomerPhone, w.PartySize, w.QuotedWaitMinutes,
                Status = w.Status.ToString(), w.JoinedAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpPost("{id:guid}/notify")]
    public async Task<IActionResult> Notify(Guid id, CancellationToken ct)
    {
        var result = await _service.NotifyAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/seat")]
    public async Task<IActionResult> Seat(Guid id, [FromBody] SeatWaitlistDto dto, CancellationToken ct)
    {
        var result = await _service.SeatAsync(id, dto.DiningTableId, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var result = await _service.CancelAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var entry = await _db.Set<WaitlistEntry>().AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == id, ct);
        if (entry is null)
            return NotFound();

        return Ok(new
        {
            entry.Id, entry.VenueId, entry.CustomerName, entry.CustomerPhone,
            entry.PartySize, entry.QuotedWaitMinutes,
            Status = entry.Status.ToString(), entry.DiningTableId,
            entry.JoinedAt, entry.NotifiedAt, entry.SeatedAt
        });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateWaitlistDto dto, CancellationToken ct)
    {
        var entry = await _db.Set<WaitlistEntry>().FirstOrDefaultAsync(w => w.Id == id, ct);
        if (entry is null)
            return NotFound();

        if (entry.Status != WaitlistStatus.Waiting && entry.Status != WaitlistStatus.Notified)
            return Conflict(new { error = $"Cannot update waitlist entry in '{entry.Status}' status." });

        if (dto.PartySize is not null)
            entry.PartySize = dto.PartySize.Value;
        if (dto.QuotedWaitMinutes is not null)
            entry.QuotedWaitMinutes = dto.QuotedWaitMinutes.Value;
        if (dto.CustomerName is not null)
            entry.CustomerName = dto.CustomerName;
        if (dto.CustomerPhone is not null)
            entry.CustomerPhone = dto.CustomerPhone;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var entry = await _db.Set<WaitlistEntry>().FirstOrDefaultAsync(w => w.Id == id, ct);
        if (entry is null)
            return NotFound();

        _db.Set<WaitlistEntry>().Remove(entry);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }
}
