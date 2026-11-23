using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HospitalitySaaS.Application.Hotel;

public sealed record CreateHotelGuestRequest(
    Guid IdempotencyKey,
    string FirstName,
    string LastName,
    string? Email,
    string? Phone,
    string? IdentityDocumentType,
    string? IdentityDocumentLast4,
    string? Nationality);

public sealed record CreateRoomTypeRequest(
    Guid IdempotencyKey,
    Guid VenueId,
    string Name,
    decimal BaseRate,
    int Capacity);

public sealed record CreateHotelRoomRequest(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid RoomTypeId,
    string RoomNumber,
    string? Floor,
    string InitialStatus);

public sealed record CreateHotelReservationRequest(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid GuestId,
    Guid RoomId,
    DateOnly CheckIn,
    DateOnly CheckOut,
    int Adults,
    int Children);

public sealed record CreateHousekeepingTaskRequest(
    Guid IdempotencyKey,
    Guid RoomId,
    string Priority,
    DateTimeOffset? DueAt);

public sealed record HotelPmsOperationResult(
    bool Success,
    string? Error,
    Guid? EntityId = null,
    bool AlreadyApplied = false,
    bool NotFound = false,
    bool Invalid = false);

public sealed record HotelRoomAvailability(
    Guid RoomId,
    string RoomNumber,
    string RoomTypeName,
    decimal NightlyRate,
    string CurrencyCode,
    int Capacity);

