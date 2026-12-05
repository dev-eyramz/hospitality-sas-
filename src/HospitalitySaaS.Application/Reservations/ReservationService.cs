using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Reservations;

public record CreateReservationRequest(
    Guid VenueId, string CustomerName, string? CustomerPhone, int PartySize, DateTimeOffset ReservationTime,
    string? Notes, Guid? CustomerAccountId = null);
public record StorefrontReservationRequest(
    Guid VenueId, int PartySize, DateTimeOffset ReservationTime, string? Notes, Guid? DiningTableId = null);
public record StorefrontReservationSummary(
    Guid Id, Guid VenueId, string VenueName, int PartySize, DateTimeOffset ReservationTime, string Status,
    string? Notes, DateTimeOffset CreatedAt, string? DiningTableLabel = null);
public record AvailableDiningTable(Guid Id, string Label, int SeatCapacity);
public record ReservationOperationResult(bool Success, string? Error, Guid? ReservationId = null);
public record ReservationAvailabilitySettings(int DurationMinutes, int IntervalMinutes);

/// <summary>
/// A reservation does NOT lock a specific table until SeatAsync — see
/// 028_reservations_and_waitlist.sql's file header for why (real
/// dining rooms don't know exactly when a currently-seated party will
/// leave, so hard-locking a table against a future reservation time
/// doesn't match how turnover actually works). Table assignment
/// happens at check-in, reusing the same dining_tables.status
/// mechanism dine-in orders already use.
/// </summary>
public class ReservationService
{
    public static ReservationAvailabilitySettings ResolveAvailabilitySettings(
        int? configuredDurationMinutes, int? configuredIntervalMinutes, int? durationOverrideMinutes = null)
    {
        var duration = durationOverrideMinutes is > 0
            ? durationOverrideMinutes.Value
            : configuredDurationMinutes is > 0
                ? configuredDurationMinutes.Value
                : Venue.DefaultReservationDurationMinutes;
        var interval = configuredIntervalMinutes is > 0
            ? configuredIntervalMinutes.Value
            : Venue.DefaultReservationAvailabilityIntervalMinutes;
        return new ReservationAvailabilitySettings(duration, interval);
    }

    private static readonly Dictionary<ReservationStatus, ReservationStatus[]> ValidTransitions = new()
    {
        [ReservationStatus.PaymentPending] = new[] { ReservationStatus.Cancelled },
        [ReservationStatus.Requested] = new[] { ReservationStatus.Confirmed, ReservationStatus.Cancelled },
        [ReservationStatus.Confirmed] = new[] { ReservationStatus.Seated, ReservationStatus.Cancelled, ReservationStatus.NoShow },
        [ReservationStatus.Seated] = new[] { ReservationStatus.Completed },
        [ReservationStatus.Completed] = Array.Empty<ReservationStatus>(),
        [ReservationStatus.Cancelled] = Array.Empty<ReservationStatus>(),
        [ReservationStatus.NoShow] = Array.Empty<ReservationStatus>(),
    };

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly BookingPaymentService _bookingPayments;

    public ReservationService(
        AppDbContext db,
        ITenantContext tenantContext,
        BookingPaymentService bookingPayments)
    {
        _db = db;
        _tenantContext = tenantContext;
        _bookingPayments = bookingPayments;
    }

    public async Task<ReservationOperationResult> CreateAsync(CreateReservationRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new ReservationOperationResult(false, "No tenant resolved for this request.");

        var reservation = new Reservation
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = request.VenueId,
            CustomerAccountId = request.CustomerAccountId,
            CustomerName = request.CustomerName,
            CustomerPhone = request.CustomerPhone,
            PartySize = request.PartySize,
            ReservationTime = request.ReservationTime,
            Status = ReservationStatus.Requested,
            Notes = request.Notes,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<Reservation>().Add(reservation);
        _db.PublishOutboxEvent(_tenantContext.TenantId.Value, "Reservation.Requested", new
        {
            ReservationId = reservation.Id,
            request.VenueId,
            request.ReservationTime,
            request.PartySize
        });

        await _db.SaveChangesAsync(ct);
        return new ReservationOperationResult(true, null, reservation.Id);
    }

