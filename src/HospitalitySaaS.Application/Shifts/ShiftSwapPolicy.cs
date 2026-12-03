using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Shifts;

public record SwapEligibility(bool Allowed, string? Reason);

/// <summary>
/// Eligibility rules for a shift swap, separated from ShiftSwapService
/// so the rules are testable and auditable on their own, and so they
/// can't silently drift from direct-assignment rules (both consume
/// ShiftSchedulingRules for the overlap/rest/overtime checks).
///
/// This directly addresses the gap flagged in review: the original
/// swap implementation only checked role match. Now checked:
///  - the shift isn't already completed or in the past
///  - the outgoing assignment isn't already cancelled/no-show
///  - the incoming staff member is qualified (same staff_role_id)
///  - the incoming staff member belongs to the same venue
///  - overlap / rest-period / overtime, via ShiftSchedulingRules
/// </summary>
public class ShiftSwapPolicy
{
    private readonly AppDbContext _db;
    private readonly ShiftSchedulingRules _rules;

    public ShiftSwapPolicy(AppDbContext db, ShiftSchedulingRules rules)
    {
        _db = db;
        _rules = rules;
    }

    public async Task<SwapEligibility> CheckPeerAcceptAsync(ShiftSwapRequest swap, Guid acceptingStaffId, CancellationToken ct)
    {
        var assignment = await _db.ShiftAssignments
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == swap.ShiftAssignmentId, ct);

        if (assignment is null)
            return new SwapEligibility(false, "Underlying shift assignment no longer exists.");

        if (assignment.Status is AssignmentStatus.Completed)
            return new SwapEligibility(false, "Cannot swap a completed shift.");

        if (assignment.Status is AssignmentStatus.Cancelled or AssignmentStatus.NoShow)
            return new SwapEligibility(false, "This assignment is no longer active.");

        var shift = await _db.OperationalShifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == assignment.ShiftId, ct);
        if (shift is null)
            return new SwapEligibility(false, "Shift no longer exists.");

        if (shift.StartsAt <= DateTimeOffset.UtcNow)
            return new SwapEligibility(false, "Cannot swap a shift that has already started or passed.");

        var acceptingStaff = await _db.StaffMembers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == acceptingStaffId, ct);
        var requestingStaff = await _db.StaffMembers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == assignment.StaffMemberId, ct);

        if (acceptingStaff is null || requestingStaff is null)
            return new SwapEligibility(false, "Staff member not found.");

        if (acceptingStaff.VenueId != shift.VenueId)
            return new SwapEligibility(false, "Accepting staff member does not belong to this shift's venue.");

        var sameRole = acceptingStaff.OperationalRoleKey is not null || requestingStaff.OperationalRoleKey is not null
            ? string.Equals(acceptingStaff.OperationalRoleKey, requestingStaff.OperationalRoleKey, StringComparison.Ordinal)
            : acceptingStaff.StaffRoleId == requestingStaff.StaffRoleId;
        if (!sameRole)
            return new SwapEligibility(false, "Accepting staff member does not hold the required role for this shift.");

        var check = await _rules.CheckAsync(acceptingStaffId, shift, excludeAssignmentId: null, ct);
        if (!check.Allowed)
            return new SwapEligibility(false, check.Reason);

        return new SwapEligibility(true, null);
    }
}
