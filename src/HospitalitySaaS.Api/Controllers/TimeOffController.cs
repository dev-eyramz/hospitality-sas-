using HospitalitySaaS.Api.Authorization;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Staff;
using HospitalitySaaS.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record RequestTimeOffDto(Guid StaffMemberId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Reason);
public record ReviewTimeOffDto(bool Approve, string? Notes);

[ApiController]
[Route("api/v1/time-off")]
[RequireModuleEntitlement("time_scheduling_attendance")]
public class TimeOffController : ControllerBase
{
    private readonly TimeOffService _service;

    public TimeOffController(TimeOffService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<IActionResult> Submit([FromBody] RequestTimeOffDto dto, CancellationToken ct)
    {
        // IDOR guard — see StaffIdentityAuthorization's doc comment.
        if (!StaffIdentityAuthorization.CallerCanActAsStaffMember(User, dto.StaffMemberId))
            return Forbid();

        var result = await _service.RequestAsync(
            new RequestTimeOffRequest(dto.StaffMemberId, dto.StartsAt, dto.EndsAt, dto.Reason), ct);

        return result.Success ? Ok(new { id = result.RequestId }) : Conflict(new { error = result.Error });
    }

    [HttpGet("{id:guid}/conflicts")]
    public async Task<IActionResult> GetConflicts(Guid id, CancellationToken ct)
    {
        var conflicts = await _service.GetConflictingAssignmentsAsync(id, ct);
        return Ok(new { conflictingAssignmentIds = conflicts });
    }

    [HttpPost("{id:guid}/review")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Review(Guid id, [FromBody] ReviewTimeOffDto dto, CancellationToken ct)
    {
        var reviewerStaffId = User.FindFirst("staff_member_id")?.Value;
        if (reviewerStaffId is null || !Guid.TryParse(reviewerStaffId, out var staffId))
            return Conflict(new { error = "Link your user account to a staff profile before reviewing time-off requests." });

        var result = await _service.ReviewAsync(id, staffId, dto.Approve, dto.Notes, ct);
        return result.Success ? Ok(new { id = result.RequestId }) : Conflict(new { error = result.Error });
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? staffMemberId, [FromQuery] TimeOffStatus? status,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] PageRequest page, CancellationToken ct)
    {
        if (!User.IsInRole("Owner") && !User.IsInRole("Manager"))
        {
            var ownStaffMemberId = User.FindFirst("staff_member_id")?.Value;
            if (ownStaffMemberId is null || !Guid.TryParse(ownStaffMemberId, out var ownId))
                return Forbid();
            staffMemberId = ownId;
        }

        var query = _service.ListQuery(new TimeOffListFilter(staffMemberId, status, from, to));
        var result = await query
            .Select(r => new
            {
                r.Id, r.StaffMemberId, r.StartsAt, r.EndsAt, r.Reason,
                Status = r.Status.ToString(), r.ReviewedByStaffId, r.ReviewerNotes, r.CreatedAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var callerIsManager = User.IsInRole("Owner") || User.IsInRole("Manager");
        var callerStaffMemberIdClaim = User.FindFirst("staff_member_id")?.Value;
        Guid.TryParse(callerStaffMemberIdClaim, out var callerStaffMemberId);

        if (!callerIsManager && callerStaffMemberIdClaim is null)
            return Forbid();

        var result = await _service.CancelAsync(id, callerStaffMemberId, callerIsManager, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }
}