    public async Task<ReservationOperationResult> CreateForCustomerAsync(
        Guid customerAccountId, StorefrontReservationRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new ReservationOperationResult(false, "No tenant resolved for this request.");
        if (request.PartySize is < 1 or > 20)
            return new ReservationOperationResult(false, "Party size must be between 1 and 20.");
        if (request.ReservationTime <= DateTimeOffset.UtcNow)
            return new ReservationOperationResult(false, "Choose a reservation time in the future.");
        if (request.Notes?.Length > 500)
            return new ReservationOperationResult(false, "Notes cannot exceed 500 characters.");

        var account = await _db.CustomerAccounts.FirstOrDefaultAsync(
            a => a.Id == customerAccountId && a.TenantId == tenantId, ct);
        if (account is null || account.Status != CustomerAccountStatus.Approved || !account.IsActive)
            return new ReservationOperationResult(false, "This customer account is not active.");

        var venueSettings = await _db.Venues.AsNoTracking()
            .Where(venue => venue.Id == request.VenueId && venue.TenantId == tenantId && venue.IsActive)
            .Select(venue => (int?)venue.ReservationDurationMinutes)
            .FirstOrDefaultAsync(ct);
        if (venueSettings is null)
            return new ReservationOperationResult(false, "Venue not found or unavailable.");
        var reservationDurationMinutes = venueSettings.Value;

        var customerName = account.EntityType == CustomerEntityType.Team
            ? account.AdminName ?? account.TeamName
            : $"{account.FirstName} {account.LastName}".Trim();
        if (string.IsNullOrWhiteSpace(customerName))
            customerName = account.Email;

        if (request.DiningTableId is not Guid diningTableId)
            return await CreateAsync(new CreateReservationRequest(
                request.VenueId, customerName, account.Phone, request.PartySize, request.ReservationTime,
                request.Notes?.Trim(), account.Id), ct);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var table = await _db.Set<DiningTable>()
            .FromSqlInterpolated($"SELECT * FROM dining_tables WHERE id = {diningTableId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (table is null || table.TenantId != tenantId || table.VenueId != request.VenueId ||
            !table.IsActive || table.Status != TableStatus.Available)
            return new ReservationOperationResult(false, "Selected table is not available.");
        if (table.SeatCapacity < request.PartySize)
            return new ReservationOperationResult(false, "Selected table does not fit your party.");

        var slotEnd = request.ReservationTime.AddMinutes(reservationDurationMinutes);
        var tableAlreadyBooked = await _db.Set<Reservation>().AnyAsync(reservation =>
            reservation.TenantId == tenantId &&
            reservation.DiningTableId == diningTableId &&
            (reservation.Status == ReservationStatus.PaymentPending && reservation.PaymentHoldExpiresAt > DateTimeOffset.UtcNow
                || reservation.Status == ReservationStatus.Requested
                || reservation.Status == ReservationStatus.Confirmed
                || reservation.Status == ReservationStatus.Seated) &&
            reservation.ReservationTime < slotEnd &&
            reservation.ReservationTime.AddMinutes(reservationDurationMinutes) > request.ReservationTime, ct);
        if (tableAlreadyBooked)
            return new ReservationOperationResult(false, "Selected table is no longer available for that time.");

        var reservation = new Reservation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            CustomerAccountId = account.Id,
            CustomerName = customerName,
            CustomerPhone = account.Phone,
            PartySize = request.PartySize,
            ReservationTime = request.ReservationTime,
            DiningTableId = table.Id,
            Status = ReservationStatus.Requested,
            Notes = request.Notes?.Trim(),
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.Set<Reservation>().Add(reservation);
        _db.PublishOutboxEvent(tenantId, "Reservation.Requested", new
        {
            ReservationId = reservation.Id,
            request.VenueId,
            request.ReservationTime,
            request.PartySize,
            request.DiningTableId
        });
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new ReservationOperationResult(true, null, reservation.Id);
    }

