using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Staff;

public record CreateStaffMemberRequest(
    Guid VenueId, string OperationalRoleKey, string FirstName, string LastName, string? Email,
    EmploymentType EmploymentType, DateOnly? HireDate);

public record UpdateStaffMemberRequest(
    string? FirstName, string? LastName, string? Email, string? Phone,
    string? AddressLine1, string? AddressLine2, string? City, string? Region, string? PostalCode);

public record SetCompensationRequest(Guid StaffMemberId, PayType PayType, decimal? HourlyRate, decimal? AnnualSalary, DateOnly EffectiveFrom);

public record StaffOperationResult(bool Success, string? Error, Guid? StaffMemberId = null);

/// <summary>
/// Staff CRUD plus the two operations that genuinely need to be
/// SERVICE-layer logic rather than a controller doing a bare EF
/// update: compensation changes (must close out the previous
/// effective-dated record, not just insert a new one and hope the
/// exclusion constraint catches mistakes) and termination
/// (an offboarding workflow, not a field flip — see TerminateAsync).
/// </summary>
public class StaffManagementService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public StaffManagementService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<StaffOperationResult> CreateAsync(CreateStaffMemberRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new StaffOperationResult(false, "No tenant resolved for this request.");

        var operationalRoleKey = request.OperationalRoleKey?.Trim();
        if (string.IsNullOrWhiteSpace(operationalRoleKey) || operationalRoleKey == "Manager")
            return new StaffOperationResult(false, "Select an assignable operational role.");

        var isBuiltInRole = Enum.TryParse<TenantJobRole>(operationalRoleKey, false, out var builtInRole)
            && Enum.IsDefined(builtInRole);
        if (!isBuiltInRole && !await _db.TenantCustomJobRoles.AnyAsync(
                role => role.TenantId == _tenantContext.TenantId.Value && role.RoleKey == operationalRoleKey, ct))
            return new StaffOperationResult(false, "The selected operational role is no longer available.");

        var staff = new StaffMember
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = request.VenueId,
            OperationalRoleKey = operationalRoleKey,
            FirstName = request.FirstName,
            LastName = request.LastName,
            Email = request.Email,
            EmploymentType = request.EmploymentType,
            EmploymentStatus = EmploymentStatus.Active,
            HireDate = request.HireDate,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.StaffMembers.Add(staff);
        await _db.SaveChangesAsync(ct);

        return new StaffOperationResult(true, null, staff.Id);
    }

    public Task<StaffMember?> GetAsync(Guid staffMemberId, CancellationToken ct) =>
        _db.StaffMembers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffMemberId, ct);

    public async Task<StaffOperationResult> UpdateAsync(Guid staffMemberId, UpdateStaffMemberRequest request, CancellationToken ct)
    {
        var staff = await _db.StaffMembers.FirstOrDefaultAsync(s => s.Id == staffMemberId, ct);
        if (staff is null)
            return new StaffOperationResult(false, "Staff member not found.");

        if (request.FirstName is not null) staff.FirstName = request.FirstName;
        if (request.LastName is not null) staff.LastName = request.LastName;
        if (request.Email is not null) staff.Email = request.Email;
        if (request.Phone is not null) staff.Phone = request.Phone;
        if (request.AddressLine1 is not null) staff.AddressLine1 = request.AddressLine1;
        if (request.AddressLine2 is not null) staff.AddressLine2 = request.AddressLine2;
        if (request.City is not null) staff.City = request.City;
        if (request.Region is not null) staff.Region = request.Region;
        if (request.PostalCode is not null) staff.PostalCode = request.PostalCode;

        await _db.SaveChangesAsync(ct);
        return new StaffOperationResult(true, null, staffMemberId);
    }

    /// <summary>
    /// The counterpart to TerminateAsync — brings a terminated staff
    /// member back as Active. Deliberately does NOT restore their old
    /// UserAccount access or re-create shift assignments; those are
    /// separate, explicit actions a manager takes afterward (granting
    /// login access again, scheduling them). Rehiring just re-opens the
    /// employment record itself. HireDate is updated to the rehire
    /// date since that's the start of THIS employment period —
    /// TerminationDate/TerminationReason are left in place as history
    /// of the prior period rather than cleared.
    /// </summary>
    public async Task<StaffOperationResult> RehireAsync(Guid staffMemberId, DateOnly rehireDate, CancellationToken ct)
    {
        var staff = await _db.StaffMembers.FirstOrDefaultAsync(s => s.Id == staffMemberId, ct);
        if (staff is null)
            return new StaffOperationResult(false, "Staff member not found.");

        if (staff.EmploymentStatus != EmploymentStatus.Terminated)
            return new StaffOperationResult(false, "Only a terminated staff member can be rehired.");

        staff.EmploymentStatus = EmploymentStatus.Active;
        staff.IsActive = true;
        staff.HireDate = rehireDate;

        _db.PublishOutboxEvent(staff.TenantId, "StaffMember.Rehired", new { StaffMemberId = staffMemberId, RehireDate = rehireDate });

        await _db.SaveChangesAsync(ct);
        return new StaffOperationResult(true, null, staffMemberId);
    }

    /// <summary>
    /// Closes out whatever compensation record is currently open
    /// (EffectiveTo = the day before the new record starts) and adds
    /// the new one — never just inserts and relies on the exclusion
    /// constraint to reject overlaps, since that would surface as a
    /// raw Postgres error for the completely normal case of "give this
    /// person a raise." The exclusion constraint remains the backstop
    /// for genuine mistakes (e.g. two raises effective the same day
    /// entered by different managers concurrently).
    /// </summary>
    public async Task<StaffOperationResult> SetCompensationAsync(SetCompensationRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new StaffOperationResult(false, "No tenant resolved for this request.");

        if (request.PayType == PayType.Hourly && request.HourlyRate is null)
            return new StaffOperationResult(false, "Hourly pay type requires an hourly rate.");
        if (request.PayType == PayType.Salary && request.AnnualSalary is null)
            return new StaffOperationResult(false, "Salary pay type requires an annual salary.");

        var currentOpen = await _db.Set<StaffCompensation>()
            .Where(c => c.StaffMemberId == request.StaffMemberId && c.EffectiveTo == null)
            .FirstOrDefaultAsync(ct);

        if (currentOpen is not null)
        {
            if (currentOpen.EffectiveFrom >= request.EffectiveFrom)
                return new StaffOperationResult(false, "New effective date must be after the current compensation record's start date.");

            currentOpen.EffectiveTo = request.EffectiveFrom.AddDays(-1);
        }

        var newRecord = new StaffCompensation
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            StaffMemberId = request.StaffMemberId,
            PayType = request.PayType,
            HourlyRate = request.HourlyRate,
            AnnualSalary = request.AnnualSalary,
            EffectiveFrom = request.EffectiveFrom,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<StaffCompensation>().Add(newRecord);
        await _db.SaveChangesAsync(ct);

        return new StaffOperationResult(true, null, request.StaffMemberId);
    }

    /// <summary>
    /// An offboarding WORKFLOW, not a field update. Terminating
    /// someone without this composed behavior would leave: future
    /// shifts still assigned to someone who's gone (a manager
    /// discovers this the morning of the shift), and their login still
    /// active (a real security problem — a terminated employee keeping
    /// API access). Deliberately does NOT delete the StaffMember row
    /// or any historical shift/payroll records — those need to survive
    /// for past payroll runs and audit history to remain meaningful.
    /// </summary>
    public async Task<StaffOperationResult> TerminateAsync(Guid staffMemberId, DateOnly terminationDate, string reason, CancellationToken ct)
    {
        var staff = await _db.StaffMembers.FirstOrDefaultAsync(s => s.Id == staffMemberId, ct);
        if (staff is null)
            return new StaffOperationResult(false, "Staff member not found.");

        if (staff.EmploymentStatus == EmploymentStatus.Terminated)
            return new StaffOperationResult(false, "Staff member is already terminated.");

        staff.EmploymentStatus = EmploymentStatus.Terminated;
        staff.TerminationDate = terminationDate;
        staff.TerminationReason = reason;
        staff.IsActive = false;

        // Cancel future shift assignments — a terminated staff member
        // shouldn't silently remain on tomorrow's schedule. Past/
        // completed assignments are left alone; they're historical
        // fact, not something to retroactively alter.
        var futureAssignments = await _db.ShiftAssignments
            .Where(a => a.StaffMemberId == staffMemberId)
            .Where(a => a.Status != AssignmentStatus.Cancelled && a.Status != AssignmentStatus.Completed && a.Status != AssignmentStatus.NoShow)
            .Join(_db.OperationalShifts, a => a.ShiftId, s => s.Id, (a, s) => new { Assignment = a, s.StartsAt })
            .Where(x => x.StartsAt > DateTimeOffset.UtcNow)
            .Select(x => x.Assignment)
            .ToListAsync(ct);

        foreach (var assignment in futureAssignments)
            assignment.Status = AssignmentStatus.Cancelled;

        // Deactivate login access — a real security requirement, not
        // just tidiness. Doesn't delete the UserAccount (audit history
        // of who they were and what they did stays intact).
        await _db.Set<UserAccount>()
            .Where(u => u.StaffMemberId == staffMemberId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false), ct);

        _db.PublishOutboxEvent(staff.TenantId, "StaffMember.Terminated", new
        {
            StaffMemberId = staffMemberId,
            TerminationDate = terminationDate,
            Reason = reason,
            CancelledFutureAssignments = futureAssignments.Count
        });

        await _db.SaveChangesAsync(ct);
        return new StaffOperationResult(true, null, staffMemberId);
    }
}
