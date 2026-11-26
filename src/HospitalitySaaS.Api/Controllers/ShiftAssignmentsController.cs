using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Shifts;
using HospitalitySaaS.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;
using System.Text.Json.Serialization;

namespace HospitalitySaaS.Api.Controllers;

public record UpdateAssignmentStatusDto([property: JsonConverter(typeof(JsonStringEnumConverter))] AssignmentStatus Status);

[ApiController]
[Route("api/v1/shift-assignments")]
[RequireModuleEntitlement("time_scheduling_attendance")]
public class ShiftAssignmentsController : ControllerBase
{
    private readonly ShiftAssignmentService _service;

    public ShiftAssignmentsController(ShiftAssignmentService service)
    {
        _service = service;
    }

    // Scheduling is a management action — a Staff-role account
    // shouldn't be able to assign shifts (to themselves or anyone
    // else) directly; that bypasses manager scheduling decisions.
    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] CreateAssignmentRequest request, CancellationToken ct)
    {
        var result = await _service.CreateAsync(request, ct);

        if (!result.Success)
            return Conflict(new { error = result.Error });

        return Ok(new { id = result.AssignmentId, overtimeWarning = result.IsOvertimeWarning });
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? venueId, [FromQuery] Guid? staffMemberId, [FromQuery] AssignmentStatus? status,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] PageRequest page, CancellationToken ct)
    {
        // Same self-vs-manager split as the other schedule-adjacent
        // list endpoints: a Staff-role caller sees only their own
        // assignments, never the whole venue's roster.
        if (!User.IsInRole("Owner") && !User.IsInRole("Manager"))
        {
            var ownStaffMemberId = User.FindFirst("staff_member_id")?.Value;
            if (ownStaffMemberId is null || !Guid.TryParse(ownStaffMemberId, out var ownId))
                return Forbid();
            staffMemberId = ownId;
        }

        var query = _service.ListQuery(new AssignmentListFilter(venueId, staffMemberId, status, from, to));
        var result = await query
            .Select(a => new
            {
                a.Id, a.ShiftId, a.StaffMemberId, Status = a.Status.ToString(),
                StartsAt = a.Shift!.StartsAt, EndsAt = a.Shift.EndsAt, Label = a.Shift.Label,
                VenueId = a.Shift.VenueId, a.CreatedAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var assignment = await _service.GetAsync(id, ct);
        if (assignment is null)
            return NotFound();

        if (!User.IsInRole("Owner") && !User.IsInRole("Manager"))
        {
            var ownStaffMemberId = User.FindFirst("staff_member_id")?.Value;
            if (ownStaffMemberId is null || !Guid.TryParse(ownStaffMemberId, out var ownId) || ownId != assignment.StaffMemberId)
                return Forbid();
        }

        return Ok(new
        {
            assignment.Id, assignment.ShiftId, assignment.StaffMemberId, Status = assignment.Status.ToString(),
            Shift = assignment.Shift is null ? null : new
            {
                assignment.Shift.Id, assignment.Shift.Label, assignment.Shift.StartsAt,
                assignment.Shift.EndsAt, assignment.Shift.VenueId
            },
            StaffMemberName = assignment.StaffMember is null ? null : $"{assignment.StaffMember.FirstName} {assignment.StaffMember.LastName}"
        });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateAssignmentStatusDto dto, CancellationToken ct)
    {
        var result = await _service.UpdateStatusAsync(id, dto.Status, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var result = await _service.CancelAsync(id, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }
}
