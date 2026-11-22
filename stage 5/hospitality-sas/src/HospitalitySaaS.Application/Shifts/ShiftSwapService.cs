using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.Shifts;

public record InitiateSwapRequest(Guid ShiftAssignmentId, Guid RequestingStaffId, Guid? TargetStaffId);
public record SwapOperationResult(bool Success, string? Error, Guid? SwapRequestId = null);

/// <summary>
/// State machine: PendingPeer -> PendingManager -> Approved (or
/// Rejected/Cancelled at any point before Approved). All eligibility
/// checks live in ShiftSwapPolicy, not inline here — see that class
/// for why.
/// </summary>
public class ShiftSwapService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly ShiftSwapPolicy _policy;

    public ShiftSwapService(AppDbContext db, ITenantContext tenantContext, ShiftSwapPolicy policy)
    {
        _db = db;
        _tenantContext = tenantContext;
        _policy = policy;
    }

    public async Task<SwapOperationResult> InitiateAsync(InitiateSwapRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new SwapOperationResult(false, "No tenant resolved for this request.");

        var assignment = await _db.ShiftAssignments
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == request.ShiftAssignmentId && a.StaffMemberId == request.RequestingStaffId, ct);

        if (assignment is null)
            return new SwapOperationResult(false, "Shift assignment not found or does not belong to the requesting staff.");

        if (assignment.Status is AssignmentStatus.Completed or AssignmentStatus.Cancelled or AssignmentStatus.NoShow)
            return new SwapOperationResult(false, "This assignment cannot be swapped in its current state.");

        var swap = new ShiftSwapRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            ShiftAssignmentId = request.ShiftAssignmentId,
            RequestingStaffId = request.RequestingStaffId,
            TargetStaffId = request.TargetStaffId,
            Status = request.TargetStaffId.HasValue ? SwapRequestStatus.PendingPeer : SwapRequestStatus.PendingManager,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<ShiftSwapRequest>().Add(swap);
        _db.PublishOutboxEvent(_tenantContext.TenantId.Value, "ShiftSwap.Initiated", new
        {
            SwapRequestId = swap.Id,
            request.ShiftAssignmentId,
            request.RequestingStaffId,
            request.TargetStaffId,
            swap.Status
        });
        await _db.SaveChangesAsync(ct);

        return new SwapOperationResult(true, null, swap.Id);
    }

    public async Task<SwapOperationResult> PeerAcceptAsync(Guid swapRequestId, Guid acceptingStaffId, CancellationToken ct)
    {
        var swap = await _db.Set<ShiftSwapRequest>().FirstOrDefaultAsync(s => s.Id == swapRequestId, ct);
        if (swap is null || swap.Status != SwapRequestStatus.PendingPeer)
            return new SwapOperationResult(false, "Invalid or non-pending swap request.");

        var eligibility = await _policy.CheckPeerAcceptAsync(swap, acceptingStaffId, ct);
        if (!eligibility.Allowed)
            return new SwapOperationResult(false, eligibility.Reason);

        swap.TargetStaffId = acceptingStaffId;
        swap.Status = SwapRequestStatus.PendingManager;
        swap.UpdatedAt = DateTimeOffset.UtcNow;

        _db.PublishOutboxEvent(swap.TenantId, "ShiftSwap.PeerAccepted", new
        {
            SwapRequestId = swap.Id,
            AcceptingStaffId = acceptingStaffId
        });

        await _db.SaveChangesAsync(ct);
        return new SwapOperationResult(true, null, swap.Id);
    }

    public async Task<SwapOperationResult> ApproveAsync(Guid swapRequestId, Guid managerId, string? notes, CancellationToken ct)
    {
        var swap = await _db.Set<ShiftSwapRequest>().FirstOrDefaultAsync(s => s.Id == swapRequestId, ct);
        if (swap is null || swap.Status != SwapRequestStatus.PendingManager || swap.TargetStaffId is null)
            return new SwapOperationResult(false, "Swap request is not in a manager-approvable state.");

        // Re-check eligibility at approval time, not just at peer-accept
        // time — the world can change between the two (the target
        // staff member could have picked up another overlapping shift
        // in the meantime). This is cheap insurance against a stale
        // approval creating a conflict the DB constraint would then
        // have to reject anyway.
        var eligibility = await _policy.CheckPeerAcceptAsync(swap, swap.TargetStaffId.Value, ct);
        if (!eligibility.Allowed)
            return new SwapOperationResult(false, $"No longer eligible: {eligibility.Reason}");

        var assignment = await _db.ShiftAssignments.FirstOrDefaultAsync(a => a.Id == swap.ShiftAssignmentId, ct);
        if (assignment is null)
            return new SwapOperationResult(false, "Underlying shift assignment no longer exists.");

        assignment.StaffMemberId = swap.TargetStaffId.Value;
        swap.Status = SwapRequestStatus.Approved;
        swap.ManagerNotes = notes;
        swap.UpdatedAt = DateTimeOffset.UtcNow;

        _db.PublishOutboxEvent(swap.TenantId, "ShiftSwap.Approved", new
        {
            SwapRequestId = swap.Id,
            swap.ShiftAssignmentId,
            NewStaffMemberId = swap.TargetStaffId.Value,
            ManagerId = managerId
        });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23P01" })
        {
            return new SwapOperationResult(false, "The DB-level overlap guard rejected this swap — the target staff member picked up a conflicting shift.");
        }

        return new SwapOperationResult(true, null, swap.Id);
    }

    public async Task<SwapOperationResult> CancelAsync(Guid swapRequestId, CancellationToken ct)
    {
        var swap = await _db.Set<ShiftSwapRequest>().FirstOrDefaultAsync(s => s.Id == swapRequestId, ct);
        if (swap is null)
            return new SwapOperationResult(false, "Swap request not found.");

        if (swap.Status is SwapRequestStatus.Approved or SwapRequestStatus.Cancelled or SwapRequestStatus.Rejected)
            return new SwapOperationResult(false, $"Cannot cancel a swap in status {swap.Status}.");

        swap.Status = SwapRequestStatus.Cancelled;
        swap.UpdatedAt = DateTimeOffset.UtcNow;

        _db.PublishOutboxEvent(swap.TenantId, "ShiftSwap.Cancelled", new { SwapRequestId = swap.Id });
        await _db.SaveChangesAsync(ct);
        return new SwapOperationResult(true, null, swap.Id);
    }

    public async Task<SwapOperationResult> RejectAsync(Guid swapRequestId, Guid managerId, string? notes, CancellationToken ct)
    {
        var swap = await _db.Set<ShiftSwapRequest>().FirstOrDefaultAsync(s => s.Id == swapRequestId, ct);
        if (swap is null)
            return new SwapOperationResult(false, "Swap request not found.");

        if (swap.Status != SwapRequestStatus.PendingManager)
            return new SwapOperationResult(false, "Swap is not in a manager-reviewable state.");

        swap.Status = SwapRequestStatus.Rejected;
        swap.ManagerNotes = notes;
        swap.UpdatedAt = DateTimeOffset.UtcNow;

        _db.PublishOutboxEvent(swap.TenantId, "ShiftSwap.Rejected", new { SwapRequestId = swap.Id, ManagerId = managerId });
        await _db.SaveChangesAsync(ct);
        return new SwapOperationResult(true, null, swap.Id);
    }
}
