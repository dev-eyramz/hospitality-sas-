using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Staff;

public record ClockInRequest(Guid StaffMemberId, Guid VenueId, decimal Latitude, decimal Longitude, Guid? ShiftAssignmentId);
public record ClockInResult(bool Success, string? Error, Guid? EntryId = null, bool GeofenceVerified = false);

public record TimeClockOperationResult(bool Success, string? Error);

public record TimeClockListFilter(Guid? StaffMemberId, Guid? VenueId, DateTimeOffset? From, DateTimeOffset? To, bool? OpenOnly);

/// <summary>
/// Manager correction to a clock entry. Every field is optional/nullable
/// so a manager can fix just the one thing that was wrong (e.g. forgot
/// to clock out) without having to resupply the rest. Correcting a
/// closed entry always clears IsGeofenceVerified back to true — a
/// manager typing in a time by hand isn't a GPS reading, so the flag
/// stops meaning what it originally meant once it's been hand-edited.
/// </summary>
public record EditTimeClockEntryRequest(DateTimeOffset? ClockInTime, DateTimeOffset? ClockOutTime, string? CorrectionReason);

/// <summary>
/// Geofence verification here is a USEFUL SIGNAL, not a fraud-proof
/// control — see the SCOPE NOTE in 011_time_clock_entries.sql. It
/// confirms reported coordinates are near the venue; it cannot confirm
/// those coordinates are real. Anti-spoofing (location-integrity detection,
/// device attestation, root/jailbreak detection) requires a native
/// mobile SDK component this backend does not have — the
/// device_attestation column exists to receive that signal once a
/// mobile client sends it, not to manufacture it here.
/// </summary>
public class TimeClockService
{
    private const double DefaultGeofenceRadiusMeters = 150;

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public TimeClockService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<ClockInResult> ClockInAsync(ClockInRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new ClockInResult(false, "No tenant resolved for this request.");

        var venue = await _db.Venues.AsNoTracking().FirstOrDefaultAsync(v => v.Id == request.VenueId, ct);
        if (venue is null)
            return new ClockInResult(false, "Venue not found.");

        var staff = await _db.StaffMembers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.StaffMemberId, ct);
        if (staff is null || staff.VenueId != request.VenueId)
            return new ClockInResult(false, "Staff member does not belong to this venue.");

        var alreadyClockedIn = await _db.Set<TimeClockEntry>()
            .AsNoTracking()
            .AnyAsync(e => e.StaffMemberId == request.StaffMemberId && e.ClockOutTime == null, ct);
        if (alreadyClockedIn)
            return new ClockInResult(false, "Staff member already has an open clock-in — clock out first.");

        var isVerified = IsWithinGeofence(
            request.Latitude, request.Longitude,
            venue.Latitude, venue.Longitude,
            DefaultGeofenceRadiusMeters);

        var entry = new TimeClockEntry
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            StaffMemberId = request.StaffMemberId,
            VenueId = request.VenueId,
            ShiftAssignmentId = request.ShiftAssignmentId,
            ClockInTime = DateTimeOffset.UtcNow,
            ClockInLat = request.Latitude,
            ClockInLong = request.Longitude,
            IsGeofenceVerified = isVerified,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<TimeClockEntry>().Add(entry);
        await _db.SaveChangesAsync(ct);

