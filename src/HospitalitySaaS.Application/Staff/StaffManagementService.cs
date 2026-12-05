using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Staff;

public record CreateStaffMemberRequest(
    Guid VenueId, string? PositionTitle, IReadOnlyCollection<Guid>? OperationalRoleIds,
    string FirstName, string LastName, string? Email, EmploymentType EmploymentType, DateOnly? HireDate);

public record UpdateStaffMemberRequest(
    string? FirstName, string? LastName, string? Email, string? Phone,
    string? AddressLine1, string? AddressLine2, string? City, string? Region, string? PostalCode,
    string? PositionTitle, IReadOnlyCollection<Guid>? OperationalRoleIds);

public record SetCompensationRequest(Guid StaffMemberId, PayType PayType, decimal? HourlyRate, decimal? AnnualSalary, DateOnly EffectiveFrom);

public record StaffOperationResult(
    bool Success, string? Error, Guid? StaffMemberId = null, Guid? OperationalRoleId = null);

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

        if (request.PositionTitle?.Trim().Length > 120)
            return new StaffOperationResult(false, "Position title must be 120 characters or fewer.");
        if (!await _db.Venues.AnyAsync(venue => venue.Id == request.VenueId, ct))
            return new StaffOperationResult(false, "The selected venue is no longer available.");

        var operationalRoleIds = request.OperationalRoleIds?.Distinct().ToArray() ?? [];
        if (!await AreOperationalRolesAvailableAsync(operationalRoleIds, ct))
            return new StaffOperationResult(false, "One or more selected operational roles are no longer available.");

        var staff = new StaffMember
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = request.VenueId,
            PositionTitle = NormalizePositionTitle(request.PositionTitle),
            FirstName = request.FirstName,
            LastName = request.LastName,
            Email = request.Email,
            EmploymentType = request.EmploymentType,
            EmploymentStatus = EmploymentStatus.Active,
            HireDate = request.HireDate,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };

        foreach (var roleId in operationalRoleIds)
        {
            staff.OperationalRoleAssignments.Add(new StaffOperationalRole
            {
                Id = Guid.NewGuid(),
                TenantId = staff.TenantId,
                StaffMemberId = staff.Id,
                OperationalRoleId = roleId,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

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
        if (request.PositionTitle is not null)
        {
            if (request.PositionTitle.Trim().Length > 120)
                return new StaffOperationResult(false, "Position title must be 120 characters or fewer.");
            staff.PositionTitle = NormalizePositionTitle(request.PositionTitle);
        }

        if (request.OperationalRoleIds is not null)
        {
            var requestedRoleIds = request.OperationalRoleIds.Distinct().ToArray();
            if (!await AreOperationalRolesAvailableAsync(requestedRoleIds, ct))
                return new StaffOperationResult(false, "One or more selected operational roles are no longer available.");

            var currentRoleIds = await _db.StaffOperationalRoles
                .Where(assignment => assignment.StaffMemberId == staffMemberId)
                .Select(assignment => assignment.OperationalRoleId)
                .ToArrayAsync(ct);
            var removedRoleIds = currentRoleIds.Except(requestedRoleIds).ToArray();
            if (removedRoleIds.Length > 0)
            {
                var now = DateTimeOffset.UtcNow;
                var hasRequiredFutureShift = await _db.ShiftAssignments.AsNoTracking()
                    .Where(assignment => assignment.StaffMemberId == staffMemberId
                        && assignment.Status != AssignmentStatus.Cancelled
                        && assignment.Status != AssignmentStatus.Completed
                        && assignment.Status != AssignmentStatus.NoShow)
                    .Join(_db.OperationalShifts, assignment => assignment.ShiftId, shift => shift.Id,
                        (assignment, shift) => shift)
                    .AnyAsync(shift => shift.StartsAt > now
                        && shift.RequiredOperationalRoleId.HasValue
                        && removedRoleIds.Contains(shift.RequiredOperationalRoleId.Value), ct);
                if (hasRequiredFutureShift)
                    return new StaffOperationResult(false, "A removed role is required by one of this staff member's future shifts.");
            }

            var currentAssignments = await _db.StaffOperationalRoles
                .Where(assignment => assignment.StaffMemberId == staffMemberId)
                .ToListAsync(ct);
            var assignmentsToRemove = currentAssignments
                .Where(assignment => removedRoleIds.Contains(assignment.OperationalRoleId))
                .ToArray();
            _db.StaffOperationalRoles.RemoveRange(assignmentsToRemove);
            foreach (var roleId in requestedRoleIds.Except(currentRoleIds))
            {
                _db.StaffOperationalRoles.Add(new StaffOperationalRole
                {
                    Id = Guid.NewGuid(),
                    TenantId = staff.TenantId,
                    StaffMemberId = staff.Id,
                    OperationalRoleId = roleId,
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }
        }

        await _db.SaveChangesAsync(ct);
        return new StaffOperationResult(true, null, staffMemberId);
    }

    public async Task<IReadOnlyList<TenantOperationalRole>> ListOperationalRolesAsync(CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            throw new InvalidOperationException("No tenant resolved for this request.");

        var existingKeys = await _db.TenantOperationalRoles
            .Where(role => role.TenantId == tenantId)
            .Select(role => role.RoleKey)
            .ToListAsync(ct);
        var missing = OperationalRoleDefaults.Standard
            .Where(role => !existingKeys.Contains(role.Key, StringComparer.Ordinal))
            .Select(role => new TenantOperationalRole
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RoleKey = role.Key,
                Name = role.Name,
                IsCustom = false,
                CreatedAt = DateTimeOffset.UtcNow
            })
            .ToArray();
        if (missing.Length > 0)
        {
            _db.TenantOperationalRoles.AddRange(missing);
            await _db.SaveChangesAsync(ct);
        }

        return await _db.TenantOperationalRoles.AsNoTracking()
            .Where(role => role.TenantId == tenantId)
            .OrderBy(role => role.Name)
            .ToListAsync(ct);
    }

    public async Task<StaffOperationResult> CreateOperationalRoleAsync(string name, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new StaffOperationResult(false, "No tenant resolved for this request.");

        name = name.Trim();
        if (name.Length is 0 or > 100)
            return new StaffOperationResult(false, "Role name must be between 1 and 100 characters.");
        if (await _db.TenantOperationalRoles.AnyAsync(
                role => role.TenantId == tenantId && role.Name.ToLower() == name.ToLower(), ct))
            return new StaffOperationResult(false, "An operational role with that name already exists.");

        var role = new TenantOperationalRole
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            RoleKey = $"custom_{Guid.NewGuid():N}",
            Name = name,
            IsCustom = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.TenantOperationalRoles.Add(role);
        await _db.SaveChangesAsync(ct);
        return new StaffOperationResult(true, null, OperationalRoleId: role.Id);
    }

    public async Task<StaffOperationResult> RenameOperationalRoleAsync(Guid roleId, string name, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new StaffOperationResult(false, "No tenant resolved for this request.");

        name = name.Trim();
        if (name.Length is 0 or > 100)
            return new StaffOperationResult(false, "Role name must be between 1 and 100 characters.");

        var role = await _db.TenantOperationalRoles
            .FirstOrDefaultAsync(candidate => candidate.Id == roleId, ct);
        if (role is null)
            return new StaffOperationResult(false, "Operational role not found.");
        if (!role.IsCustom)
            return new StaffOperationResult(false, "Standard operational roles cannot be renamed.");
        if (await _db.TenantOperationalRoles.AnyAsync(
                candidate => candidate.TenantId == tenantId && candidate.Id != roleId
                    && candidate.Name.ToLower() == name.ToLower(), ct))
            return new StaffOperationResult(false, "An operational role with that name already exists.");

        role.Name = name;
        await _db.SaveChangesAsync(ct);
        return new StaffOperationResult(true, null, OperationalRoleId: roleId);
    }

    public async Task<StaffOperationResult> DeleteOperationalRoleAsync(Guid roleId, CancellationToken ct)
    {
        var role = await _db.TenantOperationalRoles.FirstOrDefaultAsync(candidate => candidate.Id == roleId, ct);
        if (role is null)
            return new StaffOperationResult(false, "Operational role not found.");
        if (!role.IsCustom)
            return new StaffOperationResult(false, "Standard operational roles cannot be deleted.");

        if (await _db.StaffOperationalRoles.AnyAsync(assignment => assignment.OperationalRoleId == roleId, ct)
            || await _db.OperationalShifts.AnyAsync(shift => shift.RequiredOperationalRoleId == roleId, ct))
            return new StaffOperationResult(false, "This role is assigned to staff or required by a shift and cannot be deleted.");

        _db.TenantOperationalRoles.Remove(role);
        await _db.SaveChangesAsync(ct);
        return new StaffOperationResult(true, null, OperationalRoleId: roleId);
    }

    private async Task<bool> AreOperationalRolesAvailableAsync(Guid[] roleIds, CancellationToken ct)
    {
        if (roleIds.Length == 0)
            return true;

        var availableCount = await _db.TenantOperationalRoles
            .CountAsync(role => roleIds.Contains(role.Id), ct);
        return availableCount == roleIds.Length;
    }

    private static string? NormalizePositionTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) ? null : title.Trim();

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