    public async Task<List<AvailableDiningTable>> GetAvailableDiningTablesAsync(
        Guid venueId, int partySize, DateTimeOffset reservationTime, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            throw new InvalidOperationException("No tenant resolved for this request.");
        if (partySize is < 1 or > 20 || reservationTime <= DateTimeOffset.UtcNow)
            throw new ArgumentException("Choose a future time and a party size between 1 and 20.");

        var venueSettings = await _db.Venues.AsNoTracking()
            .Where(venue => venue.Id == venueId && venue.TenantId == tenantId)
            .Select(venue => (int?)venue.ReservationDurationMinutes)
            .FirstOrDefaultAsync(ct);
        if (venueSettings is null)
            return [];

        var reservationDurationMinutes = venueSettings.Value;
        var slotEnd = reservationTime.AddMinutes(reservationDurationMinutes);
        var bookedTableIds = await _db.Set<Reservation>().AsNoTracking()
            .Where(reservation => reservation.TenantId == tenantId &&
                reservation.VenueId == venueId &&
                reservation.DiningTableId != null &&
                (reservation.Status == ReservationStatus.PaymentPending && reservation.PaymentHoldExpiresAt > DateTimeOffset.UtcNow
                    || reservation.Status == ReservationStatus.Requested
                    || reservation.Status == ReservationStatus.Confirmed
                    || reservation.Status == ReservationStatus.Seated) &&
                reservation.ReservationTime < slotEnd &&
                reservation.ReservationTime.AddMinutes(reservationDurationMinutes) > reservationTime)
            .Select(reservation => reservation.DiningTableId!.Value)
            .Distinct()
            .ToListAsync(ct);

        return await _db.Set<DiningTable>().AsNoTracking()
            .Where(table => table.TenantId == tenantId &&
                table.VenueId == venueId &&
                table.IsActive &&
                table.Status == TableStatus.Available &&
                table.SeatCapacity >= partySize &&
                !bookedTableIds.Contains(table.Id))
            .OrderBy(table => table.SeatCapacity)
            .ThenBy(table => table.Label)
            .Select(table => new AvailableDiningTable(table.Id, table.Label, table.SeatCapacity))
            .ToListAsync(ct);
    }

    public async Task<List<StorefrontReservationSummary>> ListForCustomerAsync(
        Guid customerAccountId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            throw new InvalidOperationException("No tenant resolved for this request.");

        var reservations = await _db.Set<Reservation>().AsNoTracking()
            .Where(reservation => reservation.TenantId == tenantId
                && reservation.CustomerAccountId == customerAccountId)
            .OrderByDescending(reservation => reservation.ReservationTime)
            .Select(reservation => new
            {
                reservation.Id,
                reservation.VenueId,
                VenueName = reservation.Venue!.Name,
                reservation.PartySize,
                reservation.ReservationTime,
                reservation.Status,
                reservation.Notes,
                reservation.CreatedAt,
                DiningTableLabel = reservation.DiningTable == null ? null : reservation.DiningTable.Label
            })
            .ToListAsync(ct);

        return reservations.Select(reservation => new StorefrontReservationSummary(
            reservation.Id, reservation.VenueId, reservation.VenueName, reservation.PartySize,
            reservation.ReservationTime, reservation.Status.ToString(), reservation.Notes,
            reservation.CreatedAt, reservation.DiningTableLabel)).ToList();
    }

    public async Task<ReservationOperationResult> CancelForCustomerAsync(
        Guid customerAccountId, Guid reservationId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new ReservationOperationResult(false, "No tenant resolved for this request.");

        var reservation = await _db.Set<Reservation>().FirstOrDefaultAsync(
            item => item.Id == reservationId && item.TenantId == tenantId
                && item.CustomerAccountId == customerAccountId, ct);
        if (reservation is null)
            return new ReservationOperationResult(false, "Reservation not found.");
        if (reservation.Status is not (ReservationStatus.PaymentPending or ReservationStatus.Requested or ReservationStatus.Confirmed))
            return new ReservationOperationResult(false, "This reservation can no longer be cancelled online.");

        reservation.Status = ReservationStatus.Cancelled;
        reservation.CancelledAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        var refundWarning = await _bookingPayments.MarkTableReservationCancelledForManualRefundAsync(reservation.Id, ct);
        return new ReservationOperationResult(true, refundWarning, reservation.Id);
    }

    public async Task<ReservationOperationResult> ConfirmAsync(Guid reservationId, CancellationToken ct) =>
        await TransitionAsync(reservationId, ReservationStatus.Confirmed, ct);

    public async Task<ReservationOperationResult> MarkNoShowAsync(Guid reservationId, CancellationToken ct) =>
        await TransitionAsync(reservationId, ReservationStatus.NoShow, ct);