public sealed class HotelPmsService
{
    private static readonly string[] NewRoomStatuses = ["VacantClean", "VacantDirty", "OutOfService"];
    private static readonly string[] HousekeepingStatuses = ["Pending", "InProgress", "Clean", "Inspected", "OutOfService"];

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public HotelPmsService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<HotelPmsOperationResult> CreateGuestAsync(
        CreateHotelGuestRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (!IsValidIdempotencyKey(request.IdempotencyKey) ||
            string.IsNullOrWhiteSpace(request.FirstName) ||
            request.FirstName.Trim().Length > 100 ||
            string.IsNullOrWhiteSpace(request.LastName) ||
            request.LastName.Trim().Length > 100 ||
            request.Email?.Length > 254 ||
            request.Phone?.Length > 40 ||
            request.IdentityDocumentType?.Length > 50 ||
            request.Nationality?.Length > 100 ||
            request.IdentityDocumentLast4 is not null &&
            (request.IdentityDocumentLast4.Length != 4 ||
             request.IdentityDocumentLast4.Any(character => !char.IsAsciiDigit(character))))
            return Invalid("Guest details or idempotency key are invalid.");

        var firstName = request.FirstName.Trim();
        var lastName = request.LastName.Trim();
        var email = NormalizeOptional(request.Email)?.ToLowerInvariant();
        var phone = NormalizeOptional(request.Phone);
        var documentType = NormalizeOptional(request.IdentityDocumentType);
        var nationality = NormalizeOptional(request.Nationality);
        var hash = HashText(JsonSerializer.Serialize(new
        {
            firstName,
            lastName,
            email,
            phone,
            documentType,
            request.IdentityDocumentLast4,
            nationality
        }));

        var existing = await _db.HotelGuests.AsNoTracking()
            .FirstOrDefaultAsync(guest => guest.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == hash
                ? Success(existing.Id, alreadyApplied: true)
                : Conflict("This idempotency key was already used with different guest details.");

        var guest = new HotelGuest
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FirstName = firstName,
            LastName = lastName,
            Email = email,
            Phone = phone,
            IdentityDocumentType = documentType,
            IdentityDocumentLast4 = request.IdentityDocumentLast4,
            Nationality = nationality,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash
        };
        _db.HotelGuests.Add(guest);
        try
        {
            await _db.SaveChangesAsync(ct);
            return Success(guest.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            _db.Entry(guest).State = EntityState.Detached;
            return await ResolveGuestDuplicateAsync(request.IdempotencyKey, hash, ct);
        }
    }

    public async Task<HotelPmsOperationResult> CreateRoomTypeAsync(
        CreateRoomTypeRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (!IsValidIdempotencyKey(request.IdempotencyKey) ||
            string.IsNullOrWhiteSpace(request.Name) ||
            request.Name.Trim().Length > 120 ||
            request.Capacity is < 1 or > 100 ||
            request.BaseRate < 0 ||
            request.BaseRate > 9_999_999_999.99m ||
            decimal.Round(request.BaseRate, 2) != request.BaseRate)
            return Invalid("Room type name, capacity, rate, or idempotency key is invalid.");
        if (!await VenueExistsAsync(request.VenueId, ct))
            return Failure("Venue not found in this tenant.", notFound: true);

        var settings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return Failure("Finance settings were not initialized for this tenant.");
        var name = request.Name.Trim();
        var hash = HashText(JsonSerializer.Serialize(new
        {
            request.VenueId,
            Name = name,
            request.BaseRate,
            request.Capacity,
            CurrencyCode = settings.BaseCurrencyCode
        }));
        var existing = await _db.RoomTypes.AsNoTracking()
            .FirstOrDefaultAsync(type => type.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == hash
                ? Success(existing.Id, alreadyApplied: true)
                : Conflict("This idempotency key was already used with different room type details.");
        if (await _db.RoomTypes.AnyAsync(type =>
                type.VenueId == request.VenueId && type.Name.ToLower() == name.ToLower(), ct))
            return Conflict("A room type with this name already exists at the venue.");

        var roomType = new RoomType
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            Name = name,
            BaseRate = request.BaseRate,
            CurrencyCode = settings.BaseCurrencyCode,
            Capacity = request.Capacity,
            IsActive = true,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash
        };
        _db.RoomTypes.Add(roomType);
        try
        {
            await _db.SaveChangesAsync(ct);
            return Success(roomType.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            _db.Entry(roomType).State = EntityState.Detached;
            return await ResolveRoomTypeDuplicateAsync(request.IdempotencyKey, hash, ct);
        }
    }

    public async Task<HotelPmsOperationResult> CreateRoomAsync(
        CreateHotelRoomRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (!IsValidIdempotencyKey(request.IdempotencyKey) ||
            string.IsNullOrWhiteSpace(request.RoomNumber) ||
            request.RoomNumber.Trim().Length > 40 ||
            request.Floor?.Length > 40 ||
            !NewRoomStatuses.Contains(request.InitialStatus, StringComparer.Ordinal))
            return Invalid("Room details, initial status, or idempotency key are invalid.");
        if (!await VenueExistsAsync(request.VenueId, ct))
            return Failure("Venue not found in this tenant.", notFound: true);

        var roomType = await _db.RoomTypes.AsNoTracking()
            .FirstOrDefaultAsync(type =>
                type.Id == request.RoomTypeId &&
                type.VenueId == request.VenueId &&
                type.IsActive, ct);
        if (roomType is null)
            return Failure("Active room type not found at this venue.", notFound: true);

        var roomNumber = request.RoomNumber.Trim();
        var hash = HashText(JsonSerializer.Serialize(new
        {
            request.VenueId,
            request.RoomTypeId,
            RoomNumber = roomNumber,
            Floor = NormalizeOptional(request.Floor),
            request.InitialStatus
        }));
        var existing = await _db.HotelRooms.AsNoTracking()
            .FirstOrDefaultAsync(room => room.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == hash
                ? Success(existing.Id, alreadyApplied: true)
                : Conflict("This idempotency key was already used with different room details.");
        if (await _db.HotelRooms.AnyAsync(room =>
                room.VenueId == request.VenueId &&
                room.RoomNumber.ToLower() == roomNumber.ToLower(), ct))
            return Conflict("A room with this number already exists at the venue.");

        var room = new HotelRoom
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            RoomTypeId = request.RoomTypeId,
            RoomNumber = roomNumber,
            Floor = NormalizeOptional(request.Floor),
            Status = request.InitialStatus,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash
        };
        _db.HotelRooms.Add(room);
        try
        {
            await _db.SaveChangesAsync(ct);
            return Success(room.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            _db.Entry(room).State = EntityState.Detached;
            return await ResolveRoomDuplicateAsync(request.IdempotencyKey, hash, ct);
        }
    }

    public async Task<List<HotelRoomAvailability>> GetAvailabilityAsync(
        Guid venueId,
        Guid? roomTypeId,
        DateOnly checkIn,
        DateOnly checkOut,
        int adults,
        int children,
        CancellationToken ct)
    {
        if (checkOut <= checkIn || adults < 1 || children < 0)
            throw new ArgumentException("Stay dates and guest counts are invalid.");
        if (!await VenueExistsAsync(venueId, ct))
            throw new KeyNotFoundException("Venue not found in this tenant.");

        var rooms = await (
                from room in _db.HotelRooms.AsNoTracking()
                join type in _db.RoomTypes.AsNoTracking() on room.RoomTypeId equals type.Id
                where room.VenueId == venueId &&
                      room.Status != "OutOfService" &&
                      room.Status != "Reserved" &&
                      type.IsActive &&
                      type.Capacity >= adults + children &&
                      (roomTypeId == null || type.Id == roomTypeId)
                orderby type.Name, room.RoomNumber
                select new
                {
                    room.Id,
                    room.RoomNumber,
                    type.Name,
                    type.BaseRate,
                    type.CurrencyCode,
                    type.Capacity
                })
            .ToListAsync(ct);
        if (rooms.Count == 0)
            return [];

        var roomIds = rooms.Select(room => room.Id).ToList();
        var bookedRoomIds = await _db.HotelReservations.AsNoTracking()
            .Where(reservation =>
                reservation.RoomId != null &&
                roomIds.Contains(reservation.RoomId.Value) &&
                (reservation.Status == "Reserved" || reservation.Status == "CheckedIn") &&
                reservation.CheckIn < checkOut &&
                reservation.CheckOut > checkIn)
            .Select(reservation => reservation.RoomId!.Value)
            .Distinct()
            .ToListAsync(ct);
        var booked = bookedRoomIds.ToHashSet();
        return rooms
            .Where(room => !booked.Contains(room.Id))
            .Select(room => new HotelRoomAvailability(
                room.Id, room.RoomNumber, room.Name, room.BaseRate, room.CurrencyCode, room.Capacity))
            .ToList();
    }

    public async Task<HotelPmsOperationResult> CreateReservationAsync(
        CreateHotelReservationRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        if (!IsValidIdempotencyKey(request.IdempotencyKey) ||
            request.VenueId == Guid.Empty ||
            request.GuestId == Guid.Empty ||
            request.RoomId == Guid.Empty ||
            request.CheckOut <= request.CheckIn ||
            request.Adults < 1 ||
            request.Children < 0)
            return Invalid("Reservation details or idempotency key are invalid.");

        var hash = HashText(JsonSerializer.Serialize(new
        {
            request.VenueId,
            request.GuestId,
            request.RoomId,
            request.CheckIn,
            request.CheckOut,
            request.Adults,
            request.Children
        }));
        var existing = await _db.HotelReservations.AsNoTracking()
            .FirstOrDefaultAsync(reservation => reservation.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == hash
                ? Success(existing.Id, alreadyApplied: true)
                : Conflict("This idempotency key was already used with different reservation details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var room = await _db.HotelRooms
            .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {request.RoomId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (room is null)
            return Failure("Room not found in this tenant.", notFound: true);
        var concurrentDuplicate = await _db.HotelReservations.AsNoTracking()
            .FirstOrDefaultAsync(reservation => reservation.IdempotencyKey == request.IdempotencyKey, ct);
        if (concurrentDuplicate is not null)
            return concurrentDuplicate.RequestHash == hash
                ? Success(concurrentDuplicate.Id, alreadyApplied: true)
                : Conflict("This idempotency key was already used with different reservation details.");
        if (room.VenueId != request.VenueId || room.Status is "OutOfService" or "Reserved")
            return Conflict("Room is not bookable for this venue.");
        var roomType = await _db.RoomTypes.AsNoTracking()
            .FirstOrDefaultAsync(type => type.Id == room.RoomTypeId && type.IsActive, ct);
        if (roomType is null)
            return Conflict("Room type is not active.");
        if (request.Adults + request.Children > roomType.Capacity)
            return Invalid("Guest count exceeds this room type's capacity.");
        if (!await _db.HotelGuests.AnyAsync(guest => guest.Id == request.GuestId, ct))
            return Failure("Guest not found in this tenant.", notFound: true);
        var financeSettings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (financeSettings is null)
            return Failure("Finance settings were not initialized for this tenant.");
        if (roomType.CurrencyCode != financeSettings.BaseCurrencyCode)
            return Conflict("Room type rate currency must match the tenant's configured base currency.");
        var overlapping = await _db.HotelReservations.AnyAsync(reservation =>
            reservation.RoomId == room.Id &&
            (reservation.Status == "Reserved" || reservation.Status == "CheckedIn") &&
            reservation.CheckIn < request.CheckOut &&
            reservation.CheckOut > request.CheckIn, ct);
        if (overlapping)
            return Conflict("Room is already reserved for part of these stay dates.");

        var now = DateTimeOffset.UtcNow;
        var reservation = new HotelReservation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            GuestId = request.GuestId,
            RoomId = room.Id,
            Status = "Reserved",
            CheckIn = request.CheckIn,
            CheckOut = request.CheckOut,
            Adults = request.Adults,
            Children = request.Children,
            CurrencyCode = roomType.CurrencyCode,
            RoomRate = roomType.BaseRate,
            Balance = 0,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash,
            CreatedAt = now,
            UpdatedAt = now
        };
        var folio = new GuestFolio
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ReservationId = reservation.Id,
            CurrencyCode = reservation.CurrencyCode,
            Balance = 0,
            Status = "Open"
        };
        _db.HotelReservations.Add(reservation);
        _db.GuestFolios.Add(folio);
        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(reservation.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception) || IsExclusionViolation(exception))
        {
            await transaction.RollbackAsync(ct);
            _db.Entry(reservation).State = EntityState.Detached;
            _db.Entry(folio).State = EntityState.Detached;
            var duplicate = await ResolveReservationDuplicateAsync(request.IdempotencyKey, hash, ct);
            return duplicate ?? Conflict("Room availability changed while creating the reservation. Refresh availability and retry.");
        }
    }

    public async Task<HotelPmsOperationResult> CheckInAsync(Guid reservationId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var reservation = await _db.HotelReservations
            .FromSqlInterpolated($"SELECT * FROM hotel_reservations WHERE id = {reservationId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (reservation is null)
            return Failure("Reservation not found.", notFound: true);
        if (reservation.Status == "CheckedIn")
            return Success(reservation.Id, alreadyApplied: true);
        if (reservation.Status != "Reserved" || reservation.RoomId is not Guid roomId)
            return Conflict("Only a reserved room reservation can be checked in.");

        var room = await _db.HotelRooms
            .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {roomId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (room is null)
            return Conflict("Reservation room is no longer available.");
        if (room.Status != "VacantClean")
            return Conflict("Room must be vacant and clean before guest check-in.");
        if (await _db.HousekeepingTasks.AnyAsync(task =>
                task.RoomId == room.Id &&
                (task.Status == "Pending" || task.Status == "InProgress"), ct))
            return Conflict("Complete or cancel the active housekeeping task before guest check-in.");
        var overlapping = await _db.HotelReservations.AnyAsync(item =>
            item.Id != reservation.Id &&
            item.RoomId == room.Id &&
            (item.Status == "Reserved" || item.Status == "CheckedIn") &&
            item.CheckIn < reservation.CheckOut &&
            item.CheckOut > reservation.CheckIn, ct);
        if (overlapping)
            return Conflict("Another active reservation overlaps this stay.");
        if (!await _db.GuestFolios.AnyAsync(folio =>
                folio.ReservationId == reservation.Id && folio.Status == "Open", ct))
            return Conflict("Reservation has no open guest folio.");

        var now = DateTimeOffset.UtcNow;
        reservation.Status = "CheckedIn";
        reservation.CheckedInAt = now;
        reservation.UpdatedAt = now;
        room.Status = "Occupied";
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(reservation.Id);
    }

    public async Task<HotelPmsOperationResult> CheckOutAsync(Guid reservationId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var reservation = await _db.HotelReservations
            .FromSqlInterpolated($"SELECT * FROM hotel_reservations WHERE id = {reservationId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (reservation is null)
            return Failure("Reservation not found.", notFound: true);
        if (reservation.Status == "CheckedOut")
            return Success(reservation.Id, alreadyApplied: true);
        if (reservation.Status != "CheckedIn" || reservation.RoomId is not Guid roomId)
            return Conflict("Only a checked-in reservation can be checked out.");

        var room = await _db.HotelRooms
            .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {roomId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (room is null || room.Status != "Occupied")
            return Conflict("Reservation room is not in the occupied state.");
        if (await _db.HousekeepingTasks.AnyAsync(task =>
                task.RoomId == room.Id &&
                (task.Status == "Pending" || task.Status == "InProgress"), ct))
            return Conflict("Room already has an active housekeeping task; resolve it before checking out.");
        var now = DateTimeOffset.UtcNow;
        reservation.Status = "CheckedOut";
        reservation.CheckedOutAt = now;
        reservation.UpdatedAt = now;
        room.Status = "VacantDirty";
        _db.HousekeepingTasks.Add(new HousekeepingTask
        {
            Id = Guid.NewGuid(),
            TenantId = reservation.TenantId,
            VenueId = reservation.VenueId,
            RoomId = room.Id,
            Status = "Pending",
            Priority = "Normal",
            SourceReservationId = reservation.Id,
            DueAt = now,
            CompletedAt = null
        });
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(reservation.Id);
    }

    public Task<HotelPmsOperationResult> CancelAsync(Guid reservationId, CancellationToken ct) =>
        TransitionReservationAsync(reservationId, "Cancelled", ct);

    public Task<HotelPmsOperationResult> MarkNoShowAsync(Guid reservationId, CancellationToken ct) =>
        TransitionReservationAsync(reservationId, "NoShow", ct);

    public async Task<HotelPmsOperationResult> CreateHousekeepingTaskAsync(
        CreateHousekeepingTaskRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Failure("No tenant resolved for this request.");
        var priority = request.Priority?.Trim();
        if (!IsValidIdempotencyKey(request.IdempotencyKey) ||
            request.RoomId == Guid.Empty ||
            priority is null ||
            !new[] { "Low", "Normal", "High" }.Contains(priority, StringComparer.Ordinal))
            return Invalid("Room, priority, or idempotency key is invalid.");

        var hash = HashText(JsonSerializer.Serialize(new
        {
            request.RoomId,
            Priority = priority,
            request.DueAt
        }));
        var existing = await _db.HousekeepingTasks.AsNoTracking()
            .FirstOrDefaultAsync(task => task.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == hash
                ? Success(existing.Id, alreadyApplied: true)
                : Conflict("This idempotency key was already used with different housekeeping details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var room = await _db.HotelRooms
            .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {request.RoomId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (room is null)
            return Failure("Room not found in this tenant.", notFound: true);
        var concurrentDuplicate = await _db.HousekeepingTasks.AsNoTracking()
            .FirstOrDefaultAsync(task => task.IdempotencyKey == request.IdempotencyKey, ct);
        if (concurrentDuplicate is not null)
            return concurrentDuplicate.RequestHash == hash
                ? Success(concurrentDuplicate.Id, alreadyApplied: true)
                : Conflict("This idempotency key was already used with different housekeeping details.");
        if (room.Status is "Occupied" or "Reserved" or "OutOfService")
            return Conflict("Housekeeping tasks cannot be opened for an occupied or out-of-service room.");
        if (await _db.HotelReservations.AnyAsync(reservation =>
                reservation.RoomId == room.Id && reservation.Status == "CheckedIn", ct))
            return Conflict("Housekeeping tasks cannot be opened while a guest is checked in.");
        if (await _db.HousekeepingTasks.AnyAsync(task =>
                task.RoomId == room.Id && (task.Status == "Pending" || task.Status == "InProgress"), ct))
            return Conflict("Room already has an active housekeeping task.");

        var task = new HousekeepingTask
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = room.VenueId,
            RoomId = room.Id,
            Status = "Pending",
            Priority = priority,
            DueAt = request.DueAt,
            IdempotencyKey = request.IdempotencyKey,
            RequestHash = hash
        };
        _db.HousekeepingTasks.Add(task);
        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(task.Id);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(ct);
            _db.Entry(task).State = EntityState.Detached;
            var duplicate = await _db.HousekeepingTasks.AsNoTracking()
                .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
            if (duplicate is not null)
                return duplicate.RequestHash == hash
                    ? Success(duplicate.Id, alreadyApplied: true)
                    : Conflict("This idempotency key was already used with different housekeeping details.");
            return Conflict("Room already has an active housekeeping task.");
        }
    }

    public async Task<HotelPmsOperationResult> ChangeHousekeepingStatusAsync(
        Guid taskId,
        string targetStatus,
        CancellationToken ct)
    {
        if (!HousekeepingStatuses.Contains(targetStatus, StringComparer.Ordinal))
            return Invalid("Housekeeping status is invalid.");
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var task = await _db.HousekeepingTasks
            .FromSqlInterpolated($"SELECT * FROM housekeeping_tasks WHERE id = {taskId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (task is null)
            return Failure("Housekeeping task not found.", notFound: true);
        if (task.Status == targetStatus)
            return Success(task.Id, alreadyApplied: true);
        if (!CanTransitionHousekeeping(task.Status, targetStatus))
            return Conflict($"Cannot transition a housekeeping task from {task.Status} to {targetStatus}.");

        var room = await _db.HotelRooms
            .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {task.RoomId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (room is null)
            return Conflict("Housekeeping room no longer exists.");
        if (room.Status == "Occupied")
            return Conflict("An occupied room cannot be cleaned or marked out of service.");
        if (targetStatus == "OutOfService" &&
            await _db.HotelReservations.AnyAsync(reservation =>
                reservation.RoomId == room.Id &&
                (reservation.Status == "Reserved" || reservation.Status == "CheckedIn"), ct))
            return Conflict("Cancel or relocate active reservations before taking this room out of service.");

        var now = DateTimeOffset.UtcNow;
        task.Status = targetStatus;
        if (targetStatus == "InProgress")
            task.StartedAt ??= now;
        if (targetStatus is "Clean" or "Inspected" or "OutOfService")
            task.CompletedAt ??= now;
        if (targetStatus is "Clean" or "Inspected")
            room.Status = "VacantClean";
        else if (targetStatus == "OutOfService")
            room.Status = "OutOfService";
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(task.Id);
    }

    public async Task<HotelPmsOperationResult> ChangeRoomStatusAsync(
        Guid roomId,
        string targetStatus,
        CancellationToken ct)
    {
        if (!NewRoomStatuses.Contains(targetStatus, StringComparer.Ordinal))
            return Invalid("Room status must be VacantClean, VacantDirty, or OutOfService.");
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var room = await _db.HotelRooms
            .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {roomId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (room is null)
            return Failure("Room not found in this tenant.", notFound: true);
        if (room.Status == targetStatus)
            return Success(room.Id, alreadyApplied: true);
        if (room.Status == "Occupied" ||
            await _db.HotelReservations.AnyAsync(reservation =>
                reservation.RoomId == room.Id && reservation.Status == "CheckedIn", ct))
            return Conflict("Room status cannot be changed while a guest is checked in.");
        if (await _db.HousekeepingTasks.AnyAsync(task =>
                task.RoomId == room.Id &&
                (task.Status == "Pending" || task.Status == "InProgress"), ct))
            return Conflict("Resolve active housekeeping tasks before changing the room status.");
        if (targetStatus == "OutOfService" &&
            await _db.HotelReservations.AnyAsync(reservation =>
                reservation.RoomId == room.Id && reservation.Status == "Reserved", ct))
            return Conflict("Cancel or relocate existing reservations before taking this room out of service.");
        room.Status = targetStatus;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(room.Id);
    }

    private async Task<HotelPmsOperationResult> TransitionReservationAsync(
        Guid reservationId,
        string targetStatus,
        CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var reservation = await _db.HotelReservations
            .FromSqlInterpolated($"SELECT * FROM hotel_reservations WHERE id = {reservationId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (reservation is null)
            return Failure("Reservation not found.", notFound: true);
        if (reservation.Status == targetStatus)
            return Success(reservation.Id, alreadyApplied: true);
        if (reservation.Status != "Reserved")
            return Conflict($"Cannot mark a reservation in status {reservation.Status} as {targetStatus}.");
        var now = DateTimeOffset.UtcNow;
        reservation.Status = targetStatus;
        reservation.UpdatedAt = now;
        if (targetStatus == "Cancelled")
            reservation.CancelledAt = now;
        else
            reservation.NoShowAt = now;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(reservation.Id);
    }

    private async Task<bool> VenueExistsAsync(Guid venueId, CancellationToken ct) =>
        _tenantContext.TenantId is not null &&
        await _db.Venues.AnyAsync(venue => venue.Id == venueId, ct);

    private async Task<HotelPmsOperationResult> ResolveGuestDuplicateAsync(
        Guid idempotencyKey,
        string hash,
        CancellationToken ct)
    {
        var existing = await _db.HotelGuests.AsNoTracking()
            .FirstOrDefaultAsync(guest => guest.IdempotencyKey == idempotencyKey, ct);
        if (existing is null)
            return Conflict("Guest could not be created because a duplicate constraint was violated.");
        return existing.RequestHash == hash
            ? Success(existing.Id, alreadyApplied: true)
            : Conflict("This idempotency key was already used with different guest details.");
    }

    private async Task<HotelPmsOperationResult> ResolveRoomTypeDuplicateAsync(
        Guid idempotencyKey,
        string hash,
        CancellationToken ct)
    {
        var existing = await _db.RoomTypes.AsNoTracking()
            .FirstOrDefaultAsync(type => type.IdempotencyKey == idempotencyKey, ct);
        if (existing is null)
            return Conflict("Room type could not be created because its name is already in use.");
        return existing.RequestHash == hash
            ? Success(existing.Id, alreadyApplied: true)
            : Conflict("This idempotency key was already used with different room type details.");
    }

    private async Task<HotelPmsOperationResult> ResolveRoomDuplicateAsync(
        Guid idempotencyKey,
        string hash,
        CancellationToken ct)
    {
        var existing = await _db.HotelRooms.AsNoTracking()
            .FirstOrDefaultAsync(room => room.IdempotencyKey == idempotencyKey, ct);
        if (existing is null)
            return Conflict("Room could not be created because its number is already in use.");
        return existing.RequestHash == hash
            ? Success(existing.Id, alreadyApplied: true)
            : Conflict("This idempotency key was already used with different room details.");
    }

    private async Task<HotelPmsOperationResult?> ResolveReservationDuplicateAsync(
        Guid idempotencyKey,
        string hash,
        CancellationToken ct)
    {
        var existing = await _db.HotelReservations.AsNoTracking()
            .FirstOrDefaultAsync(reservation => reservation.IdempotencyKey == idempotencyKey, ct);
        if (existing is null)
            return null;
        return existing.RequestHash == hash
            ? Success(existing.Id, alreadyApplied: true)
            : Conflict("This idempotency key was already used with different reservation details.");
    }

    private static bool CanTransitionHousekeeping(string current, string target) =>
        (current, target) switch
        {
            ("Pending", "InProgress") => true,
            ("Pending", "OutOfService") => true,
            ("InProgress", "Clean") => true,
            ("InProgress", "OutOfService") => true,
            ("Clean", "Inspected") => true,
            _ => false
        };

    private static bool IsValidIdempotencyKey(Guid idempotencyKey) => idempotencyKey != Guid.Empty;

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string HashText(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static bool IsExclusionViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation };

    private static HotelPmsOperationResult Success(Guid id, bool alreadyApplied = false) =>
        new(true, null, id, alreadyApplied);

    private static HotelPmsOperationResult Failure(string error, bool notFound = false) =>
        new(false, error, NotFound: notFound);

    private static HotelPmsOperationResult Invalid(string error) =>
        new(false, error, Invalid: true);

    private static HotelPmsOperationResult Conflict(string error) =>
        new(false, error);
}
