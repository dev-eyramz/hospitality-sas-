using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record OperationalShiftDto(
    Guid Id, Guid VenueId, string Label, DateTimeOffset StartsAt, DateTimeOffset EndsAt,
    int RequiredHeadcount, int AssignedCount, Guid? RequiredOperationalRoleId, string? RequiredOperationalRoleName);
public record CreateOperationalShiftDto(
    Guid VenueId, string Label, DateTimeOffset StartsAt, DateTimeOffset EndsAt,
    int RequiredHeadcount, Guid? RequiredOperationalRoleId = null);
public record UpdateOperationalShiftDto(
    string? Label, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, int? RequiredHeadcount,
    bool UpdateRequiredOperationalRole = false, Guid? RequiredOperationalRoleId = null);

/// <summary>
/// CRUD for shift TEMPLATES (operational_shifts — "Friday Dinner
/// Service, 5pm-11pm, needs 4 people") — distinct from
/// ShiftAssignmentsController, which assigns a specific staff member
/// to one of these. Closes the audit's "List operational shifts"
/// gap; the table and entity already existed (005_operational_shifts.sql,
/// used by ShiftAssignment.ShiftId), there was just no controller.
/// </summary>
[ApiController]
[Route("api/v1/operational-shifts")]
[RequireModuleEntitlement("time_scheduling_attendance")]
public class OperationalShiftsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public OperationalShiftsController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid venueId, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.OperationalShifts.AsNoTracking().Where(s => s.VenueId == venueId);
        if (from is not null)
            query = query.Where(s => s.EndsAt >= from);
        if (to is not null)
            query = query.Where(s => s.StartsAt <= to);

        var result = await query
            .OrderBy(s => s.StartsAt)
            .Select(s => new OperationalShiftDto(
                s.Id, s.VenueId, s.Label, s.StartsAt, s.EndsAt, s.RequiredHeadcount,
                s.Assignments.Count(a => a.Status != AssignmentStatus.Cancelled),
                s.RequiredOperationalRoleId, s.RequiredOperationalRole == null ? null : s.RequiredOperationalRole.Name))
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var shift = await _db.OperationalShifts.AsNoTracking()
            .Where(s => s.Id == id)
            .Select(s => new OperationalShiftDto(
                s.Id, s.VenueId, s.Label, s.StartsAt, s.EndsAt, s.RequiredHeadcount,
                s.Assignments.Count(a => a.Status != AssignmentStatus.Cancelled),
                s.RequiredOperationalRoleId, s.RequiredOperationalRole == null ? null : s.RequiredOperationalRole.Name))
            .FirstOrDefaultAsync(ct);

        return shift is null ? NotFound() : Ok(shift);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateOperationalShiftDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Conflict(new { error = "No tenant resolved for this request." });

        if (dto.EndsAt <= dto.StartsAt)
            return BadRequest(new { error = "EndsAt must be after StartsAt." });

        if (!await IsOperationalRoleAvailableAsync(dto.RequiredOperationalRoleId, ct))
            return BadRequest(new { error = "The selected operational role is not available for this tenant." });

        var shift = new OperationalShift
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = dto.VenueId,
            Label = dto.Label,
            StartsAt = dto.StartsAt,
            EndsAt = dto.EndsAt,
            RequiredHeadcount = dto.RequiredHeadcount,
            RequiredOperationalRoleId = dto.RequiredOperationalRoleId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.OperationalShifts.Add(shift);
        await _db.SaveChangesAsync(ct);

        return Ok(new { id = shift.Id });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateOperationalShiftDto dto, CancellationToken ct)
    {
        var shift = await _db.OperationalShifts.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (shift is null)
            return NotFound();

        if (dto.Label is not null) shift.Label = dto.Label;
        if (dto.StartsAt is not null) shift.StartsAt = dto.StartsAt.Value;
        if (dto.EndsAt is not null) shift.EndsAt = dto.EndsAt.Value;
        if (dto.RequiredHeadcount is not null) shift.RequiredHeadcount = dto.RequiredHeadcount.Value;
        if (dto.UpdateRequiredOperationalRole
            && !await IsOperationalRoleAvailableAsync(dto.RequiredOperationalRoleId, ct))
            return BadRequest(new { error = "The selected operational role is not available for this tenant." });

        if (dto.UpdateRequiredOperationalRole && dto.RequiredOperationalRoleId is Guid requiredRoleId)
        {
            var now = DateTimeOffset.UtcNow;
            var hasUnqualifiedAssignment = await _db.ShiftAssignments.AsNoTracking()
                .Where(assignment => assignment.ShiftId == id
                    && assignment.Status != AssignmentStatus.Cancelled
                    && assignment.Status != AssignmentStatus.Completed
                    && assignment.Status != AssignmentStatus.NoShow)
                .Join(_db.OperationalShifts, assignment => assignment.ShiftId, operationalShift => operationalShift.Id,
                    (assignment, operationalShift) => new { assignment, operationalShift })
                .AnyAsync(item => item.operationalShift.StartsAt > now
                    && !_db.StaffOperationalRoles.Any(staffRole =>
                        staffRole.StaffMemberId == item.assignment.StaffMemberId
                        && staffRole.OperationalRoleId == requiredRoleId), ct);
            if (hasUnqualifiedAssignment)
                return Conflict(new { error = "The required role cannot be changed while assigned staff do not hold it." });
        }

        if (dto.UpdateRequiredOperationalRole)
            shift.RequiredOperationalRoleId = dto.RequiredOperationalRoleId;

        if (shift.EndsAt <= shift.StartsAt)
            return BadRequest(new { error = "EndsAt must be after StartsAt." });

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    /// <summary>
    /// Hard delete — operational_shifts has no IsActive/soft-delete
    /// column (unlike venues, dining_tables, etc.), and ShiftAssignment.ShiftId
    /// has no cascade, so this blocks deletion while assignments still
    /// reference it rather than leaving orphaned assignment rows.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var shift = await _db.OperationalShifts.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (shift is null)
            return NotFound();

        var hasAssignments = await _db.ShiftAssignments.AsNoTracking().AnyAsync(a => a.ShiftId == id, ct);
        if (hasAssignments)
            return Conflict(new { error = "Cannot delete a shift template with assignment history; cancelling an assignment does not remove its record." });

        _db.OperationalShifts.Remove(shift);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    private Task<bool> IsOperationalRoleAvailableAsync(Guid? roleId, CancellationToken ct) =>
        roleId is null
            ? Task.FromResult(true)
            : _db.TenantOperationalRoles.AnyAsync(role => role.Id == roleId, ct);
}
