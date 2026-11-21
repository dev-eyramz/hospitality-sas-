using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Staff;

public record RequestTimeOffRequest(Guid StaffMemberId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Reason);
public record TimeOffOperationResult(bool Success, string? Error, Guid? RequestId = null);
public record TimeOffListFilter(Guid? StaffMemberId, TimeOffStatus? Status, DateTimeOffset? From, DateTimeOffset? To);

/// <summary>
/// Deliberately simple: request -> manager approves/rejects. No
/// accrual balances, no PTO-bank tracking, no blackout-date policy —
/// those are real payroll/HR features that deserve their own scoped
/// build once there's a concrete need, not bundled in here.
///
/// What THIS closes: once approved, ShiftSchedulingRules (shared by
/// direct assignment and shift-swap approval) blocks scheduling that
/// staff member during the approved window. Approving a request here
/// does NOT auto-cancel any shifts already assigned during that
/// window — flagging existing conflicts is a manager workflow (see
/// GetConflictingAssignmentsAsync) rather than an automatic
/// cancellation, since silently pulling someone off an already-covered
/// shift has its own operational risk.
/// </summary>
public class TimeOffService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public TimeOffService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<TimeOffOperationResult> RequestAsync(RequestTimeOffRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new TimeOffOperationResult(false, "No tenant resolved for this request.");

        if (request.EndsAt <= request.StartsAt)
            return new TimeOffOperationResult(false, "End time must be after start time.");

        var staff = await _db.StaffMembers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.StaffMemberId, ct);
        if (staff is null)
            return new TimeOffOperationResult(false, "Staff member not found.");

        var entry = new TimeOffRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            StaffMemberId = request.StaffMemberId,
            StartsAt = request.StartsAt,
            EndsAt = request.EndsAt,
            Reason = request.Reason,
            Status = TimeOffStatus.Pending,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<TimeOffRequest>().Add(entry);
        _db.PublishOutboxEvent(_tenantContext.TenantId.Value, "TimeOff.Requested", new
        {
            RequestId = entry.Id,
            request.StaffMemberId,
            request.StartsAt,
            request.EndsAt
        });

        await _db.SaveChangesAsync(ct);
        return new TimeOffOperationResult(true, null, entry.Id);
    }

    /// <summary>
    /// Existing active shift assignments that overlap the request's
    /// window — a manager reviewing an approval should see these
    /// before approving, since approval doesn't auto-clear them.
    /// </summary>
    public async Task<List<Guid>> GetConflictingAssignmentsAsync(Guid timeOffRequestId, CancellationToken ct)
    {
        var request = await _db.Set<TimeOffRequest>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == timeOffRequestId, ct);
        if (request is null)
            return new List<Guid>();

        return await _db.ShiftAssignments
            .AsNoTracking()
            .Where(a => a.StaffMemberId == request.StaffMemberId)
            .Where(a => a.Status != AssignmentStatus.Cancelled && a.Status != AssignmentStatus.NoShow)
            .Join(_db.OperationalShifts, a => a.ShiftId, s => s.Id, (a, s) => new { a.Id, s.StartsAt, s.EndsAt })
            .Where(x => x.StartsAt < request.EndsAt && x.EndsAt > request.StartsAt)
            .Select(x => x.Id)
            .ToListAsync(ct);
    }

    public IQueryable<TimeOffRequest> ListQuery(TimeOffListFilter filter)
    {
        var query = _db.Set<TimeOffRequest>().AsNoTracking().AsQueryable();

        if (filter.StaffMemberId is not null)
            query = query.Where(r => r.StaffMemberId == filter.StaffMemberId);
        if (filter.Status is not null)
            query = query.Where(r => r.Status == filter.Status);
        if (filter.From is not null)
            query = query.Where(r => r.EndsAt >= filter.From);
        if (filter.To is not null)
            query = query.Where(r => r.StartsAt <= filter.To);

        return query.OrderByDescending(r => r.CreatedAt);
    }

    /// <summary>
    /// Cancellable by the requester themselves (before it's been
    /// reviewed — see the Pending-only guard) or by a manager at any
    /// time, mirroring the same self-vs-manager split as everywhere
    /// else IDOR matters. Once approved/rejected it's a closed
    /// decision — cancelling from there is a manager override via
    /// ReviewAsync-style reconsideration, not this endpoint.
    /// </summary>
    public async Task<TimeOffOperationResult> CancelAsync(Guid requestId, Guid callerStaffMemberId, bool callerIsManager, CancellationToken ct)
    {
        var entry = await _db.Set<TimeOffRequest>().FirstOrDefaultAsync(t => t.Id == requestId, ct);
        if (entry is null)
            return new TimeOffOperationResult(false, "Time off request not found.");

        if (!callerIsManager && entry.StaffMemberId != callerStaffMemberId)
            return new TimeOffOperationResult(false, "Cannot cancel another staff member's request.");

        if (!callerIsManager && entry.Status != TimeOffStatus.Pending)
            return new TimeOffOperationResult(false, "Only a pending request can be cancelled by its requester.");

        if (entry.Status == TimeOffStatus.Cancelled)
            return new TimeOffOperationResult(false, "Request is already cancelled.");

        entry.Status = TimeOffStatus.Cancelled;
        entry.UpdatedAt = DateTimeOffset.UtcNow;

        _db.PublishOutboxEvent(entry.TenantId, "TimeOff.Cancelled", new { RequestId = entry.Id, entry.StaffMemberId });

        await _db.SaveChangesAsync(ct);
        return new TimeOffOperationResult(true, null, entry.Id);
    }

    public async Task<TimeOffOperationResult> ReviewAsync(Guid requestId, Guid reviewerStaffId, bool approve, string? notes, CancellationToken ct)
    {
        var entry = await _db.Set<TimeOffRequest>().FirstOrDefaultAsync(t => t.Id == requestId, ct);
        if (entry is null || entry.Status != TimeOffStatus.Pending)
            return new TimeOffOperationResult(false, "Request not found or already reviewed.");

        entry.Status = approve ? TimeOffStatus.Approved : TimeOffStatus.Rejected;
        entry.ReviewedByStaffId = reviewerStaffId;
        entry.ReviewerNotes = notes;
        entry.UpdatedAt = DateTimeOffset.UtcNow;

        _db.PublishOutboxEvent(entry.TenantId, approve ? "TimeOff.Approved" : "TimeOff.Rejected", new
        {
            RequestId = entry.Id,
            entry.StaffMemberId,
            ReviewerStaffId = reviewerStaffId
        });

        await _db.SaveChangesAsync(ct);
        return new TimeOffOperationResult(true, null, entry.Id);
    }
}
