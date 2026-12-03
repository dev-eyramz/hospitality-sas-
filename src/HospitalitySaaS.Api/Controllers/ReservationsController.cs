using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Reservations;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Infrastructure.Tenancy;

namespace HospitalitySaaS.Api.Controllers;

public record CreateReservationDto(Guid VenueId, string CustomerName, string? CustomerPhone, int PartySize, DateTimeOffset ReservationTime, string? Notes);
public record UpdateReservationDto(string? CustomerName, string? CustomerPhone, int? PartySize, DateTimeOffset? ReservationTime, string? Notes);
public record SeatReservationDto(Guid DiningTableId);
public record UpdateReservationAvailabilitySettingsDto(int ReservationDurationMinutes, int AvailabilityIntervalMinutes);

[ApiController]
[Route("api/v1/reservations")]
[RequireModuleEntitlement("tables_reservations")]
public class ReservationsController : ControllerBase
{
    private readonly ReservationService _service;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public ReservationsController(ReservationService service, AppDbContext db, ITenantContext tenantContext)
    {
        _service = service;
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet("venues/{venueId:guid}/availability-settings")]
    [Microsoft.AspNetCore.Authorization.Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetAvailabilitySettings(Guid venueId, CancellationToken ct)
    {
        var venue = await _db.Venues.AsNoTracking()
            .Where(candidate => candidate.Id == venueId && candidate.TenantId == _tenantContext.TenantId)
            .Select(candidate => new UpdateReservationAvailabilitySettingsDto(
                candidate.ReservationDurationMinutes, candidate.ReservationAvailabilityIntervalMinutes))
            .FirstOrDefaultAsync(ct);
        return venue is null ? NotFound() : Ok(venue);
    }

    [HttpPut("venues/{venueId:guid}/availability-settings")]
    [Microsoft.AspNetCore.Authorization.Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdateAvailabilitySettings(
        Guid venueId, [FromBody] UpdateReservationAvailabilitySettingsDto dto, CancellationToken ct)
    {
        if (dto.ReservationDurationMinutes is < 15 or > 1440)
            return BadRequest(new { error = "Reservation duration must be between 15 and 1440 minutes." });
        if (dto.AvailabilityIntervalMinutes is < 5 or > 240)
            return BadRequest(new { error = "Availability interval must be between 5 and 240 minutes." });

        var venue = await _db.Venues
            .FirstOrDefaultAsync(candidate => candidate.Id == venueId && candidate.TenantId == _tenantContext.TenantId, ct);
        if (venue is null)
            return NotFound();

        venue.ReservationDurationMinutes = dto.ReservationDurationMinutes;
        venue.ReservationAvailabilityIntervalMinutes = dto.AvailabilityIntervalMinutes;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateReservationDto dto, CancellationToken ct)
    {
        var result = await _service.CreateAsync(
            new CreateReservationRequest(dto.VenueId, dto.CustomerName, dto.CustomerPhone, dto.PartySize, dto.ReservationTime, dto.Notes), ct);

        return result.Success ? Ok(new { id = result.ReservationId }) : Conflict(new { error = result.Error });
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid venueId, [FromQuery] DateOnly? date, [FromQuery] ReservationStatus? status, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.Set<Reservation>().AsNoTracking().Where(r => r.VenueId == venueId);

        if (date is not null)
        {
            var dayStart = new DateTimeOffset(date.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var dayEnd = new DateTimeOffset(date.Value.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
            query = query.Where(r => r.ReservationTime >= dayStart && r.ReservationTime <= dayEnd);
        }
        if (status is not null)
            query = query.Where(r => r.Status == status);

        var result = await query
            .OrderBy(r => r.ReservationTime)
            .Select(r => new
            {
                r.Id, r.CustomerName, r.CustomerPhone, r.PartySize, r.ReservationTime,
                Status = r.Status.ToString(), r.DiningTableId, r.Notes
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    /// <summary>
    /// Capacity-based, not table-specific — see
    /// ReservationService.GetAvailabilityAsync's doc comment for why
    /// (this codebase deliberately doesn't hard-lock a table to a
    /// future reservation) and for what durationMinutes actually means
    /// here (a caller-supplied assumption, not stored data).
    /// </summary>
    [HttpGet("availability")]
    public async Task<IActionResult> Availability(
        [FromQuery] Guid venueId, [FromQuery] DateOnly date, [FromQuery] int partySize,
        [FromQuery] TimeOnly? windowStart, [FromQuery] TimeOnly? windowEnd, [FromQuery] int? durationMinutes,
        CancellationToken ct)
    {
        if (partySize <= 0)
            return BadRequest(new { error = "partySize must be greater than zero." });
        if (durationMinutes is > 0 and (< 15 or > 1440))
            return BadRequest(new { error = "durationMinutes must be between 15 and 1440 when specified." });

        var slots = await _service.GetAvailabilityAsync(
            venueId, date, partySize,
            windowStart ?? new TimeOnly(11, 0),
            windowEnd ?? new TimeOnly(21, 0),
            durationMinutes.GetValueOrDefault(),
            ct);

        return Ok(slots);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var r = await _db.Set<Reservation>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (r is null)
            return NotFound();

        return Ok(new
        {
            r.Id, r.CustomerName, r.CustomerPhone, r.PartySize, r.ReservationTime,
            Status = r.Status.ToString(), r.DiningTableId, r.Notes,
            r.CreatedAt, r.SeatedAt, r.CompletedAt, r.CancelledAt
        });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateReservationDto dto, CancellationToken ct)
    {
        var reservation = await _db.Set<Reservation>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (reservation is null)
            return NotFound();

        if (reservation.Status is ReservationStatus.Completed or ReservationStatus.Cancelled or ReservationStatus.NoShow)
            return Conflict(new { error = $"Cannot update a reservation in status {reservation.Status}." });

        if (dto.CustomerName is not null) reservation.CustomerName = dto.CustomerName;
        if (dto.CustomerPhone is not null) reservation.CustomerPhone = dto.CustomerPhone;
        if (dto.PartySize.HasValue) reservation.PartySize = dto.PartySize.Value;
        if (dto.ReservationTime.HasValue) reservation.ReservationTime = dto.ReservationTime.Value;
        if (dto.Notes is not null) reservation.Notes = dto.Notes;

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPost("{id:guid}/confirm")]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken ct)
    {
        var result = await _service.ConfirmAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/seat")]
    public async Task<IActionResult> Seat(Guid id, [FromBody] SeatReservationDto dto, CancellationToken ct)
    {
        var result = await _service.SeatAsync(id, dto.DiningTableId, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id, CancellationToken ct)
    {
        var result = await _service.CompleteAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/no-show")]
    public async Task<IActionResult> NoShow(Guid id, CancellationToken ct)
    {
        var result = await _service.MarkNoShowAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var result = await _service.CancelAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }
}
