using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record VenueDto(
    Guid Id,
    string Name,
    string VenueType,
    DateTimeOffset CreatedAt,
    TimeOnly? HotelCheckInTime,
    TimeOnly? HotelCheckOutTime,
    int? HotelEarlyCheckInMinutes,
    int? HotelLateCheckOutMinutes);
public record CreateVenueDto(string Name, string VenueType);
public record UpdateVenueDto(
    string? Name,
    string? VenueType,
    decimal? Latitude,
    decimal? Longitude,
    TimeOnly? HotelCheckInTime = null,
    TimeOnly? HotelCheckOutTime = null,
    int? HotelEarlyCheckInMinutes = null,
    int? HotelLateCheckOutMinutes = null);
public record VenueHoursDto(string? OperatingHours);

[ApiController]
[Route("api/v1/venues")]
public class VenuesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public VenuesController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool activeOnly, [FromQuery] PageRequest page, CancellationToken ct)
    {
        // No explicit tenant_id filter here — the DbContext global
        // query filter + RLS both apply automatically. This is the
        // whole point of the architecture: a controller author cannot
        // forget tenant scoping even if they try.
        //
        // activeOnly defaults to false so existing callers keep seeing
        // every venue (archived or not) exactly as before — archiving
        // is opt-in to filter on, not a behavior change to this
        // endpoint's default response shape.
        var query = _db.Venues.AsNoTracking().AsQueryable();
        if (activeOnly)
            query = query.Where(v => v.IsActive);

        var result = await query
            .OrderByDescending(v => v.CreatedAt)
            .Select(v => new VenueDto(
                v.Id, v.Name, v.VenueType.ToString(), v.CreatedAt,
                v.HotelCheckInTime, v.HotelCheckOutTime,
                v.HotelEarlyCheckInMinutes, v.HotelLateCheckOutMinutes))
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var venue = await _db.Venues.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct);
        if (venue is null)
            return NotFound();

        return Ok(new
        {
            venue.Id, venue.Name, VenueType = venue.VenueType.ToString(),
            venue.Latitude, venue.Longitude, venue.IsActive, venue.OperatingHours,
            venue.HotelCheckInTime, venue.HotelCheckOutTime,
            venue.HotelEarlyCheckInMinutes, venue.HotelLateCheckOutMinutes,
            venue.CreatedAt
        });
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<ActionResult<VenueDto>> Create([FromBody] CreateVenueDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");

        if (!Enum.TryParse<VenueType>(dto.VenueType, ignoreCase: true, out var venueType))
            return BadRequest($"Unknown venue type '{dto.VenueType}'.");

        var venue = new Venue
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            Name = dto.Name,
            VenueType = venueType,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Venues.Add(venue);
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(List), new VenueDto(
            venue.Id, venue.Name, venue.VenueType.ToString(), venue.CreatedAt,
            venue.HotelCheckInTime, venue.HotelCheckOutTime,
            venue.HotelEarlyCheckInMinutes, venue.HotelLateCheckOutMinutes));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateVenueDto dto, CancellationToken ct)
    {
        var venue = await _db.Venues.FirstOrDefaultAsync(v => v.Id == id, ct);
        if (venue is null)
            return NotFound();

        if (dto.VenueType is not null)
        {
            if (!Enum.TryParse<VenueType>(dto.VenueType, ignoreCase: true, out var venueType))
                return BadRequest($"Unknown venue type '{dto.VenueType}'.");
            venue.VenueType = venueType;
        }

        if (dto.Name is not null)
            venue.Name = dto.Name;
        if (dto.Latitude is not null)
            venue.Latitude = dto.Latitude;
        if (dto.Longitude is not null)
            venue.Longitude = dto.Longitude;
        if (dto.HotelCheckInTime is not null)
            venue.HotelCheckInTime = dto.HotelCheckInTime.Value;
        if (dto.HotelCheckOutTime is not null)
            venue.HotelCheckOutTime = dto.HotelCheckOutTime.Value;
        if (dto.HotelEarlyCheckInMinutes is not null)
        {
            if (dto.HotelEarlyCheckInMinutes is < 0 or > 1440)
                return BadRequest("Hotel early check-in allowance must be between 0 and 1440 minutes.");
            venue.HotelEarlyCheckInMinutes = dto.HotelEarlyCheckInMinutes.Value;
        }
        if (dto.HotelLateCheckOutMinutes is not null)
        {
            if (dto.HotelLateCheckOutMinutes is < 0 or > 1440)
                return BadRequest("Hotel late check-out allowance must be between 0 and 1440 minutes.");
            venue.HotelLateCheckOutMinutes = dto.HotelLateCheckOutMinutes.Value;
        }

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// Soft-archive only — never a hard DELETE. This venue is the FK
    /// target of staff, shifts, orders, menu items, and more; removing
    /// the row would either cascade-destroy years of operational
    /// history or fail outright on the FK constraints, neither of
    /// which is "delete a venue" in any useful sense. IsActive = false
    /// is what every other soft-delete flag in this codebase already
    /// does (MenuItem, InventoryItem).
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> Archive(Guid id, CancellationToken ct)
    {
        var rowsAffected = await _db.Venues.Where(v => v.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(v => v.IsActive, false), ct);

        return rowsAffected == 0 ? NotFound() : Ok();
    }

    [HttpGet("{id:guid}/hours")]
    public async Task<IActionResult> GetHours(Guid id, CancellationToken ct)
    {
        var venue = await _db.Venues.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct);
        if (venue is null)
            return NotFound();

        return Ok(new { venue.Id, venue.OperatingHours });
    }

    [HttpPut("{id:guid}/hours")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> SetHours(Guid id, [FromBody] VenueHoursDto dto, CancellationToken ct)
    {
        var rowsAffected = await _db.Venues.Where(v => v.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(v => v.OperatingHours, dto.OperatingHours), ct);

        return rowsAffected == 0 ? NotFound() : Ok();
    }
}
