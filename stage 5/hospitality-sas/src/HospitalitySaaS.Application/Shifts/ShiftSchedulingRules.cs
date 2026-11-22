using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Shifts;

/// <summary>
/// Labor-law-style guardrails. Rest-period and overtime limits are
/// tenant-configurable in a full build (jurisdictions differ); the
/// constants here are conservative US defaults and MUST be sourced
/// from tenant/jurisdiction config before this ships to a real market
/// with different labor law.
/// </summary>
public static class LaborRules
{
    public static readonly TimeSpan MinimumRestBetweenShifts = TimeSpan.FromHours(11);
    public const double WeeklyOvertimeThresholdHours = 40.0;
}

public record SchedulingCheckResult(bool Allowed, string? Reason, bool IsOvertimeWarning = false);

/// <summary>
/// Shared eligibility rules for "can this staff member be on this
/// shift" — used by ShiftAssignmentService (direct assignment) AND
/// ShiftSwapPolicy (swap approval), so the two code paths can never
/// drift apart. Adding a rule here automatically applies to both.
///
/// This does NOT replace the DB-level exclusion constraint on
/// shift_assignments — that remains the authoritative guard against
/// concurrent double-booking races. This class is the fast, friendly,
/// pre-check layer, plus the rules that genuinely can't be expressed
/// as a single-table DB constraint (rest period, weekly hours).
/// </summary>
public class ShiftSchedulingRules
{
    private readonly AppDbContext _db;

    public ShiftSchedulingRules(AppDbContext db)
    {
        _db = db;
    }

    /// <param name="excludeAssignmentId">
    /// When checking a swap, the staff member's own outgoing assignment
    /// should not count against them — pass its id to exclude it.
    /// </param>
    public async Task<SchedulingCheckResult> CheckAsync(
        Guid staffMemberId, OperationalShift targetShift, Guid? excludeAssignmentId, CancellationToken ct)
    {
        var activeAssignments = await _db.ShiftAssignments
            .AsNoTracking()
            .Where(a => a.StaffMemberId == staffMemberId)
            .Where(a => a.Status != AssignmentStatus.Cancelled && a.Status != AssignmentStatus.NoShow)
            .Where(a => excludeAssignmentId == null || a.Id != excludeAssignmentId)
            .Join(_db.OperationalShifts, a => a.ShiftId, s => s.Id, (a, s) => s)
            .ToListAsync(ct);

        // --- Overlap ---
        var overlapping = activeAssignments.Any(s => s.StartsAt < targetShift.EndsAt && s.EndsAt > targetShift.StartsAt);
        if (overlapping)
            return new SchedulingCheckResult(false, "Staff member is already assigned to an overlapping shift.");

        // --- Approved time off ---
        var onApprovedLeave = await _db.Set<TimeOffRequest>()
            .AsNoTracking()
            .Where(t => t.StaffMemberId == staffMemberId && t.Status == TimeOffStatus.Approved)
            .AnyAsync(t => t.StartsAt < targetShift.EndsAt && t.EndsAt > targetShift.StartsAt, ct);
        if (onApprovedLeave)
            return new SchedulingCheckResult(false, "Staff member has approved time off overlapping this shift.");

        // --- Rest period ("no clopenings") ---
        foreach (var other in activeAssignments)
        {
            var gapBefore = targetShift.StartsAt - other.EndsAt;
            var gapAfter = other.StartsAt - targetShift.EndsAt;

            if (gapBefore >= TimeSpan.Zero && gapBefore < LaborRules.MinimumRestBetweenShifts)
                return new SchedulingCheckResult(false,
                    $"Only {gapBefore.TotalHours:F1}h rest before this shift starts; minimum is {LaborRules.MinimumRestBetweenShifts.TotalHours}h.");

            if (gapAfter >= TimeSpan.Zero && gapAfter < LaborRules.MinimumRestBetweenShifts)
                return new SchedulingCheckResult(false,
                    $"Only {gapAfter.TotalHours:F1}h rest after this shift ends before the next one; minimum is {LaborRules.MinimumRestBetweenShifts.TotalHours}h.");
        }

        // --- Weekly overtime (soft warning, does not block) ---
        var weekStart = targetShift.StartsAt.AddDays(-(int)targetShift.StartsAt.DayOfWeek);
        var weekEnd = weekStart.AddDays(7);

        var hoursThisWeek = activeAssignments
            .Where(s => s.StartsAt >= weekStart && s.StartsAt < weekEnd)
            .Sum(s => (s.EndsAt - s.StartsAt).TotalHours);

        var projectedHours = hoursThisWeek + (targetShift.EndsAt - targetShift.StartsAt).TotalHours;
        var isOvertimeWarning = projectedHours > LaborRules.WeeklyOvertimeThresholdHours;

        return new SchedulingCheckResult(true, null, isOvertimeWarning);
    }
}
