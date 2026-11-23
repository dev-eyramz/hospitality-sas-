using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Hotel;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public sealed record CreateHotelGuestDto(
    Guid IdempotencyKey,
    string FirstName,
    string LastName,
    string? Email,
    string? Phone,
    string? IdentityDocumentType,
    string? IdentityDocumentLast4,
    string? Nationality);

public sealed record CreateHotelCorporateAccountDto(string Code, string Name, string? BillingEmail);
public sealed record UpdateHotelGuestProfileDto(string PreferencesJson, Guid? CorporateAccountId);
public sealed record MergeHotelGuestsDto(Guid TargetGuestId);

public sealed record CreateRoomTypeDto(
    Guid IdempotencyKey,
    Guid VenueId,
    string Name,
    decimal BaseRate,
    int Capacity,
    IReadOnlyList<string>? Amenities = null);

public sealed record CreateHotelRoomDto(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid RoomTypeId,
    string RoomNumber,
    string? Floor,
    string InitialStatus,
    IReadOnlyList<string>? Features = null);

public sealed record CreateHotelReservationDto(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid GuestId,
    Guid RoomId,
    DateOnly CheckIn,
    DateOnly CheckOut,
    int Adults,
    int Children,
    Guid? RatePlanId = null,
    Guid? ReservationGroupId = null);

public sealed record CreateHotelReservationGroupDto(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid? OrganizerGuestId,
    string Code,
    string Name);
public sealed record ModifyHotelReservationDto(
    DateOnly CheckIn,
    DateOnly CheckOut,
    int Adults,
    int Children,
    Guid? RatePlanId);

public sealed record MoveHotelReservationRoomDto(Guid RoomId);

public sealed record CreateHousekeepingTaskDto(
    Guid IdempotencyKey,
    Guid RoomId,
    string Priority,
    DateTimeOffset? DueAt);

public sealed record ChangeHotelStatusDto(string Status);
public sealed record CreateHotelRatePlanDto(
    Guid VenueId,
    string Code,
    string Name,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string? CancellationPolicyJson,
    string? DepositPolicyJson = null);
public sealed record CreateHotelSeasonalRateDto(
    Guid RatePlanId,
    Guid RoomTypeId,
    DateOnly EffectiveFrom,
    DateOnly EffectiveTo,
    decimal NightlyRate,
    int MinimumNights);
public sealed record CreateHotelChargeCodeDto(
    Guid VenueId,
    Guid GlAccountId,
    string Code,
    string Name,
    HotelChargeCategory Category,
    bool IsTaxable,
    bool RequiresApprovalForAdjustment);
public sealed record CreateHotelChargeRuleDto(
    Guid VenueId,
    Guid ChargeCodeId,
    HotelChargeRuleType RuleType,
    HotelChargeCalculationType CalculationType,
    HotelChargeCalculationBasis CalculationBasis,
    decimal Rate,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    bool IsInclusive,
    int Sequence);