        // isVerified == false is deliberately NOT a hard block here —
        // GPS drift indoors/underground is common and blocking clock-in
        // outright creates a worse operational problem than a flagged
        // row a manager can review. Surface it to the caller so the
        // client can warn the employee, and let managers query
        // IsGeofenceVerified == false entries for review.
        return new ClockInResult(true, null, entry.Id, isVerified);
    }

    public async Task<TimeClockOperationResult> ClockOutAsync(Guid staffMemberId, CancellationToken ct)
    {
        var entry = await _db.Set<TimeClockEntry>()
            .Where(e => e.StaffMemberId == staffMemberId && e.ClockOutTime == null)
            .OrderByDescending(e => e.ClockInTime)
            .FirstOrDefaultAsync(ct);

        if (entry is null)
            return new TimeClockOperationResult(false, "No open clock-in for this staff member.");

        var now = DateTimeOffset.UtcNow;
        if (entry.BreakStartTime is not null && entry.BreakEndTime is null)
            entry.BreakEndTime = now; // clocking out implicitly ends a still-open break

        entry.ClockOutTime = now;
        await _db.SaveChangesAsync(ct);
        return new TimeClockOperationResult(true, null);
    }

    public async Task<TimeClockOperationResult> BreakStartAsync(Guid staffMemberId, CancellationToken ct)
    {
        var entry = await GetOpenEntryAsync(staffMemberId, ct);
        if (entry is null)
            return new TimeClockOperationResult(false, "No open clock-in for this staff member.");

        if (entry.BreakStartTime is not null && entry.BreakEndTime is null)
            return new TimeClockOperationResult(false, "A break is already in progress.");

        // A new break start clears any previous (already-ended) break on
        // this entry — this model supports one active/most-recent break
        // per shift, not a running log of every break taken.
        entry.BreakStartTime = DateTimeOffset.UtcNow;
        entry.BreakEndTime = null;
        await _db.SaveChangesAsync(ct);
        return new TimeClockOperationResult(true, null);
    }

    public async Task<TimeClockOperationResult> BreakEndAsync(Guid staffMemberId, CancellationToken ct)
    {
        var entry = await GetOpenEntryAsync(staffMemberId, ct);
        if (entry is null)
            return new TimeClockOperationResult(false, "No open clock-in for this staff member.");

        if (entry.BreakStartTime is null || entry.BreakEndTime is not null)
            return new TimeClockOperationResult(false, "No break is currently in progress.");

        entry.BreakEndTime = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return new TimeClockOperationResult(true, null);
    }

    private Task<TimeClockEntry?> GetOpenEntryAsync(Guid staffMemberId, CancellationToken ct) =>
        _db.Set<TimeClockEntry>()
            .Where(e => e.StaffMemberId == staffMemberId && e.ClockOutTime == null)
            .OrderByDescending(e => e.ClockInTime)
            .FirstOrDefaultAsync(ct);

    public IQueryable<TimeClockEntry> ListQuery(TimeClockListFilter filter)
    {
        var query = _db.Set<TimeClockEntry>().AsNoTracking().AsQueryable();

        if (filter.StaffMemberId is not null)
            query = query.Where(e => e.StaffMemberId == filter.StaffMemberId);
        if (filter.VenueId is not null)
            query = query.Where(e => e.VenueId == filter.VenueId);
        if (filter.From is not null)
            query = query.Where(e => e.ClockInTime >= filter.From);
        if (filter.To is not null)
            query = query.Where(e => e.ClockInTime < filter.To);
        if (filter.OpenOnly == true)
            query = query.Where(e => e.ClockOutTime == null);

        return query.OrderByDescending(e => e.ClockInTime);
    }

    /// <summary>
    /// Manager correction, not a self-service edit — see the
    /// [Authorize(Roles = "Owner,Manager")] on the controller action.
    /// Deliberately does not re-run geofence math on the corrected
    /// times: IsGeofenceVerified described a GPS reading that no longer
    /// applies once a human has typed in a replacement time, so it's
    /// reset to true (verified-by-a-human) rather than recomputed
    /// against coordinates that were never re-collected.
    /// </summary>
    public async Task<TimeClockOperationResult> EditEntryAsync(Guid entryId, Guid correctedByStaffId, EditTimeClockEntryRequest request, CancellationToken ct)
    {
        var entry = await _db.Set<TimeClockEntry>().FirstOrDefaultAsync(e => e.Id == entryId, ct);
        if (entry is null)
            return new TimeClockOperationResult(false, "Time clock entry not found.");

        var newClockIn = request.ClockInTime ?? entry.ClockInTime;
        var newClockOut = request.ClockOutTime ?? entry.ClockOutTime;
        if (newClockOut is not null && newClockOut <= newClockIn)
            return new TimeClockOperationResult(false, "Clock-out time must be after clock-in time.");

        entry.ClockInTime = newClockIn;
        entry.ClockOutTime = newClockOut;
        entry.IsGeofenceVerified = true;
        entry.CorrectedByStaffId = correctedByStaffId;
        entry.CorrectionReason = request.CorrectionReason;
        entry.CorrectedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);
        return new TimeClockOperationResult(true, null);
    }

    /// <summary>
    /// Bulk-approves every clocked-out, not-yet-approved entry in
    /// range — see 044_time_clock_approval.sql's doc comment for why
    /// this is a bulk range operation rather than a real "timesheet"
    /// entity (this codebase doesn't have one; payroll runs compute
    /// straight off time_clock_entries). Entries still open (no
    /// clock-out yet) are silently excluded rather than erroring —
    /// approving an in-progress shift makes no sense, and a manager
    /// running end-of-week approval shouldn't have to know which of
    /// their staff forgot to clock out before this succeeds.
    /// </summary>
    public async Task<int> ApproveEntriesAsync(Guid venueId, DateTimeOffset from, DateTimeOffset to, Guid approvedByStaffId, CancellationToken ct)
    {
        return await _db.Set<TimeClockEntry>()
            .Where(e => e.VenueId == venueId
                && e.ClockInTime >= from && e.ClockInTime < to
                && e.ClockOutTime != null
                && e.ApprovedAt == null)
            .ExecuteUpdateAsync(e => e
                .SetProperty(x => x.ApprovedByStaffId, approvedByStaffId)
                .SetProperty(x => x.ApprovedAt, DateTimeOffset.UtcNow), ct);
    }

    private static bool IsWithinGeofence(decimal lat1, decimal lon1, decimal? lat2, decimal? lon2, double maxRadiusMeters)
    {
        if (lat2 is null || lon2 is null)
            return true; // venue has no configured coordinates yet — don't block on missing config

        const double earthRadiusMeters = 6371e3;
        var phi1 = (double)lat1 * Math.PI / 180;
        var phi2 = (double)lat2.Value * Math.PI / 180;
        var deltaPhi = ((double)lat2.Value - (double)lat1) * Math.PI / 180;
        var deltaLambda = ((double)lon2.Value - (double)lon1) * Math.PI / 180;

        var a = Math.Sin(deltaPhi / 2) * Math.Sin(deltaPhi / 2)
                + Math.Cos(phi1) * Math.Cos(phi2) * Math.Sin(deltaLambda / 2) * Math.Sin(deltaLambda / 2);
        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        var distance = earthRadiusMeters * c;

        return distance <= maxRadiusMeters;
    }
}
