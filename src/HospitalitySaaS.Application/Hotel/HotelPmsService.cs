using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.Finance;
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
    string? Nationality,
    Guid? CustomerAccountId = null);

public sealed record CreateRoomTypeRequest(
    Guid IdempotencyKey,
    Guid VenueId,
    string Name,
    decimal BaseRate,
    int Capacity,
    IReadOnlyList<string>? Amenities = null,
    int OverbookingLimitPercent = 0);

public sealed record UpdateRoomTypeRequest(
    string Name,
    decimal BaseRate,
    int Capacity,
    bool IsActive,
    IReadOnlyList<string>? Amenities = null,
    int OverbookingLimitPercent = 0);

public sealed record CreateHotelRoomRequest(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid RoomTypeId,
    string RoomNumber,
    string? Floor,
    string InitialStatus,
    IReadOnlyList<string>? Features = null);

public sealed record CreateHotelReservationRequest(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid GuestId,
    Guid? RoomId,
    DateOnly CheckIn,
    DateOnly CheckOut,
    int Adults,
    int Children,
    Guid? RatePlanId = null,
    Guid? ReservationGroupId = null,
    Guid? RoomTypeId = null);

public sealed record ModifyHotelReservationRequest(
    DateOnly CheckIn,
    DateOnly CheckOut,
    int Adults,
    int Children,
    Guid? RatePlanId);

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
    int Capacity,
    Guid? RatePlanId = null,
    decimal? StayTotal = null,
    Guid? RoomTypeId = null,
    bool IsOverbookedSlot = false,
    int? OverbookedCount = null,
    int? OverbookingLimit = null,
    string? PhotoUrl = null,
    decimal DepositRequiredAmount = 0,
    DateOnly? DepositDueDate = null);

public sealed record HotelNightlyRateSnapshot(DateOnly BusinessDate, decimal Amount);
public sealed record HotelReservationRateSnapshot(
    Guid? RatePlanId,
    string CurrencyCode,
    decimal StayTotal,
    List<HotelNightlyRateSnapshot> NightlyRates);

public sealed class HotelPmsService
{
    private static readonly string[] NewRoomStatuses = ["VacantClean", "VacantDirty", "OutOfService"];
    private static readonly string[] HousekeepingStatuses = ["Pending", "InProgress", "Clean", "Inspected", "OutOfService"];

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly HotelLedgerService? _ledgerService;

    public HotelPmsService(
        AppDbContext db,
        ITenantContext tenantContext,
        HotelLedgerService? ledgerService = null)
    {
        _db = db;
        _tenantContext = tenantContext;
        _ledgerService = ledgerService;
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
            nationality,
            request.CustomerAccountId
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
            CustomerAccountId = request.CustomerAccountId,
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
            decimal.Round(request.BaseRate, 2) != request.BaseRate ||
            request.OverbookingLimitPercent is < 0 or > 100 ||
            !TryNormalizeList(request.Amenities, out var amenities))
            return Invalid("Room type name, capacity, rate, overbooking limit, or idempotency key is invalid.");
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
            Amenities = amenities,
            CurrencyCode = settings.BaseCurrencyCode,
            request.OverbookingLimitPercent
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
            OverbookingLimitPercent = request.OverbookingLimitPercent,
            AmenitiesJson = JsonSerializer.Serialize(amenities),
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

    public async Task<HotelPmsOperationResult> UpdateRoomTypeAsync(
        Guid roomTypeId,
        UpdateRoomTypeRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid)
            return Failure("No tenant resolved for this request.");
        if (string.IsNullOrWhiteSpace(request.Name) ||
            request.Name.Trim().Length > 120 ||
            request.Capacity is < 1 or > 100 ||
            request.BaseRate < 0 ||
            request.BaseRate > 9_999_999_999.99m ||
            decimal.Round(request.BaseRate, 2) != request.BaseRate ||
            request.OverbookingLimitPercent is < 0 or > 100 ||
            !TryNormalizeList(request.Amenities, out var amenities))
            return Invalid("Room type name, capacity, rate, or overbooking limit is invalid.");

        var roomType = await _db.RoomTypes.FirstOrDefaultAsync(type => type.Id == roomTypeId, ct);
        if (roomType is null)
            return Failure("Room type not found in this tenant.", notFound: true);

        var name = request.Name.Trim();
        if (await _db.RoomTypes.AnyAsync(type =>
                type.Id != roomTypeId &&
                type.VenueId == roomType.VenueId &&
                type.Name.ToLower() == name.ToLower(), ct))
            return Conflict("A room type with this name already exists at the venue.");