    public async Task<ReservationOperationResult> CancelAsync(Guid reservationId, CancellationToken ct)
    {
        var result = await TransitionAsync(reservationId, ReservationStatus.Cancelled, ct);
        if (!result.Success || result.ReservationId is not Guid id)
            return result;
        var refundWarning = await _bookingPayments.MarkTableReservationCancelledForManualRefundAsync(id, ct);
        return result with { Error = refundWarning };
    }

    /// <summary>
    /// The one transition that also touches dining_tables — assigns
    /// the table and marks it Occupied, same as OrderService does for
    /// dine-in orders. Rejects if the table isn't actually Available
    /// (a walk-in or another reservation may have already claimed it).
    /// </summary>
    public async Task<ReservationOperationResult> SeatAsync(Guid reservationId, Guid diningTableId, CancellationToken ct)
    {
        var reservation = await _db.Set<Reservation>().FirstOrDefaultAsync(r => r.Id == reservationId, ct);
        if (reservation is null)
            return new ReservationOperationResult(false, "Reservation not found.");

        if (!ValidTransitions.TryGetValue(reservation.Status, out var allowed) || !allowed.Contains(ReservationStatus.Seated))
            return new ReservationOperationResult(false, $"Cannot seat a reservation in status {reservation.Status}.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var table = await _db.Set<DiningTable>()
            .FromSqlInterpolated($"SELECT * FROM dining_tables WHERE id = {diningTableId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (table is null || table.VenueId != reservation.VenueId || table.Status != TableStatus.Available)
            return new ReservationOperationResult(false, "Table is not available.");

        var venueSettings = await _db.Venues.AsNoTracking()
            .Where(venue => venue.Id == reservation.VenueId && venue.TenantId == reservation.TenantId)
            .Select(venue => (int?)venue.ReservationDurationMinutes)
            .FirstOrDefaultAsync(ct);
        if (venueSettings is null)
            return new ReservationOperationResult(false, "Reservation venue was not found.");

        var reservationEnd = reservation.ReservationTime.AddMinutes(venueSettings.Value);
        var conflictsWithTableHold = await _db.Set<Reservation>().AnyAsync(item =>
            item.Id != reservation.Id &&
            item.TenantId == reservation.TenantId &&
            item.DiningTableId == diningTableId &&
            item.Status != ReservationStatus.Cancelled &&
            item.Status != ReservationStatus.NoShow &&
            item.Status != ReservationStatus.Completed &&
            item.ReservationTime < reservationEnd &&
            item.ReservationTime.AddMinutes(venueSettings.Value) > reservation.ReservationTime, ct);
        if (conflictsWithTableHold)
            return new ReservationOperationResult(false, "Table is held for another reservation during this time.");

        table.Status = TableStatus.Occupied;
        reservation.Status = ReservationStatus.Seated;
        reservation.DiningTableId = diningTableId;
        reservation.SeatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new ReservationOperationResult(true, null, reservation.Id);
    }

    /// <summary>
    /// Frees the table (back to Available) — the counterpart to
    /// SeatAsync. Distinct from cancellation: this is "the party
    /// finished and left," not "the reservation never happened."
    /// </summary>
    public async Task<ReservationOperationResult> CompleteAsync(Guid reservationId, CancellationToken ct)
    {
        var reservation = await _db.Set<Reservation>().FirstOrDefaultAsync(r => r.Id == reservationId, ct);
        if (reservation is null)
            return new ReservationOperationResult(false, "Reservation not found.");

        if (reservation.Status != ReservationStatus.Seated)
            return new ReservationOperationResult(false, "Only a seated reservation can be completed.");

        reservation.Status = ReservationStatus.Completed;
        reservation.CompletedAt = DateTimeOffset.UtcNow;

        if (reservation.DiningTableId is not null)
        {
            await _db.Set<DiningTable>()
                .Where(t => t.Id == reservation.DiningTableId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TableStatus.Available), ct);
        }

        await _db.SaveChangesAsync(ct);
        var financeWarning = await _bookingPayments.SettleCompletedTableReservationAsync(reservation.Id, ct);
        return new ReservationOperationResult(true, financeWarning, reservation.Id);
    }

    private async Task<ReservationOperationResult> TransitionAsync(Guid reservationId, ReservationStatus newStatus, CancellationToken ct)
    {
        var reservation = await _db.Set<Reservation>().FirstOrDefaultAsync(r => r.Id == reservationId, ct);
        if (reservation is null)
            return new ReservationOperationResult(false, "Reservation not found.");

        if (!ValidTransitions.TryGetValue(reservation.Status, out var allowed) || !allowed.Contains(newStatus))
            return new ReservationOperationResult(false, $"Cannot transition from {reservation.Status} to {newStatus}.");

        reservation.Status = newStatus;
        if (newStatus == ReservationStatus.Cancelled)
            reservation.CancelledAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);
        return new ReservationOperationResult(true, null, reservation.Id);
    }

