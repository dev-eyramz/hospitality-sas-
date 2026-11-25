using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Api.Authorization;
using HospitalitySaaS.Application.Shifts;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record InitiateSwapDto(Guid ShiftAssignmentId, Guid RequestingStaffId, Guid? TargetStaffId);
public record ApproveSwapDto(Guid ManagerId, string? Notes);
public record RejectSwapDto(Guid ManagerId, string? Notes);
public record UpdateSwapDto(Guid? TargetStaffId);

[ApiController]
[Route("api/v1/shift-swaps")]
[RequireModuleEntitlement("time_scheduling_attendance")]
public class ShiftSwapsController : ControllerBase
{
    private readonly ShiftSwapService _service;
    private readonly AppDbContext _db;

    public ShiftSwapsController(ShiftSwapService service, AppDbContext db)
    {
        _service = service;
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? requestingStaffId, [FromQuery] SwapRequestStatus? status, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.Set<ShiftSwapRequest>().AsNoTracking().AsQueryable();

        if (requestingStaffId is not null)
            query = query.Where(s => s.RequestingStaffId == requestingStaffId);
        if (status is not null)
            query = query.Where(s => s.Status == status);

        var result = await query
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new
            {
                s.Id, s.ShiftAssignmentId, s.RequestingStaffId, s.TargetStaffId,
                Status = s.Status.ToString(), s.ManagerNotes, s.CreatedAt, s.UpdatedAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var s = await _db.Set<ShiftSwapRequest>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (s is null)
            return NotFound();

        return Ok(new
        {
            s.Id, s.ShiftAssignmentId, s.RequestingStaffId, s.TargetStaffId,
            Status = s.Status.ToString(), s.ManagerNotes, s.CreatedAt, s.UpdatedAt
        });
    }

    [HttpPost]
    public async Task<IActionResult> Initiate([FromBody] InitiateSwapDto dto, CancellationToken ct)
    {
        // IDOR guard — see StaffIdentityAuthorization's doc comment.
        if (!StaffIdentityAuthorization.CallerCanActAsStaffMember(User, dto.RequestingStaffId))
            return Forbid();

        var result = await _service.InitiateAsync(
            new InitiateSwapRequest(dto.ShiftAssignmentId, dto.RequestingStaffId, dto.TargetStaffId), ct);

        return result.Success ? Ok(new { id = result.SwapRequestId }) : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/peer-accept")]
    public async Task<IActionResult> PeerAccept(Guid id, [FromQuery] Guid acceptingStaffId, CancellationToken ct)
    {
        // IDOR guard — a Staff-role account can only accept a swap AS
        // themselves, not on behalf of a different staff member.
        if (!StaffIdentityAuthorization.CallerCanActAsStaffMember(User, acceptingStaffId))
            return Forbid();

        var result = await _service.PeerAcceptAsync(id, acceptingStaffId, ct);
        return result.Success ? Ok(new { id = result.SwapRequestId }) : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/approve")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] ApproveSwapDto dto, CancellationToken ct)
    {
        var result = await _service.ApproveAsync(id, dto.ManagerId, dto.Notes, ct);
        return result.Success ? Ok(new { id = result.SwapRequestId }) : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var result = await _service.CancelAsync(id, ct);
        return result.Success ? Ok(new { id = result.SwapRequestId }) : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/reject")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Reject(Guid id, [FromBody] RejectSwapDto dto, CancellationToken ct)
    {
        var result = await _service.RejectAsync(id, dto.ManagerId, dto.Notes, ct);
        return result.Success ? Ok(new { id = result.SwapRequestId }) : Conflict(new { error = result.Error });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateSwapDto dto, CancellationToken ct)
    {
        var swap = await _db.Set<ShiftSwapRequest>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (swap is null)
            return NotFound();

        if (swap.Status != SwapRequestStatus.PendingPeer && swap.Status != SwapRequestStatus.PendingManager)
            return Conflict(new { error = $"Cannot update swap in '{swap.Status}' status." });

        if (dto.TargetStaffId is not null)
            swap.TargetStaffId = dto.TargetStaffId;

        swap.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var swap = await _db.Set<ShiftSwapRequest>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (swap is null)
            return NotFound();

        _db.Set<ShiftSwapRequest>().Remove(swap);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }
}