        roomType.Name = name;
        roomType.BaseRate = request.BaseRate;
        roomType.Capacity = request.Capacity;
        roomType.IsActive = request.IsActive;
        roomType.OverbookingLimitPercent = request.OverbookingLimitPercent;
        roomType.AmenitiesJson = JsonSerializer.Serialize(amenities);
        await _db.SaveChangesAsync(ct);
        return Success(roomType.Id, alreadyApplied: false);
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
            !TryNormalizeList(request.Features, out var features) ||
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
            Features = features,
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
            FeaturesJson = JsonSerializer.Serialize(features),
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
        CancellationToken ct,
        Guid? ratePlanId = null)
    {
        if (checkOut <= checkIn || adults < 1 || children < 0)
            throw new ArgumentException("Stay dates and guest counts are invalid.");
        if (!await VenueExistsAsync(venueId, ct))
            throw new KeyNotFoundException("Venue not found in this tenant.");
        HotelRatePlan? ratePlan = null;
        if (ratePlanId is not null)
        {
            ratePlan = await _db.HotelRatePlans.AsNoTracking()
                .FirstOrDefaultAsync(plan => plan.Id == ratePlanId && plan.VenueId == venueId &&
                                             plan.IsActive && plan.EffectiveFrom <= checkIn &&
                                             (plan.EffectiveTo == null || plan.EffectiveTo >= checkOut.AddDays(-1)), ct);
            if (ratePlan is null)
                throw new KeyNotFoundException("Active rate plan not found for the venue and requested stay dates.");
        }

        var roomTypes = await _db.RoomTypes.AsNoTracking()
            .Where(type => type.VenueId == venueId &&
                           type.IsActive &&
                           type.Capacity >= adults + children &&
                           (roomTypeId == null || type.Id == roomTypeId))
            .Select(type => new
            {
                type.Id,
                type.Name,
                type.BaseRate,
                type.CurrencyCode,
                type.Capacity,
                type.OverbookingLimitPercent
            })
            .ToListAsync(ct);
        if (roomTypes.Count == 0)
            return [];

        var roomTypeIds = roomTypes.Select(type => type.Id).ToList();
        var inventoryRooms = await (
                from room in _db.HotelRooms.AsNoTracking()
                join type in _db.RoomTypes.AsNoTracking() on room.RoomTypeId equals type.Id
                where room.VenueId == venueId &&
                      room.Status != "OutOfService" &&
                      room.Status != "Occupied" &&
                      room.Status != "Reserved" &&
                      roomTypeIds.Contains(room.RoomTypeId)
                select new
                {
                    room.Id,
                    room.RoomNumber,
                    room.Status,
                    room.PhotoUrl,
                    RoomTypeId = type.Id,
                    type.Name,
                    type.BaseRate,
                    type.CurrencyCode,
                    type.Capacity
                })
            .ToListAsync(ct);

        var physicalInventoryByRoomType = inventoryRooms
            .GroupBy(room => room.RoomTypeId)
            .ToDictionary(group => group.Key, group => group.Count());
        var roomTypeByRoomId = inventoryRooms.ToDictionary(room => room.Id, room => room.RoomTypeId);
        var inventoryRoomIds = inventoryRooms.Select(room => room.Id).ToList();

        var overlappingReservations = await _db.HotelReservations.AsNoTracking()
            .Where(reservation =>
                reservation.VenueId == venueId &&
                (reservation.Status == "Reserved" || reservation.Status == "CheckedIn"
                    || reservation.Status == "PaymentPending" && reservation.PaymentHoldExpiresAt > DateTimeOffset.UtcNow) &&
                reservation.CheckIn < checkOut &&
                reservation.CheckOut > checkIn &&
                (
                    (reservation.RoomId != null && inventoryRoomIds.Contains(reservation.RoomId.Value)) ||
                    (reservation.RoomId == null && reservation.RoomTypeId != null && roomTypeIds.Contains(reservation.RoomTypeId.Value))
                ))
            .Select(reservation => new { reservation.RoomId, reservation.RoomTypeId })
            .ToListAsync(ct);

        var bookedRoomIds = overlappingReservations
            .Where(reservation => reservation.RoomId is not null)
            .Select(reservation => reservation.RoomId!.Value)
            .ToHashSet();

        // Count overlapping active reservations per room type, including unassigned overbooked reservations.
        var bookedCountByRoomType = roomTypes.ToDictionary(type => type.Id, _ => 0);
        foreach (var reservation in overlappingReservations)
        {
            Guid? bookedRoomTypeId = reservation.RoomTypeId;
            if (bookedRoomTypeId is null && reservation.RoomId is not null &&
                roomTypeByRoomId.TryGetValue(reservation.RoomId.Value, out var inferredTypeId))
                bookedRoomTypeId = inferredTypeId;
            if (bookedRoomTypeId is not null && bookedCountByRoomType.ContainsKey(bookedRoomTypeId.Value))
                bookedCountByRoomType[bookedRoomTypeId.Value]++;
        }

        var availableRooms = inventoryRooms
            .Where(room => room.Status != "Reserved" && !bookedRoomIds.Contains(room.Id))
            .OrderBy(room => room.Name)
            .ThenBy(room => room.RoomNumber)
            .ToList();
        var available = new List<HotelRoomAvailability>();
        var nights = checkOut.DayNumber - checkIn.DayNumber;
        var currencyDecimals = ratePlan is null
            ? 2
            : await GetCurrencyDecimalPlacesAsync(ratePlan.CurrencyCode, ct);

        Dictionary<Guid, List<HotelSeasonalRate>> ratesByRoomType = new();
        if (ratePlan is not null)
        {
            var rates = await _db.HotelSeasonalRates.AsNoTracking()
                .Where(rate => rate.RatePlanId == ratePlan.Id && roomTypeIds.Contains(rate.RoomTypeId) &&
                               rate.EffectiveFrom < checkOut && rate.EffectiveTo >= checkIn)
                .OrderBy(rate => rate.EffectiveFrom)
                .ToListAsync(ct);
            ratesByRoomType = rates.GroupBy(rate => rate.RoomTypeId).ToDictionary(group => group.Key, group => group.ToList());
        }

        foreach (var room in availableRooms)
        {
            if (ratePlan is null)
            {
                available.Add(new HotelRoomAvailability(
                    room.Id, room.RoomNumber, room.Name, room.BaseRate, room.CurrencyCode, room.Capacity,
                    RoomTypeId: room.RoomTypeId, PhotoUrl: room.PhotoUrl));
                continue;
            }
            var matchingRates = ratesByRoomType.GetValueOrDefault(room.RoomTypeId, []);
            var nightlyRates = GetNightlyRates(checkIn, nights, matchingRates);
            if (nightlyRates is null)
                continue;
            var stayTotal = Math.Round(nightlyRates.Sum(rate => rate.Amount), currencyDecimals, MidpointRounding.AwayFromZero);
            var depositQuote = await CalculateDepositRequirementAsync(
                ratePlan.DepositPolicyJson, stayTotal, ratePlan.CurrencyCode, venueId, checkIn, ct);
            if (depositQuote.Error is not null)
                throw new InvalidOperationException(depositQuote.Error);
            available.Add(new HotelRoomAvailability(
                room.Id,
                room.RoomNumber,
                room.Name,
                Math.Round(nightlyRates.Sum(rate => rate.Amount) / nights, currencyDecimals, MidpointRounding.AwayFromZero),
                room.CurrencyCode,
                room.Capacity,
                ratePlan.Id,
                stayTotal,
                room.RoomTypeId,
                PhotoUrl: room.PhotoUrl,
                DepositRequiredAmount: depositQuote.Amount,
                DepositDueDate: depositQuote.DueDate));
        }

        // Add virtual overbooking slots per room type when policy allows and physical rooms are exhausted.
        foreach (var type in roomTypes)
        {
            var physicalInventory = physicalInventoryByRoomType.GetValueOrDefault(type.Id, 0);
            var overbookAllowance = (int)Math.Floor(physicalInventory * (Math.Clamp(type.OverbookingLimitPercent, 0, 100) / 100m));
            if (overbookAllowance <= 0)
                continue;
            var bookedCount = bookedCountByRoomType.GetValueOrDefault(type.Id, 0);
            var remainingSellable = Math.Max(0, physicalInventory + overbookAllowance - bookedCount);
            var physicalAvailableCount = availableRooms.Count(room => room.RoomTypeId == type.Id);
            var virtualSlots = Math.Max(0, remainingSellable - physicalAvailableCount);
            if (virtualSlots <= 0)
                continue;

            decimal nightlyRate = type.BaseRate;
            decimal? stayTotal = null;
            if (ratePlan is not null)
            {
                var matchingRates = ratesByRoomType.GetValueOrDefault(type.Id, []);
                var nightlyRates = GetNightlyRates(checkIn, nights, matchingRates);
                if (nightlyRates is null)
                    continue;
                nightlyRate = Math.Round(nightlyRates.Sum(rate => rate.Amount) / nights, currencyDecimals, MidpointRounding.AwayFromZero);
                stayTotal = Math.Round(nightlyRates.Sum(rate => rate.Amount), currencyDecimals, MidpointRounding.AwayFromZero);
            }
            var depositAmount = 0m;
            DateOnly? depositDueDate = null;
            if (ratePlan is not null && stayTotal is decimal quotedStayTotal)
            {
                var depositQuote = await CalculateDepositRequirementAsync(
                    ratePlan.DepositPolicyJson, quotedStayTotal, ratePlan.CurrencyCode, venueId, checkIn, ct);
                if (depositQuote.Error is not null)
                    throw new InvalidOperationException(depositQuote.Error);
                depositAmount = depositQuote.Amount;
                depositDueDate = depositQuote.DueDate;
            }

            for (var i = 0; i < virtualSlots; i++)
            {
                available.Add(new HotelRoomAvailability(
                    Guid.Empty,
                    "UNASSIGNED-OVERBOOK",
                    type.Name,
                    nightlyRate,
                    ratePlan?.CurrencyCode ?? type.CurrencyCode,
                    type.Capacity,
                    ratePlan?.Id,
                    stayTotal,
                    type.Id,
                    true,
                    Math.Max(0, bookedCount - physicalInventory),
                    overbookAllowance,
                    DepositRequiredAmount: depositAmount,
                    DepositDueDate: depositDueDate));
            }
        }

        return available
            .OrderBy(item => item.RoomTypeName)
            .ThenBy(item => item.IsOverbookedSlot)
            .ThenBy(item => item.RoomNumber)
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
            (request.RoomId is null && request.RoomTypeId is null) ||
            request.RoomId == Guid.Empty ||
            request.RoomTypeId == Guid.Empty ||
            request.CheckOut <= request.CheckIn ||
            request.Adults < 1 ||
            request.Children < 0)
            return Invalid("Reservation details or idempotency key are invalid.");

        var hash = HashText(JsonSerializer.Serialize(new
        {
            request.VenueId,
            request.GuestId,
            request.RoomId,
            request.RoomTypeId,
            request.CheckIn,
            request.CheckOut,
            request.Adults,
            request.Children,
            request.RatePlanId,
            request.ReservationGroupId
        }));
        var existing = await _db.HotelReservations.AsNoTracking()
            .FirstOrDefaultAsync(reservation => reservation.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
            return existing.RequestHash == hash
                ? Success(existing.Id, alreadyApplied: true)
                : Conflict("This idempotency key was already used with different reservation details.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        HotelRoom? room = null;
        RoomType? roomType = null;
        Guid resolvedRoomTypeId;

        if (request.RoomId is Guid requestedRoomId)
        {
            room = await _db.HotelRooms
                .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {requestedRoomId} FOR UPDATE")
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
            if (request.RoomTypeId is Guid requestedRoomTypeId && requestedRoomTypeId != room.RoomTypeId)
                return Conflict("Selected room does not belong to the requested room type.");
            resolvedRoomTypeId = room.RoomTypeId;
            roomType = await _db.RoomTypes.AsNoTracking()
                .FirstOrDefaultAsync(type => type.Id == resolvedRoomTypeId && type.IsActive, ct);
        }
        else
        {
            resolvedRoomTypeId = request.RoomTypeId!.Value;
            // Lock room type row to serialize overbooking capacity checks for unassigned reservations.
            roomType = await _db.RoomTypes
                .FromSqlInterpolated($"SELECT * FROM room_types WHERE id = {resolvedRoomTypeId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            var concurrentDuplicate = await _db.HotelReservations.AsNoTracking()
                .FirstOrDefaultAsync(reservation => reservation.IdempotencyKey == request.IdempotencyKey, ct);
            if (concurrentDuplicate is not null)
                return concurrentDuplicate.RequestHash == hash
                    ? Success(concurrentDuplicate.Id, alreadyApplied: true)
                    : Conflict("This idempotency key was already used with different reservation details.");
            if (roomType is null || !roomType.IsActive || roomType.VenueId != request.VenueId)
                return Failure("Active room type not found at this venue.", notFound: true);
        }

        if (roomType is null)
            return Conflict("Room type is not active.");
        if (request.Adults + request.Children > roomType.Capacity)
            return Invalid("Guest count exceeds this room type's capacity.");
        if (!await _db.HotelGuests.AnyAsync(guest =>
                guest.Id == request.GuestId && guest.MergedIntoGuestId == null, ct))
            return Failure("Guest not found in this tenant.", notFound: true);
        if (request.ReservationGroupId is Guid groupId &&
            !await _db.HotelReservationGroups.AnyAsync(group =>
                group.Id == groupId && group.VenueId == request.VenueId, ct))
            return Failure("Reservation group not found for this venue.", notFound: true);
        var financeSettings = await _db.TenantFinanceSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (financeSettings is null)
            return Failure("Finance settings were not initialized for this tenant.");
        if (roomType.CurrencyCode != financeSettings.BaseCurrencyCode)
            return Conflict("Room type rate currency must match the tenant's configured base currency.");

        if (room is not null)
        {
            var overlapping = await _db.HotelReservations.AnyAsync(reservation =>
                reservation.RoomId == room.Id &&
                (reservation.Status == "Reserved" || reservation.Status == "CheckedIn"
                    || reservation.Status == "PaymentPending" && reservation.PaymentHoldExpiresAt > DateTimeOffset.UtcNow) &&
                reservation.CheckIn < request.CheckOut &&
                reservation.CheckOut > request.CheckIn, ct);
            if (overlapping)
                return Conflict("Room is already reserved for part of these stay dates.");
        }
        else
        {
            var physicalInventory = await _db.HotelRooms.AsNoTracking()
                .CountAsync(item => item.VenueId == request.VenueId &&
                                    item.RoomTypeId == resolvedRoomTypeId &&
                                    item.Status != "OutOfService", ct);
            var overbookAllowance = (int)Math.Floor(physicalInventory * (Math.Clamp(roomType.OverbookingLimitPercent, 0, 100) / 100m));
            if (overbookAllowance <= 0)
                return Conflict("No rooms are available for these stay dates and overbooking is not enabled for this room type.");

            var inventoryRoomIds = await _db.HotelRooms.AsNoTracking()
                .Where(item => item.VenueId == request.VenueId &&
                               item.RoomTypeId == resolvedRoomTypeId &&
                               item.Status != "OutOfService")
                .Select(item => item.Id)
                .ToListAsync(ct);
            var overlappingCount = await _db.HotelReservations.AsNoTracking()
                .CountAsync(reservation =>
                    reservation.VenueId == request.VenueId &&
                    (reservation.Status == "Reserved" || reservation.Status == "CheckedIn"
                        || reservation.Status == "PaymentPending" && reservation.PaymentHoldExpiresAt > DateTimeOffset.UtcNow) &&
                    reservation.CheckIn < request.CheckOut &&
                    reservation.CheckOut > request.CheckIn &&
                    (
                        (reservation.RoomId != null && inventoryRoomIds.Contains(reservation.RoomId.Value)) ||
                        (reservation.RoomId == null && reservation.RoomTypeId == resolvedRoomTypeId)
                    ), ct);
            if (overlappingCount >= physicalInventory + overbookAllowance)
                return Conflict("Room type is fully booked, including configured overbooking capacity, for these stay dates.");
        }

        var nights = request.CheckOut.DayNumber - request.CheckIn.DayNumber;
        List<HotelNightlyRateSnapshot>? nightlyRates;
        HotelRatePlan? selectedRatePlan = null;
        if (request.RatePlanId is Guid ratePlanId)
        {
            selectedRatePlan = await _db.HotelRatePlans.AsNoTracking()
                .FirstOrDefaultAsync(plan => plan.Id == ratePlanId &&
                                             plan.VenueId == request.VenueId &&
                                             plan.IsActive &&
                                             plan.EffectiveFrom <= request.CheckIn &&
                                             (plan.EffectiveTo == null ||
                                              plan.EffectiveTo >= request.CheckOut.AddDays(-1)), ct);
            if (selectedRatePlan is null)
                return Conflict("Selected rate plan is inactive or does not cover the full stay.");
            if (selectedRatePlan.CurrencyCode != roomType.CurrencyCode)
                return Conflict("Selected rate plan currency does not match the room type currency.");

            var seasonalRates = await _db.HotelSeasonalRates.AsNoTracking()
                .Where(rate => rate.RatePlanId == ratePlanId && rate.RoomTypeId == roomType.Id &&
                               rate.EffectiveFrom < request.CheckOut && rate.EffectiveTo >= request.CheckIn)
                .ToListAsync(ct);
            nightlyRates = GetNightlyRates(request.CheckIn, nights, seasonalRates);
            if (nightlyRates is null)
                return Conflict("Selected rate plan has no complete rate quote for these stay dates or its minimum-stay restriction is not met.");
        }
        else
        {
            nightlyRates = Enumerable.Range(0, nights)
                .Select(index => new HotelNightlyRateSnapshot(request.CheckIn.AddDays(index), roomType.BaseRate))
                .ToList();
        }

        var currencyDecimals = await GetCurrencyDecimalPlacesAsync(roomType.CurrencyCode, ct);
        var stayTotal = Math.Round(nightlyRates.Sum(rate => rate.Amount), currencyDecimals, MidpointRounding.AwayFromZero);
        var (depositAmount, depositDueDate, depositError) = await CalculateDepositRequirementAsync(
            selectedRatePlan?.DepositPolicyJson, stayTotal, roomType.CurrencyCode,
            request.VenueId, request.CheckIn, ct);
        if (depositError is not null)
            return Conflict(depositError);
        var averageNightlyRate = Math.Round(stayTotal / nights, currencyDecimals, MidpointRounding.AwayFromZero);
        var now = DateTimeOffset.UtcNow;
        var reservation = new HotelReservation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = request.VenueId,
            GuestId = request.GuestId,
            ReservationGroupId = request.ReservationGroupId,
            RoomId = room?.Id,
            RoomTypeId = resolvedRoomTypeId,
            Status = "Reserved",
            CheckIn = request.CheckIn,
            CheckOut = request.CheckOut,
            Adults = request.Adults,
            Children = request.Children,
            CurrencyCode = roomType.CurrencyCode,
            RoomRate = averageNightlyRate,
            RatePlanId = request.RatePlanId,
            DepositRequiredAmount = depositAmount,
            DepositDueDate = depositDueDate,
            DepositPolicySnapshotJson = selectedRatePlan?.DepositPolicyJson,
            CancellationPolicySnapshotJson = selectedRatePlan?.CancellationPolicyJson,
            RateSnapshotJson = JsonSerializer.Serialize(new
            {
                ratePlanId = request.RatePlanId,
                currencyCode = roomType.CurrencyCode,
                stayTotal,
                nightlyRates
            }),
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
        var primaryWindow = new HotelFolioWindow
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FolioId = folio.Id,
            WindowNumber = 1,
            Name = "Primary",
            Status = "Open"
        };
        _db.HotelReservations.Add(reservation);
        _db.GuestFolios.Add(folio);
        _db.HotelFolioWindows.Add(primaryWindow);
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

    public async Task<HotelPmsOperationResult> ModifyReservationAsync(
        Guid reservationId,
        ModifyHotelReservationRequest request,
        CancellationToken ct)
    {
        if (request.CheckOut <= request.CheckIn || request.Adults < 1 || request.Children < 0)
            return Invalid("Reservation dates and guest counts are invalid.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var reservation = await _db.HotelReservations
            .FromSqlInterpolated($"SELECT * FROM hotel_reservations WHERE id = {reservationId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (reservation is null)
            return Failure("Reservation not found.", notFound: true);
        if (reservation.Status != "Reserved")
            return Conflict("Only a pre-arrival reservation can be modified.");

        RoomType? roomType = null;
        HotelRoom? room = null;
        if (reservation.RoomId is Guid roomId)
        {
            room = await _db.HotelRooms
                .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {roomId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            roomType = room is null
                ? null
                : await _db.RoomTypes.AsNoTracking()
                    .FirstOrDefaultAsync(type => type.Id == room.RoomTypeId && type.IsActive, ct);
            if (room is null || roomType is null)
                return Conflict("Reservation room or room type is no longer available.");
        }
        else
        {
            if (reservation.RoomTypeId is not Guid roomTypeId)
                return Conflict("Unassigned reservation is missing room type information and cannot be modified.");
            roomType = await _db.RoomTypes
                .FromSqlInterpolated($"SELECT * FROM room_types WHERE id = {roomTypeId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            if (roomType is null || !roomType.IsActive || roomType.VenueId != reservation.VenueId)
                return Conflict("Reservation room type is no longer available.");
        }

        if (reservation.DepositCollectedAmount > 0)
            return Conflict("Reconcile or refund the existing deposit before modifying this reservation.");
        if (request.Adults + request.Children > roomType.Capacity)
            return Invalid("Guest count exceeds this room type's capacity.");

        if (room is not null)
        {
            if (await _db.HotelReservations.AnyAsync(item =>
                    item.Id != reservation.Id &&
                    item.RoomId == room.Id &&
                    (item.Status == "Reserved" || item.Status == "CheckedIn"
                        || item.Status == "PaymentPending" && item.PaymentHoldExpiresAt > DateTimeOffset.UtcNow) &&
                    item.CheckIn < request.CheckOut &&
                    item.CheckOut > request.CheckIn, ct))
                return Conflict("Room is already reserved for part of these stay dates.");
        }
        else
        {
            var physicalInventory = await _db.HotelRooms.AsNoTracking()
                .CountAsync(item => item.VenueId == reservation.VenueId &&
                                    item.RoomTypeId == roomType.Id &&
                                    item.Status != "OutOfService", ct);
            var overbookAllowance = (int)Math.Floor(physicalInventory * (Math.Clamp(roomType.OverbookingLimitPercent, 0, 100) / 100m));
            var inventoryRoomIds = await _db.HotelRooms.AsNoTracking()
                .Where(item => item.VenueId == reservation.VenueId &&
                               item.RoomTypeId == roomType.Id &&
                               item.Status != "OutOfService")
                .Select(item => item.Id)
                .ToListAsync(ct);
            var overlappingCount = await _db.HotelReservations.AsNoTracking()
                .CountAsync(item =>
                    item.Id != reservation.Id &&
                    item.VenueId == reservation.VenueId &&
                    (item.Status == "Reserved" || item.Status == "CheckedIn"
                        || item.Status == "PaymentPending" && item.PaymentHoldExpiresAt > DateTimeOffset.UtcNow) &&
                    item.CheckIn < request.CheckOut &&
                    item.CheckOut > request.CheckIn &&
                    (
                        (item.RoomId != null && inventoryRoomIds.Contains(item.RoomId.Value)) ||
                        (item.RoomId == null && item.RoomTypeId == roomType.Id)
                    ), ct);
            if (overlappingCount >= physicalInventory + overbookAllowance)
                return Conflict("Room type is fully booked, including configured overbooking capacity, for these stay dates.");
        }

        var nights = request.CheckOut.DayNumber - request.CheckIn.DayNumber;
        List<HotelNightlyRateSnapshot>? nightlyRates;
        HotelRatePlan? selectedRatePlan = null;
        if (request.RatePlanId is Guid ratePlanId)
        {
            selectedRatePlan = await _db.HotelRatePlans.AsNoTracking()
                .FirstOrDefaultAsync(plan => plan.Id == ratePlanId &&
                                             plan.VenueId == reservation.VenueId &&
                                             plan.IsActive &&
                                             plan.EffectiveFrom <= request.CheckIn &&
                                             (plan.EffectiveTo == null ||
                                              plan.EffectiveTo >= request.CheckOut.AddDays(-1)), ct);
            if (selectedRatePlan is null || selectedRatePlan.CurrencyCode != roomType.CurrencyCode)
                return Conflict("Selected rate plan is inactive or does not cover the full stay and room currency.");
            var seasonalRates = await _db.HotelSeasonalRates.AsNoTracking()
                .Where(rate => rate.RatePlanId == ratePlanId &&
                               rate.RoomTypeId == roomType.Id &&
                               rate.EffectiveFrom < request.CheckOut &&
                               rate.EffectiveTo >= request.CheckIn)
                .ToListAsync(ct);
            nightlyRates = GetNightlyRates(request.CheckIn, nights, seasonalRates);
            if (nightlyRates is null)
                return Conflict("Selected rate plan has no complete rate quote for these stay dates or its minimum-stay restriction is not met.");
        }
        else
        {
            nightlyRates = Enumerable.Range(0, nights)
                .Select(index => new HotelNightlyRateSnapshot(request.CheckIn.AddDays(index), roomType.BaseRate))
                .ToList();
        }

        var decimals = await GetCurrencyDecimalPlacesAsync(roomType.CurrencyCode, ct);
        var stayTotal = Math.Round(nightlyRates.Sum(rate => rate.Amount), decimals, MidpointRounding.AwayFromZero);
        var (depositAmount, depositDueDate, depositError) = await CalculateDepositRequirementAsync(
            selectedRatePlan?.DepositPolicyJson, stayTotal, roomType.CurrencyCode,
            reservation.VenueId, request.CheckIn, ct);
        if (depositError is not null)
            return Conflict(depositError);
        reservation.CheckIn = request.CheckIn;
        reservation.CheckOut = request.CheckOut;
        reservation.Adults = request.Adults;
        reservation.Children = request.Children;
        reservation.RatePlanId = request.RatePlanId;
        reservation.DepositRequiredAmount = depositAmount;
        reservation.DepositDueDate = depositDueDate;
        reservation.DepositPolicySnapshotJson = selectedRatePlan?.DepositPolicyJson;
        reservation.CancellationPolicySnapshotJson = selectedRatePlan?.CancellationPolicyJson;
        reservation.RoomRate = Math.Round(stayTotal / nights, decimals, MidpointRounding.AwayFromZero);
        reservation.RateSnapshotJson = JsonSerializer.Serialize(new
        {
            ratePlanId = request.RatePlanId,
            currencyCode = roomType.CurrencyCode,
            stayTotal,
            nightlyRates
        });
        reservation.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(reservation.Id);
    }

    public async Task<HotelPmsOperationResult> MoveReservationRoomAsync(
        Guid reservationId,
        Guid targetRoomId,
        CancellationToken ct)
    {
        if (targetRoomId == Guid.Empty)
            return Invalid("A destination room is required.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var reservation = await _db.HotelReservations
            .FromSqlInterpolated($"SELECT * FROM hotel_reservations WHERE id = {reservationId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (reservation is null)
            return Failure("Reservation not found.", notFound: true);
        if (reservation.Status is not ("Reserved" or "CheckedIn"))
            return Conflict("Only an active reservation can be moved or assigned a room.");

        var targetRoom = await _db.HotelRooms
            .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {targetRoomId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (targetRoom is null || targetRoom.VenueId != reservation.VenueId)
            return Conflict("Destination room must belong to this reservation's venue.");
        if (targetRoom.Status == "OutOfService")
            return Conflict("Destination room is out of service.");

        var targetOverlapping = await _db.HotelReservations.AnyAsync(item =>
            item.Id != reservation.Id &&
            item.RoomId == targetRoom.Id &&
            (item.Status == "Reserved" || item.Status == "CheckedIn"
                || item.Status == "PaymentPending" && item.PaymentHoldExpiresAt > DateTimeOffset.UtcNow) &&
            item.CheckIn < reservation.CheckOut &&
            item.CheckOut > reservation.CheckIn, ct);
        if (targetOverlapping)
            return Conflict("Destination room is already reserved for part of this stay.");

        if (reservation.RoomId is not Guid sourceRoomId)
        {
            // Assign a physical room to an unassigned overbooked reservation.
            if (reservation.Status != "Reserved")
                return Conflict("Only a reserved unassigned reservation can be assigned a room.");
            if (reservation.RoomTypeId is not Guid reservationRoomTypeId)
                return Conflict("Unassigned reservation is missing room type information.");
            if (targetRoom.RoomTypeId != reservationRoomTypeId)
                return Conflict("Destination room must match the reservation room type.");

            reservation.RoomId = targetRoom.Id;
            reservation.RoomTypeId = targetRoom.RoomTypeId;
            reservation.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Success(reservation.Id);
        }

        if (sourceRoomId == targetRoomId)
            return Success(reservation.Id, alreadyApplied: true);

        var sourceRoom = await _db.HotelRooms
            .FromSqlInterpolated($"SELECT * FROM rooms WHERE id = {sourceRoomId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (sourceRoom is null || sourceRoom.VenueId != reservation.VenueId)
            return Conflict("Source room must belong to this reservation's venue.");
        if (sourceRoom.RoomTypeId != targetRoom.RoomTypeId)
            return Conflict("Room moves must stay within the same room type; modify the reservation rate before changing room type.");

        if (reservation.Status == "CheckedIn")
        {
            if (sourceRoom.Status != "Occupied" || targetRoom.Status != "VacantClean")
                return Conflict("An in-house room move requires an occupied source and a vacant-clean destination.");
            if (await _db.HousekeepingTasks.AnyAsync(task =>
                    (task.RoomId == sourceRoom.Id || task.RoomId == targetRoom.Id) &&
                    (task.Status == "Pending" || task.Status == "InProgress"), ct))
                return Conflict("Resolve active housekeeping tasks before moving the guest.");

            var now = DateTimeOffset.UtcNow;
            sourceRoom.Status = "VacantDirty";
            targetRoom.Status = "Occupied";
            _db.HousekeepingTasks.Add(new HousekeepingTask
            {
                Id = Guid.NewGuid(),
                TenantId = reservation.TenantId,
                VenueId = reservation.VenueId,
                RoomId = sourceRoom.Id,
                Status = "Pending",
                Priority = "Normal",
                DueAt = now
            });
        }

        reservation.RoomId = targetRoom.Id;
        reservation.RoomTypeId = targetRoom.RoomTypeId;
        reservation.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Success(reservation.Id);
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
        if (reservation.Status != "Reserved")
            return Conflict("Only a reserved room reservation can be checked in.");
        if (reservation.RoomId is not Guid roomId)
            return Conflict("Assign a physical room to this reservation before check-in. Overbooked reservations cannot be checked in while unassigned.");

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
            (item.Status == "Reserved" || item.Status == "CheckedIn"
                || item.Status == "PaymentPending" && item.PaymentHoldExpiresAt > DateTimeOffset.UtcNow) &&
            item.CheckIn < reservation.CheckOut &&
            item.CheckOut > reservation.CheckIn, ct);
        if (overlapping)
            return Conflict("Another active reservation overlaps this stay.");
        if (!await _db.GuestFolios.AnyAsync(folio =>
                folio.ReservationId == reservation.Id && folio.Status == "Open", ct))
            return Conflict("Reservation has no open guest folio.");
        if (reservation.DepositRequiredAmount > reservation.DepositCollectedAmount)
        {
            var (localDate, dateError) = await GetVenueLocalDateAsync(reservation.VenueId, ct);
            if (dateError is not null || localDate is null)
                return Conflict(dateError ?? "Venue-local date could not be determined.");
            if (reservation.DepositDueDate is DateOnly dueDate && localDate.Value >= dueDate)
                return Conflict(
                    $"A deposit of {reservation.CurrencyCode} {reservation.DepositRequiredAmount - reservation.DepositCollectedAmount:0.00} is due before check-in.");
        }
        var frontDeskError = await ValidateFrontDeskCheckInAsync(reservation, ct);
        if (frontDeskError is not null)
            return Conflict(frontDeskError);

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
        var lateCheckOutError = await ValidateFrontDeskCheckOutAsync(reservation, ct);
        if (lateCheckOutError is not null)
            return Conflict(lateCheckOutError);

        var folio = await _db.GuestFolios
            .FromSqlInterpolated($"SELECT * FROM guest_folios WHERE reservation_id = {reservation.Id} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (folio is null)
            return Conflict("Reservation has no guest folio.");
        if (folio.Status == "Open")
        {
            if (folio.Balance != 0m)
                return Conflict("Settle the folio balance before checking out.");
            var deposits = await _db.FolioPayments.AsNoTracking()
                .Where(payment => payment.FolioId == folio.Id && payment.IsDeposit &&
                    (payment.Status == "Posted" || payment.Status == "Refunded"))
                .Select(payment => new { payment.Id, payment.Amount })
                .ToListAsync(ct);
            foreach (var deposit in deposits)
            {
                var applied = await _db.HotelFolioDepositApplications
                    .Where(application => application.PaymentId == deposit.Id)
                    .SumAsync(application => (decimal?)application.Amount, ct) ?? 0m;
                var refunded = await _db.HotelFolioRefunds
                    .Where(refund => refund.PaymentId == deposit.Id)
                    .SumAsync(refund => (decimal?)refund.Amount, ct) ?? 0m;
                if (deposit.Amount - applied - refunded > 0m)
                    return Conflict("Apply or refund all outstanding guest deposits before checking out.");
            }
            if (await _db.HotelFolioAdjustmentRequests.AnyAsync(item =>
                    item.FolioId == folio.Id && item.Status == "Pending", ct))
                return Conflict("Resolve pending adjustment or void approvals before checking out.");
            folio.Status = "Closed";
            var folioWindows = await _db.HotelFolioWindows
                .Where(window => window.FolioId == folio.Id && window.Status == "Open")
                .ToListAsync(ct);
            foreach (var window in folioWindows)
                window.Status = "Closed";
            _db.HotelFolioSettlements.Add(new HotelFolioSettlement
            {
                Id = Guid.NewGuid(),
                TenantId = folio.TenantId,
                FolioId = folio.Id,
                SettlementType = "ZeroBalanceClose",
                Amount = 0m,
                IdempotencyKey = CreateStableIdempotencyKey(folio.Id, "hotel_folio_checkout_close"),
                RequestHash = $"zero-balance-checkout:{folio.Id:N}",
                SettledAt = DateTimeOffset.UtcNow
            });
        }
        else if (folio.Status != "Closed")
        {
            return Conflict("Reservation folio is in an invalid status.");
        }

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
                (reservation.Status == "Reserved" || reservation.Status == "CheckedIn"
                    || reservation.Status == "PaymentPending" && reservation.PaymentHoldExpiresAt > DateTimeOffset.UtcNow), ct))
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
        var (cancellationFee, feeError) = await CalculateCancellationFeeAsync(reservation, targetStatus, ct);
        if (feeError is not null)
            return Conflict(feeError);
        if (cancellationFee > 0)
        {
            if (_ledgerService is null)
                return Conflict("Finance posting is unavailable; the configured cancellation fee was not applied.");
            var folio = await _db.GuestFolios
                .FirstOrDefaultAsync(item => item.ReservationId == reservation.Id && item.Status == "Open", ct);
            if (folio is null)
                return Conflict("An open folio is required to record the configured cancellation or no-show fee.");
            var chargeCodeValue = targetStatus == "NoShow" ? "NO_SHOW" : "CANCEL_FEE";
            var chargeCodes = await _db.HotelChargeCodes.AsNoTracking()
                .Where(code => code.VenueId == reservation.VenueId &&
                               code.Code == chargeCodeValue &&
                               code.Category == HotelChargeCategory.OtherRevenue &&
                               code.IsActive)
                .ToListAsync(ct);
            if (chargeCodes.Count != 1)
                return Conflict($"Configure exactly one active {chargeCodeValue} other-revenue charge code before applying this fee.");
            var receivable = await _db.ChartOfAccounts.AsNoTracking()
                .FirstOrDefaultAsync(account => account.Code == "HOTEL-AR" &&
                    (account.VenueId == null || account.VenueId == reservation.VenueId) &&
                    account.IsActive && account.AccountType == "Asset" &&
                    account.NormalBalance == "Debit", ct);
            if (receivable is null)
                return Conflict("Configure an active debit-normal Asset account with code HOTEL-AR before applying hotel fees.");
            var (businessDate, dateError) = await GetVenueLocalDateAsync(reservation.VenueId, ct);
            if (dateError is not null || businessDate is null)
                return Conflict(dateError ?? "Venue-local date could not be determined.");
            var journalKey = CreateStableIdempotencyKey(reservation.Id, targetStatus);
            var journal = await _ledgerService.PostJournalAsync(
                reservation.VenueId,
                businessDate.Value,
                journalKey,
                "hotel_fee",
                reservation.Id,
                targetStatus == "NoShow" ? "Hotel no-show fee" : "Hotel cancellation fee",
                [
                    new JournalLineRequest(chargeCodes[0].GlAccountId, 0m, cancellationFee, "Hotel fee revenue"),
                    new JournalLineRequest(receivable.Id, cancellationFee, 0m, "Hotel guest receivable")
                ],
                ct);
            if (!journal.Success || journal.Id is null)
                return Conflict(journal.Error ?? "Hotel fee could not be posted to Finance.");
            folio.Balance += cancellationFee;
            reservation.Balance += cancellationFee;
            _db.FolioCharges.Add(new FolioCharge
            {
                Id = Guid.NewGuid(),
                TenantId = reservation.TenantId,
                FolioId = folio.Id,
                FolioWindowId = await _db.HotelFolioWindows
                    .Where(window => window.FolioId == folio.Id && window.WindowNumber == 1)
                    .Select(window => window.Id)
                    .SingleAsync(ct),
                ChargeCodeId = chargeCodes[0].Id,
                JournalEntryId = journal.Id.Value,
                IdempotencyKey = journalKey,
                BusinessDate = businessDate.Value,
                Description = targetStatus == "NoShow" ? "Configured no-show fee" : "Configured cancellation fee",
                ChargeType = targetStatus == "NoShow" ? "NoShowFee" : "CancellationFee",
                Amount = cancellationFee,
                PostedAt = DateTimeOffset.UtcNow
            });
            reservation.CancellationFeeAmount = cancellationFee;
        }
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

    private static List<HotelNightlyRateSnapshot>? GetNightlyRates(
        DateOnly checkIn,
        int nightCount,
        IEnumerable<HotelSeasonalRate> sourceRates)
    {
        var rates = sourceRates.ToList();
        var result = new List<HotelNightlyRateSnapshot>(nightCount);
        for (var index = 0; index < nightCount; index++)
        {
            var businessDate = checkIn.AddDays(index);
            var effective = rates.Where(rate =>
                    rate.EffectiveFrom <= businessDate &&
                    rate.EffectiveTo >= businessDate)
                .ToList();
            if (effective.Count != 1 || effective[0].MinimumNights > nightCount)
                return null;
            result.Add(new HotelNightlyRateSnapshot(businessDate, effective[0].NightlyRate));
        }

        return result;
    }

    private async Task<(decimal Amount, DateOnly? DueDate, string? Error)> CalculateDepositRequirementAsync(
        string? policyJson,
        decimal stayTotal,
        string currencyCode,
        Guid venueId,
        DateOnly checkIn,
        CancellationToken ct)
    {
        var policy = HotelPropertySetupService.DeserializeDepositPolicy(policyJson);
        if (policy is null)
            return (0m, null, null);
        if (!HotelPropertySetupService.TryValidateDepositPolicy(policyJson))
            return (0m, null, "The rate plan's deposit policy is invalid; update it before booking.");

        var amount = policy.CalculationType == "Fixed"
            ? policy.Amount
            : stayTotal * policy.Amount / 100m;
        var decimals = await GetCurrencyDecimalPlacesAsync(currencyCode, ct);
        amount = Math.Round(amount, decimals, MidpointRounding.AwayFromZero);
        if (amount <= 0 || amount > stayTotal)
            return (0m, null, "The configured deposit must be greater than zero and no more than the quoted stay total.");

        DateOnly dueDate;
        switch (policy.CollectionTiming)
        {
            case "AtBooking":
                var (localDate, error) = await GetVenueLocalDateAsync(venueId, ct);
                if (error is not null || localDate is null)
                    return (0m, null, error ?? "Venue-local booking date could not be determined.");
                dueDate = localDate.Value;
                break;
            case "DaysBeforeCheckIn":
                dueDate = checkIn.AddDays(-policy.DueDaysBeforeCheckIn!.Value);
                break;
            case "AtCheckIn":
                dueDate = checkIn;
                break;
            default:
                return (0m, null, "The rate plan's deposit collection timing is invalid.");
        }
        return (amount, dueDate, null);
    }

    private async Task<string?> ValidateFrontDeskCheckInAsync(HotelReservation reservation, CancellationToken ct)
    {
        var venue = await _db.Venues.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == reservation.VenueId, ct);
        if (venue is null)
            return "Venue not found.";
        var (zone, timeZoneError) = await HotelVenueTimeZoneResolver.ResolveAsync(_db, venue.Id, ct);
        if (timeZoneError is not null || zone is null)
            return timeZoneError ?? "Venue time zone could not be determined.";
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
        var earliestCheckIn = reservation.CheckIn.ToDateTime(venue.HotelCheckInTime)
            .AddMinutes(-venue.HotelEarlyCheckInMinutes);
        if (localNow.DateTime < earliestCheckIn)
            return $"Check-in is not available before {earliestCheckIn:yyyy-MM-dd HH:mm} property time.";
        return null;
    }

    private async Task<string?> ValidateFrontDeskCheckOutAsync(HotelReservation reservation, CancellationToken ct)
    {
        var venue = await _db.Venues.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == reservation.VenueId, ct);
        if (venue is null)
            return "Venue not found.";
        var (zone, timeZoneError) = await HotelVenueTimeZoneResolver.ResolveAsync(_db, venue.Id, ct);
        if (timeZoneError is not null || zone is null)
            return timeZoneError ?? "Venue time zone could not be determined.";
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
        var localDate = DateOnly.FromDateTime(localNow.DateTime);
        if (localDate < reservation.CheckOut)
            return null;

        var permittedUntil = reservation.CheckOut.ToDateTime(venue.HotelCheckOutTime)
            .AddMinutes(venue.HotelLateCheckOutMinutes);
        if (localDate > reservation.CheckOut || localNow.DateTime > permittedUntil)
            return $"Late check-out allowance expired at {permittedUntil:yyyy-MM-dd HH:mm}.";
        return null;
    }

    private async Task<(DateOnly? LocalDate, string? Error)> GetVenueLocalDateAsync(
        Guid venueId,
        CancellationToken ct)
    {
        var (zone, timeZoneError) = await HotelVenueTimeZoneResolver.ResolveAsync(_db, venueId, ct);
        if (timeZoneError is not null || zone is null)
            return (null, timeZoneError ?? "Venue time zone could not be determined.");
        return (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime), null);
    }

    private async Task<(decimal Amount, string? Error)> CalculateCancellationFeeAsync(
        HotelReservation reservation,
        string targetStatus,
        CancellationToken ct)
    {
        if (targetStatus == "NoShow")
        {
            var (noShowDate, noShowDateError) = await GetVenueLocalDateAsync(reservation.VenueId, ct);
            if (noShowDateError is not null || noShowDate is null)
                return (0m, noShowDateError ?? "Venue-local date could not be determined.");
            if (noShowDate.Value < reservation.CheckIn)
                return (0m, "A reservation cannot be marked no-show before its venue-local check-in date.");
        }
        if (string.IsNullOrWhiteSpace(reservation.CancellationPolicySnapshotJson))
            return (0m, null);
        var policy = HotelPropertySetupService.DeserializeCancellationPolicy(
            reservation.CancellationPolicySnapshotJson);
        if (policy is null || !HotelPropertySetupService.TryValidateCancellationPolicy(
                reservation.CancellationPolicySnapshotJson))
            return (0m, "The reservation's cancellation policy snapshot is invalid; resolve it before cancelling.");

        var (localDate, localDateError) = await GetVenueLocalDateAsync(reservation.VenueId, ct);
        if (localDateError is not null || localDate is null)
            return (0m, localDateError ?? "Venue-local date could not be determined.");
        if (targetStatus == "Cancelled" &&
            localDate.Value <= reservation.CheckIn.AddDays(-policy.FreeCancellationDaysBeforeCheckIn))
            return (0m, null);

        var feeRule = targetStatus == "NoShow" ? policy.NoShowFee : policy.CancellationFee;
        if (feeRule is null)
            return (0m, null);
        HotelReservationRateSnapshot? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<HotelReservationRateSnapshot>(
                reservation.RateSnapshotJson ?? string.Empty,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return (0m, "The reservation's price snapshot is invalid; resolve it before applying a cancellation fee.");
        }
        if (snapshot is null || snapshot.NightlyRates.Count == 0)
            return (0m, "The reservation has no complete rate snapshot for cancellation-fee calculation.");

        var rawAmount = feeRule.Type switch
        {
            "Fixed" => feeRule.Amount!.Value,
            "FirstNight" => snapshot.NightlyRates.OrderBy(rate => rate.BusinessDate).First().Amount,
            "FullStay" => snapshot.StayTotal,
            "PercentageOfStay" => snapshot.StayTotal * feeRule.Amount!.Value / 100m,
            _ => throw new InvalidOperationException("Validated cancellation fee type was not recognized.")
        };
        var decimals = await GetCurrencyDecimalPlacesAsync(reservation.CurrencyCode, ct);
        return (Math.Round(rawAmount, decimals, MidpointRounding.AwayFromZero), null);
    }

    private async Task<int> GetCurrencyDecimalPlacesAsync(string currencyCode, CancellationToken ct)
    {
        var minorUnits = await _db.IsoCurrencies.AsNoTracking()
            .Where(currency => currency.Code == currencyCode)
            .Select(currency => currency.MinorUnits)
            .FirstOrDefaultAsync(ct);
        if (!int.TryParse(minorUnits, out var decimalPlaces) || decimalPlaces is < 0 or > 4)
            throw new InvalidOperationException($"Currency precision is not configured for {currencyCode}.");
        return decimalPlaces;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Guid CreateStableIdempotencyKey(Guid sourceId, string operation)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{sourceId:N}|{operation}"));
        return new Guid(bytes.AsSpan(0, 16));
    }

    private static bool TryNormalizeList(
        IReadOnlyList<string>? source,
        out IReadOnlyList<string> normalized)
    {
        var values = (source ?? []).Select(value => value?.Trim()).ToArray();
        if (values.Length > 50 ||
            values.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 80) ||
            values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Length)
        {
            normalized = [];
            return false;
        }

        normalized = values!;
        return true;
    }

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