    /// <summary>
    /// CAPACITY-BASED, not table-slot-based — matches this class's own
    /// doc comment above on why reservations don't hard-lock a
    /// specific table until check-in: checking "is table 4 free at
    /// 7:15" would be answering a question this system deliberately
    /// doesn't try to guarantee. Instead: total venue seating capacity
    /// (sum of active DiningTable.SeatCapacity) minus every
    /// still-active reservation's PartySize whose assumed occupancy
    /// window overlaps each candidate slot. Venue settings provide the
    /// default duration and slot interval; a positive duration supplied
    /// by an internal caller can still override the venue default.
    /// </summary>
    public async Task<List<AvailabilitySlot>> GetAvailabilityAsync(
        Guid venueId, DateOnly date, int partySize, TimeOnly windowStart, TimeOnly windowEnd, int durationMinutes,
        CancellationToken ct, int? availabilityIntervalMinutes = null)
    {
        var venueSettings = await _db.Venues.AsNoTracking()
            .Where(venue => venue.Id == venueId)
            .Select(venue => new
            {
                venue.ReservationDurationMinutes,
                venue.ReservationAvailabilityIntervalMinutes
            })
            .FirstOrDefaultAsync(ct);
        var availabilitySettings = ResolveAvailabilitySettings(
            venueSettings?.ReservationDurationMinutes,
            availabilityIntervalMinutes ?? venueSettings?.ReservationAvailabilityIntervalMinutes,
            durationMinutes > 0 ? durationMinutes : null);
        durationMinutes = availabilitySettings.DurationMinutes;
        var slotInterval = availabilitySettings.IntervalMinutes;

        var totalCapacity = await _db.Set<DiningTable>().AsNoTracking()
            .Where(t => t.VenueId == venueId && t.IsActive)
            .SumAsync(t => (int?)t.SeatCapacity, ct) ?? 0;

        // Widen the reservation window by durationMinutes on both
        // sides of the requested day so a reservation that started
        // late the prior evening (or runs into the following day) is
        // still counted against slots near midnight — a straight
        // same-calendar-day filter would miss those.
        var dayStart = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddMinutes(-durationMinutes);
        var dayEnd = new DateTimeOffset(date.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero).AddMinutes(durationMinutes);

        var activeReservations = await _db.Set<Reservation>().AsNoTracking()
            .Where(r => r.VenueId == venueId)
            .Where(r => r.Status == ReservationStatus.Requested || r.Status == ReservationStatus.Confirmed
                || r.Status == ReservationStatus.Seated
                || r.Status == ReservationStatus.PaymentPending && r.PaymentHoldExpiresAt > DateTimeOffset.UtcNow)
            .Where(r => r.ReservationTime >= dayStart && r.ReservationTime <= dayEnd)
            .Select(r => new { r.ReservationTime, r.PartySize })
            .ToListAsync(ct);

        var slots = new List<AvailabilitySlot>();
        for (var time = windowStart; time <= windowEnd; time = time.Add(TimeSpan.FromMinutes(slotInterval)))
        {
            var slotStart = new DateTimeOffset(date.ToDateTime(time), TimeSpan.Zero);
            var slotEnd = slotStart.AddMinutes(durationMinutes);

            var committed = activeReservations
                .Where(r => r.ReservationTime < slotEnd && r.ReservationTime.AddMinutes(durationMinutes) > slotStart)
                .Sum(r => r.PartySize);

            var remaining = totalCapacity - committed;
            slots.Add(new AvailabilitySlot(slotStart, remaining, remaining >= partySize));

            if (time.Add(TimeSpan.FromMinutes(slotInterval)) < time)
                break; // TimeOnly wraps past midnight — stop rather than looping forever
        }

        return slots;
    }
}

public record AvailabilitySlot(DateTimeOffset SlotTime, int RemainingCapacity, bool FitsRequestedParty);
