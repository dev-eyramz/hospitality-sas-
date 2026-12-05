using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.Shifts;

public record CreateAssignmentRequest(Guid ShiftId, Guid StaffMemberId);
public record AssignmentResult(bool Success, string? Error, Guid? AssignmentId, bool IsOvertimeWarning = false);
public record AssignmentListFilter(Guid? VenueId, Guid? StaffMemberId, AssignmentStatus? Status, DateTimeOffset? From, DateTimeOffset? To);
public record AssignmentOperationResult(bool Success, string? Error);

/// <summary>
/// Application-layer service for creating shift assignments. The
/// authoritative double-booking guard is the Postgres exclusion
/// constraint (no_overlapping_assignments) on shift_assignments — the
/// ShiftSchedulingRules pre-check exists purely to give the caller a
/// fast, friendly error instead of a raw Postgres exception, and is
/// NOT a substitute for the DB constraint.
/// </summary>
public class ShiftAssignmentService
{
    private const string RequiredRoleFailureMessage = "Staff member does not hold the operational role required for this shift.";

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly ShiftSchedulingRules _rules;

    public ShiftAssignmentService(AppDbContext db, ITenantContext tenantContext, ShiftSchedulingRules rules)
    {
        _db = db;
        _tenantContext = tenantContext;
        _rules = rules;
    }

    public async Task<AssignmentResult> CreateAsync(CreateAssignmentRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new AssignmentResult(false, "No tenant resolved for this request.", null);

        var shift = await _db.OperationalShifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.ShiftId, ct);
        if (shift is null)
            return new AssignmentResult(false, "Shift not found.", null);

        var staff = await _db.StaffMembers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.StaffMemberId, ct);
        if (staff is null)
            return new AssignmentResult(false, "Staff member not found.", null);

        if (staff.VenueId != shift.VenueId)
            return new AssignmentResult(false, "Staff member does not belong to this shift's venue.", null);

        if (shift.RequiredOperationalRoleId is Guid requiredRoleId
            && !await _db.StaffOperationalRoles.AsNoTracking().AnyAsync(
                assignment => assignment.StaffMemberId == staff.Id
                    && assignment.OperationalRoleId == requiredRoleId, ct))
            return new AssignmentResult(false, RequiredRoleFailureMessage, null);

        var check = await _rules.CheckAsync(request.StaffMemberId, shift, excludeAssignmentId: null, ct);
        if (!check.Allowed)
            return new AssignmentResult(false, check.Reason, null);

        var assignment = new ShiftAssignment
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            ShiftId = request.ShiftId,
            StaffMemberId = request.StaffMemberId,
            Status = AssignmentStatus.Scheduled,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.ShiftAssignments.Add(assignment);
        _db.PublishOutboxEvent(_tenantContext.TenantId.Value, "ShiftAssignment.Created", new
        {
            AssignmentId = assignment.Id,
            request.ShiftId,
            request.StaffMemberId,
            shift.VenueId,
            shift.StartsAt,
            shift.EndsAt,
            check.IsOvertimeWarning
        });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23P01" })
        {
            // 23P01 = exclusion_violation — the DB-level guard caught a
            // race the pre-check missed (two concurrent requests).
            return new AssignmentResult(false, "Staff member is already assigned to an overlapping shift.", null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            return new AssignmentResult(false, "This staff member already has an assignment for this shift.", null);
        }
        catch (DbUpdateException ex) when (IsRequiredRoleViolation(ex))
        {
            return new AssignmentResult(false, RequiredRoleFailureMessage, null);
        }

        return new AssignmentResult(true, null, assignment.Id, check.IsOvertimeWarning);
    }

    /// <summary>
    /// venueId/from/to filter through the parent OperationalShift since
    /// ShiftAssignment itself only stores ShiftId — kept as a join
    /// rather than denormalizing venue/time onto the assignment row.
    /// </summary>
    public IQueryable<ShiftAssignment> ListQuery(AssignmentListFilter filter)
    {
        var query = _db.ShiftAssignments.AsNoTracking().Include(a => a.Shift).AsQueryable();

        if (filter.StaffMemberId is not null)
            query = query.Where(a => a.StaffMemberId == filter.StaffMemberId);
        if (filter.Status is not null)
            query = query.Where(a => a.Status == filter.Status);
        if (filter.VenueId is not null)
            query = query.Where(a => a.Shift!.VenueId == filter.VenueId);
        if (filter.From is not null)
            query = query.Where(a => a.Shift!.EndsAt >= filter.From);
        if (filter.To is not null)
            query = query.Where(a => a.Shift!.StartsAt <= filter.To);

        return query.OrderBy(a => a.Shift!.StartsAt);
    }

    public async Task<ShiftAssignment?> GetAsync(Guid id, CancellationToken ct) =>
        await _db.ShiftAssignments.AsNoTracking().Include(a => a.Shift).Include(a => a.StaffMember)
            .FirstOrDefaultAsync(a => a.Id == id, ct);

    /// <summary>
    /// Status transitions only — reassigning to a different shift or
    /// staff member is deliberately not supported here, since that's
    /// really "cancel this one, create a new one" (and re-runs the
    /// double-booking check via CreateAsync) rather than an in-place
    /// mutation of a row the overlap-exclusion constraint is keyed on.
    /// </summary>
    public async Task<AssignmentOperationResult> UpdateStatusAsync(Guid id, AssignmentStatus newStatus, CancellationToken ct)
    {
        var assignment = await _db.ShiftAssignments.Include(a => a.Shift)
            .FirstOrDefaultAsync(a => a.Id == id, ct);
        if (assignment is null)
            return new AssignmentOperationResult(false, "Shift assignment not found.");

        if (assignment.Status is AssignmentStatus.Cancelled or AssignmentStatus.Completed)
            return new AssignmentOperationResult(false, $"Cannot change status of a {assignment.Status} assignment.");

        if (newStatus is not (AssignmentStatus.Cancelled or AssignmentStatus.Completed or AssignmentStatus.NoShow)
            && assignment.Shift?.RequiredOperationalRoleId is Guid requiredRoleId
            && !await _db.StaffOperationalRoles.AsNoTracking().AnyAsync(
                role => role.StaffMemberId == assignment.StaffMemberId
                    && role.OperationalRoleId == requiredRoleId, ct))
            return new AssignmentOperationResult(false, RequiredRoleFailureMessage);

        assignment.Status = newStatus;
        _db.PublishOutboxEvent(assignment.TenantId, "ShiftAssignment.StatusChanged", new { AssignmentId = assignment.Id, newStatus });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsRequiredRoleViolation(ex))
        {
            return new AssignmentOperationResult(false, RequiredRoleFailureMessage);
        }

        return new AssignmentOperationResult(true, null);
    }

    public Task<AssignmentOperationResult> CancelAsync(Guid id, CancellationToken ct) =>
        UpdateStatusAsync(id, AssignmentStatus.Cancelled, ct);

    private static bool IsRequiredRoleViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: "P0001",
            MessageText: var message
        } && message.Contains("does not hold the shift required operational role", StringComparison.Ordinal);
}
