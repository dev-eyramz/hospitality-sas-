using HospitalitySaaS.Api.Authorization;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Staff;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record ClockInDto(Guid StaffMemberId, Guid VenueId, decimal Latitude, decimal Longitude, Guid? ShiftAssignmentId);
public record ClockOutDto(Guid StaffMemberId);
public record BreakDto(Guid StaffMemberId);
public record EditTimeClockEntryDto(DateTimeOffset? ClockInTime, DateTimeOffset? ClockOutTime, string? CorrectionReason);
public record ApproveTimeClockEntriesDto(Guid VenueId, DateTimeOffset From, DateTimeOffset To);

[ApiController]
[Route("api/v1/time-clock")]
[RequireModuleEntitlement("time_scheduling_attendance")]
public class TimeClockController : ControllerBase
{
    private readonly TimeClockService _service;
    private readonly AppDbContext _db;

    public TimeClockController(TimeClockService service, AppDbContext db)
    {
        _service = service;
        _db = db;
    }

    [HttpPost("clock-in")]
    public async Task<IActionResult> ClockIn([FromBody] ClockInDto dto, CancellationToken ct)
    {
        // IDOR guard — see StaffIdentityAuthorization's doc comment.
        // Without this, any authenticated Staff-role account could
        // clock in AS a different staff member.
        if (!StaffIdentityAuthorization.CallerCanActAsStaffMember(User, dto.StaffMemberId))
            return Forbid();

        var result = await _service.ClockInAsync(
            new ClockInRequest(dto.StaffMemberId, dto.VenueId, dto.Latitude, dto.Longitude, dto.ShiftAssignmentId), ct);

        if (!result.Success)
            return Conflict(new { error = result.Error });

        // geofenceVerified == false is NOT an error — see TimeClockService's
        // doc comment on why this is a flag for review, not a hard block.
        return Ok(new { id = result.EntryId, geofenceVerified = result.GeofenceVerified });
    }

    [HttpPost("clock-out")]
    public async Task<IActionResult> ClockOut([FromBody] ClockOutDto dto, CancellationToken ct)
    {
        if (!StaffIdentityAuthorization.CallerCanActAsStaffMember(User, dto.StaffMemberId))
            return Forbid();

        var result = await _service.ClockOutAsync(dto.StaffMemberId, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("break-start")]
    public async Task<IActionResult> BreakStart([FromBody] BreakDto dto, CancellationToken ct)
    {
        if (!StaffIdentityAuthorization.CallerCanActAsStaffMember(User, dto.StaffMemberId))
            return Forbid();

        var result = await _service.BreakStartAsync(dto.StaffMemberId, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("break-end")]
    public async Task<IActionResult> BreakEnd([FromBody] BreakDto dto, CancellationToken ct)
    {
        if (!StaffIdentityAuthorization.CallerCanActAsStaffMember(User, dto.StaffMemberId))
            return Forbid();

        var result = await _service.BreakEndAsync(dto.StaffMemberId, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? staffMemberId, [FromQuery] Guid? venueId,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] bool? openOnly, [FromQuery] PageRequest page, CancellationToken ct)
    {
        // Staff-role callers can only ever see their own entries —
        // same boundary as everywhere else StaffIdentityAuthorization
        // is applied, just expressed as a query filter instead of a
        // Forbid() since this is a list, not an action on one record.
        if (!User.IsInRole("Owner") && !User.IsInRole("Manager"))
        {
            var ownStaffMemberId = User.FindFirst("staff_member_id")?.Value;
            if (ownStaffMemberId is null || !Guid.TryParse(ownStaffMemberId, out var ownId))
                return Forbid();
            staffMemberId = ownId;
        }

        var query = _service.ListQuery(new TimeClockListFilter(staffMemberId, venueId, from, to, openOnly));
        var result = await query
            .Select(e => new
            {
                e.Id, e.StaffMemberId, e.VenueId, e.ShiftAssignmentId,
                e.ClockInTime, e.ClockOutTime, e.BreakStartTime, e.BreakEndTime,
                e.IsGeofenceVerified, e.CorrectedByStaffId, e.CorrectionReason,
                e.ApprovedByStaffId, e.ApprovedAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetEntry(Guid id, CancellationToken ct)
    {
        var entry = await _db.Set<TimeClockEntry>().AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == id, ct);
        if (entry is null)
            return NotFound();

        return Ok(new
        {
            entry.Id, entry.StaffMemberId, entry.VenueId, entry.ShiftAssignmentId,
            entry.ClockInTime, entry.ClockOutTime, entry.BreakStartTime, entry.BreakEndTime,
            entry.ClockInLat, entry.ClockInLong, entry.IsGeofenceVerified,
            entry.CorrectedByStaffId, entry.CorrectionReason, entry.CorrectedAt,
            entry.ApprovedByStaffId, entry.ApprovedAt, entry.CreatedAt
        });
    }

    // Manager correction only — see EditEntryAsync's doc comment on
    // why a self-service edit isn't offered here.
    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Edit(Guid id, [FromBody] EditTimeClockEntryDto dto, CancellationToken ct)
    {
        var correctorId = User.FindFirst("staff_member_id")?.Value;
        if (correctorId is null || !Guid.TryParse(correctorId, out var correctedByStaffId))
            return Conflict(new { error = "Link this account to a staff profile in User Access, then sign in again before correcting time-clock entries." });

        var result = await _service.EditEntryAsync(
            id, correctedByStaffId,
            new EditTimeClockEntryRequest(dto.ClockInTime, dto.ClockOutTime, dto.CorrectionReason), ct);

        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> DeleteEntry(Guid id, CancellationToken ct)
    {
        var entry = await _db.Set<TimeClockEntry>().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (entry is null)
            return NotFound();

        _db.Set<TimeClockEntry>().Remove(entry);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// Bulk-approves an entire range at once ("approve this week's
    /// timesheets for this venue") rather than one entry at a time —
    /// see TimeClockService.ApproveEntriesAsync's doc comment for why
    /// there's no separate timesheet entity to approve instead.
    /// Returns how many entries were actually approved so the caller
    /// can tell "approved 40 entries" from "approved 0 — did you mean
    /// a different date range?" without a second query.
    /// </summary>
    [HttpPost("approve")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ApproveEntries([FromBody] ApproveTimeClockEntriesDto dto, CancellationToken ct)
    {
        var approverId = User.FindFirst("staff_member_id")?.Value;
        if (approverId is null || !Guid.TryParse(approverId, out var approvedByStaffId))
            return Conflict(new { error = "Link this account to a staff profile in User Access, then sign in again before approving time-clock entries." });

        var count = await _service.ApproveEntriesAsync(dto.VenueId, dto.From, dto.To, approvedByStaffId, ct);
        return Ok(new { approvedCount = count });
    }
}