[ApiController]
[Authorize(Roles = "Owner,Manager")]
[Route("api/v1/hotel")]
public sealed class HotelPmsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly HotelPmsService _service;
    private readonly HotelPropertySetupService _propertySetupService;
    private readonly HotelGuestProfileService _guestProfileService;
    private readonly HotelReservationGroupService _reservationGroupService;

    public HotelPmsController(
        AppDbContext db,
        HotelPmsService service,
        HotelPropertySetupService propertySetupService,
        HotelGuestProfileService guestProfileService,
        HotelReservationGroupService reservationGroupService)
    {
        _db = db;
        _service = service;
        _propertySetupService = propertySetupService;
        _guestProfileService = guestProfileService;
        _reservationGroupService = reservationGroupService;
    }

    [HttpGet("room-types")]
    public async Task<IActionResult> ListRoomTypes(Guid venueId, CancellationToken ct)
    {
        var roomTypes = await _db.RoomTypes.AsNoTracking()
            .Where(type => type.VenueId == venueId)
            .OrderBy(type => type.Name)
            .Select(type => new
            {
                type.Id,
                type.VenueId,
                type.Name,
                type.BaseRate,
                type.CurrencyCode,
                type.Capacity,
                type.AmenitiesJson,
                type.IsActive
            })
            .ToListAsync(ct);
        return Ok(roomTypes);
    }

    [HttpPost("room-types")]
    public async Task<IActionResult> CreateRoomType(
        [FromBody] CreateRoomTypeDto dto,
        CancellationToken ct)
    {
        var result = await _service.CreateRoomTypeAsync(
            new CreateRoomTypeRequest(
                dto.IdempotencyKey, dto.VenueId, dto.Name, dto.BaseRate, dto.Capacity, dto.Amenities),
            ct);
        return OperationResult(result);
    }

    [HttpGet("rate-plans")]
    public async Task<IActionResult> ListRatePlans(Guid venueId, CancellationToken ct)
    {
        var plans = await _db.HotelRatePlans.AsNoTracking()
            .Where(plan => plan.VenueId == venueId)
            .OrderBy(plan => plan.Code)
            .Select(plan => new
            {
                plan.Id,
                plan.VenueId,
                plan.Code,
                plan.Name,
                plan.CurrencyCode,
                plan.CancellationPolicyJson,
                plan.DepositPolicyJson,
                plan.EffectiveFrom,
                plan.EffectiveTo,
                plan.IsActive
            })
            .ToListAsync(ct);
        return Ok(plans);
    }

    [HttpPost("rate-plans")]
    public async Task<IActionResult> CreateRatePlan(
        [FromBody] CreateHotelRatePlanDto dto,
        CancellationToken ct) =>
        OperationResult(await _propertySetupService.CreateRatePlanAsync(
            new CreateHotelRatePlanRequest(
                dto.VenueId, dto.Code, dto.Name, dto.EffectiveFrom, dto.EffectiveTo,
                dto.CancellationPolicyJson, dto.DepositPolicyJson),
            ct));

    [HttpGet("rate-plans/{ratePlanId:guid}/seasonal-rates")]
    public async Task<IActionResult> ListSeasonalRates(Guid ratePlanId, CancellationToken ct)
    {
        var rates = await (
                from rate in _db.HotelSeasonalRates.AsNoTracking()
                join roomType in _db.RoomTypes.AsNoTracking() on rate.RoomTypeId equals roomType.Id
                where rate.RatePlanId == ratePlanId
                orderby rate.EffectiveFrom, roomType.Name
                select new
                {
                    rate.Id,
                    rate.RatePlanId,
                    rate.RoomTypeId,
                    RoomTypeName = roomType.Name,
                    rate.EffectiveFrom,
                    rate.EffectiveTo,
                    rate.NightlyRate,
                    rate.CurrencyCode,
                    rate.MinimumNights
                })
            .ToListAsync(ct);
        return Ok(rates);
    }

    [HttpPost("seasonal-rates")]
    public async Task<IActionResult> CreateSeasonalRate(
        [FromBody] CreateHotelSeasonalRateDto dto,
        CancellationToken ct) =>
        OperationResult(await _propertySetupService.CreateSeasonalRateAsync(
            new CreateHotelSeasonalRateRequest(
                dto.RatePlanId, dto.RoomTypeId, dto.EffectiveFrom, dto.EffectiveTo,
                dto.NightlyRate, dto.MinimumNights),
            ct));

    [HttpGet("charge-codes")]
    public async Task<IActionResult> ListChargeCodes(Guid venueId, CancellationToken ct)
    {
        var chargeCodes = await (
                from code in _db.HotelChargeCodes.AsNoTracking()
                join account in _db.ChartOfAccounts.AsNoTracking() on code.GlAccountId equals account.Id
                where code.VenueId == venueId
                orderby code.Code
                select new
                {
                    code.Id,
                    code.VenueId,
                    code.GlAccountId,
                    AccountCode = account.Code,
                    AccountName = account.Name,
                    code.Code,
                    code.Name,
                    code.Category,
                    code.IsTaxable,
                    code.RequiresApprovalForAdjustment,
                    code.IsActive
                })
            .ToListAsync(ct);
        return Ok(chargeCodes);
    }

    [HttpPost("charge-codes")]
    public async Task<IActionResult> CreateChargeCode(
        [FromBody] CreateHotelChargeCodeDto dto,
        CancellationToken ct) =>
        OperationResult(await _propertySetupService.CreateChargeCodeAsync(
            new CreateHotelChargeCodeRequest(
                dto.VenueId, dto.GlAccountId, dto.Code, dto.Name, dto.Category,
                dto.IsTaxable, dto.RequiresApprovalForAdjustment),
            ct));

    [HttpGet("charge-rules")]
    public async Task<IActionResult> ListChargeRules(Guid venueId, CancellationToken ct)
    {
        var rules = await (
                from rule in _db.HotelChargeRules.AsNoTracking()
                join code in _db.HotelChargeCodes.AsNoTracking() on rule.ChargeCodeId equals code.Id
                where rule.VenueId == venueId
                orderby rule.Sequence, rule.EffectiveFrom
                select new
                {
                    rule.Id,
                    rule.ChargeCodeId,
                    ChargeCode = code.Code,
                    rule.RuleType,
                    rule.CalculationType,
                    rule.CalculationBasis,
                    rule.Rate,
                    rule.EffectiveFrom,
                    rule.EffectiveTo,
                    rule.IsInclusive,
                    rule.IsActive,
                    rule.Sequence
                })
            .ToListAsync(ct);
        return Ok(rules);
    }

    [HttpPost("charge-rules")]
    public async Task<IActionResult> CreateChargeRule(
        [FromBody] CreateHotelChargeRuleDto dto,
        CancellationToken ct) =>
        OperationResult(await _propertySetupService.CreateChargeRuleAsync(
            new CreateHotelChargeRuleRequest(
                dto.VenueId, dto.ChargeCodeId, dto.RuleType, dto.CalculationType,
                dto.CalculationBasis, dto.Rate, dto.EffectiveFrom, dto.EffectiveTo,
                dto.IsInclusive, dto.Sequence),
            ct));

    [HttpGet("rooms")]
    public async Task<IActionResult> ListRooms(Guid venueId, CancellationToken ct)
    {
        var rooms = await (
                from room in _db.HotelRooms.AsNoTracking()
                join type in _db.RoomTypes.AsNoTracking() on room.RoomTypeId equals type.Id
                where room.VenueId == venueId
                orderby room.RoomNumber
                select new
                {
                    room.Id,
                    room.VenueId,
                    room.RoomTypeId,
                    RoomTypeName = type.Name,
                    room.RoomNumber,
                    room.Floor,
                    room.Status,
                    room.FeaturesJson
                })
            .ToListAsync(ct);
        return Ok(rooms);
    }

    [HttpPost("rooms")]
    public async Task<IActionResult> CreateRoom(
        [FromBody] CreateHotelRoomDto dto,
        CancellationToken ct)
    {
        var result = await _service.CreateRoomAsync(
            new CreateHotelRoomRequest(
                dto.IdempotencyKey,
                dto.VenueId,
                dto.RoomTypeId,
                dto.RoomNumber,
                dto.Floor,
                dto.InitialStatus,
                dto.Features),
            ct);
        return OperationResult(result);
    }

    [HttpPut("rooms/{id:guid}/status")]
    public async Task<IActionResult> ChangeRoomStatus(
        Guid id,
        [FromBody] ChangeHotelStatusDto dto,
        CancellationToken ct)
    {
        var result = await _service.ChangeRoomStatusAsync(id, dto.Status, ct);
        return OperationResult(result);
    }

    [HttpGet("availability")]
    public async Task<IActionResult> Availability(
        [FromQuery] Guid venueId,
        [FromQuery] Guid? roomTypeId,
        [FromQuery] DateOnly checkIn,
        [FromQuery] DateOnly checkOut,
        [FromQuery] int adults = 1,
        [FromQuery] int children = 0,
        [FromQuery] Guid? ratePlanId = null,
        CancellationToken ct = default)
    {
        try
        {
            return Ok(await _service.GetAvailabilityAsync(
                venueId, roomTypeId, checkIn, checkOut, adults, children, ct, ratePlanId));
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
        catch (KeyNotFoundException exception)
        {
            return NotFound(new { error = exception.Message });
        }
    }

    [HttpGet("guests")]
    public async Task<IActionResult> ListGuests(
        [FromQuery] string? search,
        [FromQuery] PageRequest? page,
        CancellationToken ct)
    {
        var query = _db.HotelGuests.AsNoTracking()
            .Where(guest => guest.MergedIntoGuestId == null);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(guest =>
                guest.FirstName.Contains(term) ||
                guest.LastName.Contains(term) ||
                guest.Email!.Contains(term) ||
                guest.Phone!.Contains(term));
        }
        var result = await query
            .OrderBy(guest => guest.LastName)
            .ThenBy(guest => guest.FirstName)
            .Select(guest => new
            {
                guest.Id,
                guest.FirstName,
                guest.LastName,
                guest.Email,
                guest.Phone,
                guest.IdentityDocumentType,
                guest.IdentityDocumentLast4,
                guest.Nationality,
                guest.PreferencesJson,
                guest.CorporateAccountId,
                CorporateAccountName = _db.HotelCorporateAccounts
                    .Where(account => account.Id == guest.CorporateAccountId)
                    .Select(account => account.Name)
                    .FirstOrDefault(),
                guest.CreatedAt
            })
            .ToPagedResultAsync(page ?? new PageRequest(), ct);
        return Ok(result);
    }

    [HttpGet("guests/{id:guid}")]
    public async Task<IActionResult> GetGuest(Guid id, CancellationToken ct)
    {
        var guest = await _db.HotelGuests.AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new
            {
                item.Id,
                item.FirstName,
                item.LastName,
                item.Email,
                item.Phone,
                item.IdentityDocumentType,
                item.IdentityDocumentLast4,
                item.Nationality,
                item.PreferencesJson,
                item.CorporateAccountId,
                CorporateAccountName = _db.HotelCorporateAccounts
                    .Where(account => account.Id == item.CorporateAccountId)
                    .Select(account => account.Name)
                    .FirstOrDefault(),
                item.MergedIntoGuestId,
                item.MergedAt,
                item.CreatedAt
            })
            .FirstOrDefaultAsync(ct);
        return guest is null ? NotFound() : Ok(guest);
    }

    [HttpPost("guests")]
    public async Task<IActionResult> CreateGuest(
        [FromBody] CreateHotelGuestDto dto,
        CancellationToken ct)
    {
        var result = await _service.CreateGuestAsync(
            new CreateHotelGuestRequest(
                dto.IdempotencyKey,
                dto.FirstName,
                dto.LastName,
                dto.Email,
                dto.Phone,
                dto.IdentityDocumentType,
                dto.IdentityDocumentLast4,
                dto.Nationality),
            ct);
        return OperationResult(result);
    }

    [HttpGet("corporate-accounts")]
    public async Task<IActionResult> ListCorporateAccounts(CancellationToken ct)
    {
        var accounts = await _db.HotelCorporateAccounts.AsNoTracking()
            .Where(account => account.IsActive)
            .OrderBy(account => account.Name)
            .Select(account => new
            {
                account.Id,
                account.Code,
                account.Name,
                account.BillingEmail
            })
            .ToListAsync(ct);
        return Ok(accounts);
    }

    [HttpPost("corporate-accounts")]
    public async Task<IActionResult> CreateCorporateAccount(
        [FromBody] CreateHotelCorporateAccountDto dto,
        CancellationToken ct) =>
        OperationResult(await _guestProfileService.CreateCorporateAccountAsync(
            new CreateHotelCorporateAccountRequest(dto.Code, dto.Name, dto.BillingEmail), ct));

    [HttpPut("guests/{id:guid}/profile")]
    public async Task<IActionResult> UpdateGuestProfile(
        Guid id,
        [FromBody] UpdateHotelGuestProfileDto dto,
        CancellationToken ct) =>
        OperationResult(await _guestProfileService.UpdateGuestProfileAsync(
            id, new UpdateHotelGuestProfileRequest(dto.PreferencesJson, dto.CorporateAccountId), ct));

    [HttpPost("guests/{sourceId:guid}/merge")]
    public async Task<IActionResult> MergeGuests(
        Guid sourceId,
        [FromBody] MergeHotelGuestsDto dto,
        CancellationToken ct) =>
        OperationResult(await _guestProfileService.MergeGuestsAsync(sourceId, dto.TargetGuestId, ct));

    [HttpGet("reservation-groups")]
    public async Task<IActionResult> ListReservationGroups(Guid venueId, CancellationToken ct)
    {
        var groups = await _db.HotelReservationGroups.AsNoTracking()
            .Where(group => group.VenueId == venueId)
            .OrderBy(group => group.Code)
            .Select(group => new
            {
                group.Id,
                group.VenueId,
                group.Code,
                group.Name,
                group.OrganizerGuestId,
                OrganizerName = _db.HotelGuests
                    .Where(guest => guest.Id == group.OrganizerGuestId)
                    .Select(guest => guest.FirstName + " " + guest.LastName)
                    .FirstOrDefault(),
                ReservationCount = _db.HotelReservations.Count(reservation => reservation.ReservationGroupId == group.Id),
                group.CreatedAt
            })
            .ToListAsync(ct);
        return Ok(groups);
    }

    [HttpPost("reservation-groups")]
    public async Task<IActionResult> CreateReservationGroup(
        [FromBody] CreateHotelReservationGroupDto dto,
        CancellationToken ct) =>
        OperationResult(await _reservationGroupService.CreateAsync(
            new CreateHotelReservationGroupRequest(
                dto.IdempotencyKey, dto.VenueId, dto.OrganizerGuestId, dto.Code, dto.Name),
            ct));

    [HttpGet("reservations")]
    public async Task<IActionResult> ListReservations(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] string? status,
        [FromQuery] PageRequest page,
        CancellationToken ct)
    {
        if (from is not null && to is not null && to <= from)
            return BadRequest(new { error = "to must be later than from." });
        var query = _db.HotelReservations.AsNoTracking()
            .Where(reservation => reservation.VenueId == venueId);
        if (from is not null)
            query = query.Where(reservation => reservation.CheckOut > from);
        if (to is not null)
            query = query.Where(reservation => reservation.CheckIn < to);
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!new[] { "Reserved", "CheckedIn", "CheckedOut", "Cancelled", "NoShow" }
                    .Contains(status, StringComparer.Ordinal))
                return BadRequest(new { error = "Reservation status is invalid." });
            query = query.Where(reservation => reservation.Status == status);
        }

        var result = await query
            .OrderBy(reservation => reservation.CheckIn)
            .ThenBy(reservation => reservation.CreatedAt)
            .Select(reservation => new
            {
                reservation.Id,
                reservation.VenueId,
                reservation.GuestId,
                GuestFirstName = _db.HotelGuests
                    .Where(guest => guest.Id == reservation.GuestId)
                    .Select(guest => guest.FirstName)
                    .FirstOrDefault(),
                GuestLastName = _db.HotelGuests
                    .Where(guest => guest.Id == reservation.GuestId)
                    .Select(guest => guest.LastName)
                    .FirstOrDefault(),
                reservation.RoomId,
                RoomNumber = _db.HotelRooms
                    .Where(room => room.Id == reservation.RoomId)
                    .Select(room => room.RoomNumber)
                    .FirstOrDefault(),
                reservation.Status,
                reservation.CheckIn,
                reservation.CheckOut,
                reservation.Adults,
                reservation.Children,
                reservation.CurrencyCode,
                reservation.RoomRate,
                reservation.RatePlanId,
                reservation.ReservationGroupId,
                reservation.RateSnapshotJson,
                reservation.DepositRequiredAmount,
                reservation.DepositCollectedAmount,
                reservation.DepositDueDate,
                reservation.CancellationFeeAmount,
                reservation.Balance,
                reservation.CreatedAt
            })
            .ToPagedResultAsync(page, ct);
        return Ok(result);
    }

    [HttpPost("reservations")]
    public async Task<IActionResult> CreateReservation(
        [FromBody] CreateHotelReservationDto dto,
        CancellationToken ct)
    {
        var result = await _service.CreateReservationAsync(
            new CreateHotelReservationRequest(
                dto.IdempotencyKey,
                dto.VenueId,
                dto.GuestId,
                dto.RoomId,
                dto.CheckIn,
                dto.CheckOut,
                dto.Adults,
                dto.Children,
                dto.RatePlanId,
                dto.ReservationGroupId),
            ct);
        if (!result.Success)
            return OperationResult(result);
        return CreatedAtAction(nameof(GetReservation), new { id = result.EntityId }, new
        {
            id = result.EntityId,
            alreadyApplied = result.AlreadyApplied
        });
    }

    [HttpPut("reservations/{id:guid}")]
    public async Task<IActionResult> ModifyReservation(
        Guid id,
        [FromBody] ModifyHotelReservationDto dto,
        CancellationToken ct) =>
        OperationResult(await _service.ModifyReservationAsync(
            id,
            new ModifyHotelReservationRequest(
                dto.CheckIn, dto.CheckOut, dto.Adults, dto.Children, dto.RatePlanId),
            ct));

    [HttpPost("reservations/{id:guid}/move")]
    public async Task<IActionResult> MoveReservationRoom(
        Guid id,
        [FromBody] MoveHotelReservationRoomDto dto,
        CancellationToken ct) =>
        OperationResult(await _service.MoveReservationRoomAsync(id, dto.RoomId, ct));

    [HttpGet("reservations/{id:guid}")]
    public async Task<IActionResult> GetReservation(Guid id, CancellationToken ct)
    {
        var reservation = await _db.HotelReservations.AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new
            {
                item.Id,
                item.VenueId,
                item.GuestId,
                item.RoomId,
                item.Status,
                item.CheckIn,
                item.CheckOut,
                item.Adults,
                item.Children,
                item.CurrencyCode,
                item.RoomRate,
                item.RatePlanId,
                item.ReservationGroupId,
                item.RateSnapshotJson,
                item.DepositRequiredAmount,
                item.DepositCollectedAmount,
                item.DepositDueDate,
                item.CancellationFeeAmount,
                item.Balance,
                item.CheckedInAt,
                item.CheckedOutAt,
                item.CancelledAt,
                item.NoShowAt,
                item.CreatedAt,
                Guest = _db.HotelGuests.Where(guest => guest.Id == item.GuestId)
                    .Select(guest => new
                    {
                        guest.FirstName,
                        guest.LastName,
                        guest.Email,
                        guest.Phone
                    })
                    .FirstOrDefault(),
                Folio = _db.GuestFolios.Where(folio => folio.ReservationId == item.Id)
                    .Select(folio => new { folio.Id, folio.CurrencyCode, folio.Balance, folio.Status })
                    .FirstOrDefault()
            })
            .FirstOrDefaultAsync(ct);
        return reservation is null ? NotFound() : Ok(reservation);
    }

    [HttpPost("reservations/{id:guid}/check-in")]
    public async Task<IActionResult> CheckIn(Guid id, CancellationToken ct) =>
        OperationResult(await _service.CheckInAsync(id, ct));

    [HttpPost("reservations/{id:guid}/check-out")]
    public async Task<IActionResult> CheckOut(Guid id, CancellationToken ct) =>
        OperationResult(await _service.CheckOutAsync(id, ct));

    [HttpPost("reservations/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) =>
        OperationResult(await _service.CancelAsync(id, ct));

    [HttpPost("reservations/{id:guid}/no-show")]
    public async Task<IActionResult> NoShow(Guid id, CancellationToken ct) =>
        OperationResult(await _service.MarkNoShowAsync(id, ct));

    [HttpGet("housekeeping")]
    public async Task<IActionResult> ListHousekeepingTasks(
        [FromQuery] Guid venueId,
        [FromQuery] string? status,
        [FromQuery] PageRequest page,
        CancellationToken ct)
    {
        var query = _db.HousekeepingTasks.AsNoTracking()
            .Where(task => task.VenueId == venueId);
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(task => task.Status == status);
        var result = await (
                from task in query
                join room in _db.HotelRooms.AsNoTracking() on task.RoomId equals room.Id
                orderby task.DueAt, room.RoomNumber
                select new
                {
                    task.Id,
                    task.RoomId,
                    room.RoomNumber,
                    task.Status,
                    task.Priority,
                    task.DueAt,
                    task.StartedAt,
                    task.CompletedAt,
                    task.SourceReservationId,
                    task.AssignedTo
                })
            .ToPagedResultAsync(page, ct);
        return Ok(result);
    }

    [HttpPost("housekeeping")]
    public async Task<IActionResult> CreateHousekeepingTask(
        [FromBody] CreateHousekeepingTaskDto dto,
        CancellationToken ct)
    {
        var result = await _service.CreateHousekeepingTaskAsync(
            new CreateHousekeepingTaskRequest(dto.IdempotencyKey, dto.RoomId, dto.Priority, dto.DueAt),
            ct);
        return OperationResult(result);
    }

    [HttpPost("housekeeping/{id:guid}/status")]
    public async Task<IActionResult> ChangeHousekeepingStatus(
        Guid id,
        [FromBody] ChangeHotelStatusDto dto,
        CancellationToken ct) =>
        OperationResult(await _service.ChangeHousekeepingStatusAsync(id, dto.Status, ct));

    private IActionResult OperationResult(HotelPmsOperationResult result)
    {
        if (result.NotFound)
            return NotFound(new { error = result.Error });
        if (result.Invalid)
            return BadRequest(new { error = result.Error });
        if (!result.Success)
            return Conflict(new { error = result.Error });
        return Ok(new { id = result.EntityId, alreadyApplied = result.AlreadyApplied });
    }
}
