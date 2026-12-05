using System.Security.Claims;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Application.Hotel;
using HospitalitySaaS.Application.Reservations;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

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

public sealed record CreateHotelCorporateAccountDto(
    string Code,
    string Name,
    string? BillingEmail,
    Guid? CustomerId = null);
public sealed record SetHotelCorporateFinanceCustomerDto(Guid? CustomerId);
public sealed record UpdateHotelGuestProfileDto(string PreferencesJson, Guid? CorporateAccountId);
public sealed record MergeHotelGuestsDto(Guid TargetGuestId);

public sealed record CreateRoomTypeDto(
    Guid IdempotencyKey,
    Guid VenueId,
    string Name,
    decimal BaseRate,
    int Capacity,
    IReadOnlyList<string>? Amenities = null,
    int OverbookingLimitPercent = 0);

public sealed record UpdateRoomTypeDto(
    string Name,
    decimal BaseRate,
    int Capacity,
    bool IsActive,
    IReadOnlyList<string>? Amenities = null,
    int OverbookingLimitPercent = 0);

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
    Guid? RoomId,
    DateOnly CheckIn,
    DateOnly CheckOut,
    int Adults,
    int Children,
    Guid? RatePlanId = null,
    Guid? ReservationGroupId = null,
    Guid? RoomTypeId = null,
    BookingCollectionDetails? Collection = null);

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
public sealed record UpdateHotelSeasonalRateDto(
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
public sealed record CreateHotelFolioWindowDto(string Name);
public sealed record CollectHotelDepositDto(
    Guid IdempotencyKey,
    decimal Amount,
    Guid AssetAccountId,
    Guid DepositLiabilityChargeCodeId,
    string PaymentMethod);
public sealed record CollectHotelFolioPaymentDto(
    Guid FolioWindowId,
    Guid IdempotencyKey,
    decimal Amount,
    Guid AssetAccountId,
    string PaymentMethod);
public sealed record ApplyHotelDepositDto(Guid PaymentId, Guid IdempotencyKey, decimal Amount);
public sealed record RefundHotelFolioPaymentDto(
    Guid IdempotencyKey,
    decimal Amount,
    Guid AssetAccountId,
    string Reason);
public sealed record RequestHotelFolioAdjustmentDto(
    string ActionType,
    Guid? FolioWindowId,
    Guid? ChargeCodeId,
    Guid? ChargeId,
    Guid IdempotencyKey,
    decimal Amount,
    string Description,
    string Reason);
public sealed record DecideHotelFolioAdjustmentDto(bool Approve, string? DecisionReason);
public sealed record SettleHotelFolioToCityLedgerDto(Guid IdempotencyKey, DateOnly? DueDate);
public sealed record CloseHotelFolioDto(Guid IdempotencyKey);
public sealed record PostHotelFolioChargeDto(
    Guid FolioWindowId,
    Guid ChargeCodeId,
    Guid IdempotencyKey,
    string Description,
    decimal Amount,
    DateOnly BusinessDate,
    string? AdjustmentReason);
public sealed record TransferHotelFolioChargeDto(
    Guid ToWindowId,
    Guid IdempotencyKey,
    string Reason);
public sealed record CloseHotelNightAuditDto(Guid IdempotencyKey);

[ApiController]
[Authorize(Roles = "Owner,Manager,FrontDesk,Housekeeping,Finance")]
[Route("api/v1/hotel")]
[RequireModuleEntitlement("hotel_pms")]
public sealed class HotelPmsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly HotelPmsService _service;
    private readonly HotelPropertySetupService _propertySetupService;
    private readonly HotelGuestProfileService _guestProfileService;
    private readonly HotelReservationGroupService _reservationGroupService;
    private readonly HotelFolioService _folioService;
    private readonly HotelDepositAccountingService _depositAccountingService;
    private readonly HotelNightAuditService _nightAuditService;
    private readonly BookingPaymentService _bookingPayments;
    private readonly HotelPmsReportService _reportService;
    private readonly FileUploadService _fileUploadService;
    private readonly TenantStorageQuotaService _storageQuota;

    public HotelPmsController(
        AppDbContext db,
        HotelPmsService service,
        HotelPropertySetupService propertySetupService,
        HotelGuestProfileService guestProfileService,
        HotelReservationGroupService reservationGroupService,
        HotelFolioService folioService,
        HotelDepositAccountingService depositAccountingService,
        HotelNightAuditService nightAuditService,
        BookingPaymentService bookingPayments,
        HotelPmsReportService reportService,
        FileUploadService fileUploadService,
        TenantStorageQuotaService storageQuota)
    {
        _db = db;
        _service = service;
        _propertySetupService = propertySetupService;
        _guestProfileService = guestProfileService;
        _reservationGroupService = reservationGroupService;
        _folioService = folioService;
        _depositAccountingService = depositAccountingService;
        _nightAuditService = nightAuditService;
        _bookingPayments = bookingPayments;
        _reportService = reportService;
        _fileUploadService = fileUploadService;
        _storageQuota = storageQuota;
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
                type.OverbookingLimitPercent,
                type.AmenitiesJson,
                type.IsActive
            })
            .ToListAsync(ct);
        return Ok(roomTypes);
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost("room-types")]
    public async Task<IActionResult> CreateRoomType(
        [FromBody] CreateRoomTypeDto dto,
        CancellationToken ct)
    {
        var result = await _service.CreateRoomTypeAsync(
            new CreateRoomTypeRequest(
                dto.IdempotencyKey, dto.VenueId, dto.Name, dto.BaseRate, dto.Capacity, dto.Amenities, dto.OverbookingLimitPercent),
            ct);
        return OperationResult(result);
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPut("room-types/{id:guid}")]
    public async Task<IActionResult> UpdateRoomType(
        Guid id,
        [FromBody] UpdateRoomTypeDto dto,
        CancellationToken ct) =>
        OperationResult(await _service.UpdateRoomTypeAsync(
            id,
            new UpdateRoomTypeRequest(dto.Name, dto.BaseRate, dto.Capacity, dto.IsActive, dto.Amenities, dto.OverbookingLimitPercent),
            ct));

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

    [Authorize(Roles = "Owner,Manager")]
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

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost("seasonal-rates")]
    public async Task<IActionResult> CreateSeasonalRate(
        [FromBody] CreateHotelSeasonalRateDto dto,
        CancellationToken ct) =>
        OperationResult(await _propertySetupService.CreateSeasonalRateAsync(
            new CreateHotelSeasonalRateRequest(
                dto.RatePlanId, dto.RoomTypeId, dto.EffectiveFrom, dto.EffectiveTo,
                dto.NightlyRate, dto.MinimumNights),
            ct));

    [Authorize(Roles = "Owner,Manager")]
    [HttpPut("seasonal-rates/{id:guid}")]
    public async Task<IActionResult> UpdateSeasonalRate(
        Guid id,
        [FromBody] UpdateHotelSeasonalRateDto dto,
        CancellationToken ct) =>
        OperationResult(await _propertySetupService.UpdateSeasonalRateAsync(
            id,
            new UpdateHotelSeasonalRateRequest(
                dto.RoomTypeId, dto.EffectiveFrom, dto.EffectiveTo,
                dto.NightlyRate, dto.MinimumNights),
            ct));

    [Authorize(Roles = "Owner,Manager")]
    [HttpDelete("seasonal-rates/{id:guid}")]
    public async Task<IActionResult> DeleteSeasonalRate(Guid id, CancellationToken ct) =>
        OperationResult(await _propertySetupService.DeleteSeasonalRateAsync(id, ct));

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

    [HttpGet("deposit-accounting")]
    public async Task<IActionResult> GetDepositAccountingMapping(Guid venueId, CancellationToken ct)
    {
        var setup = await _depositAccountingService.GetSetupAsync(venueId, ct);
        return Ok(setup);
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPut("deposit-accounting")]
    public async Task<IActionResult> SaveDepositAccountingMapping(
        [FromBody] SaveHotelDepositAccountingMappingRequest request,
        CancellationToken ct)
    {
        var result = await _depositAccountingService.SaveMappingAsync(request, ct);
        return result.Success
            ? Ok(result.Mapping)
            : BadRequest(new { error = result.Error });
    }

    [Authorize(Roles = "Owner,Manager")]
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

    [Authorize(Roles = "Owner,Manager")]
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
                    room.FeaturesJson,
                    room.PhotoUrl
                })
            .ToListAsync(ct);
        return Ok(rooms);
    }

    [Authorize(Roles = "Owner,Manager")]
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

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost("rooms/{id:guid}/photos")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadRoomPhoto(Guid id, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "No file was uploaded." });

        var room = await _db.HotelRooms.FirstOrDefaultAsync(candidate => candidate.Id == id, ct);
        if (room is null)
            return NotFound();

        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        Guid? uploadedBy = Guid.TryParse(userIdValue, out var userId) ? userId : null;
        await using var stream = file.OpenReadStream();
        var result = await _fileUploadService.UploadAsync(
            uploadedBy, file.FileName, file.ContentType, file.Length, stream, ct);
        if (!result.Success)
            return result.QuotaExceeded
                ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.Error })
                : BadRequest(new { error = result.Error });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(room.TenantId, ct);
        room.PhotoUrl = result.Url;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(new { photoUrl = result.Url });
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpDelete("rooms/{id:guid}/photos")]
    public async Task<IActionResult> DeleteRoomPhoto(Guid id, CancellationToken ct)
    {
        var room = await _db.HotelRooms.FirstOrDefaultAsync(candidate => candidate.Id == id, ct);
        if (room is null)
            return NotFound();

        room.PhotoUrl = null;
        await _db.SaveChangesAsync(ct);
        return NoContent();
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
                account.BillingEmail,
                account.CustomerId
            })
            .ToListAsync(ct);
        return Ok(accounts);
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost("corporate-accounts")]
    public async Task<IActionResult> CreateCorporateAccount(
        [FromBody] CreateHotelCorporateAccountDto dto,
        CancellationToken ct) =>
        OperationResult(await _guestProfileService.CreateCorporateAccountAsync(
            new CreateHotelCorporateAccountRequest(dto.Code, dto.Name, dto.BillingEmail, dto.CustomerId), ct));

    [Authorize(Roles = "Owner,Manager")]
    [HttpPut("corporate-accounts/{id:guid}/finance-customer")]
    public async Task<IActionResult> SetCorporateFinanceCustomer(
        Guid id,
        [FromBody] SetHotelCorporateFinanceCustomerDto dto,
        CancellationToken ct) =>
        OperationResult(await _guestProfileService.SetCorporateFinanceCustomerAsync(id, dto.CustomerId, ct));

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
                reservation.RoomTypeId,
                RoomTypeName = _db.RoomTypes
                    .Where(type => type.Id == (reservation.RoomTypeId ?? _db.HotelRooms.Where(room => room.Id == reservation.RoomId).Select(room => (Guid?)room.RoomTypeId).FirstOrDefault()))
                    .Select(type => type.Name)
                    .FirstOrDefault(),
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
                FolioId = _db.GuestFolios
                    .Where(folio => folio.ReservationId == reservation.Id)
                    .Select(folio => (Guid?)folio.Id)
                    .FirstOrDefault(),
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
                dto.ReservationGroupId,
                dto.RoomTypeId),
            ct);
        if (!result.Success)
            return OperationResult(result);
        if (result.EntityId is not Guid reservationId)
            return Conflict(new { error = "Hotel reservation could not be loaded after creation." });
        var payment = await _bookingPayments.StartHotelDepositPaymentAsync(reservationId, dto.Collection, ct);
        if (!payment.Success)
            return Conflict(new { error = payment.Error, reservationId, status = payment.Status });
        return CreatedAtAction(nameof(GetReservation), new { id = result.EntityId }, new
        {
            id = result.EntityId,
            alreadyApplied = result.AlreadyApplied,
            status = payment.Status,
            depositAmount = payment.Amount,
            currency = payment.Currency,
            paymentAttemptId = payment.PaymentAttemptId,
            clientSecret = payment.ClientSecret,
            redirectHtml = payment.RedirectHtml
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

    [HttpGet("payment-options")]
    public async Task<IActionResult> BookingPaymentOptions(CancellationToken ct)
    {
        var options = await _bookingPayments.GetCollectionOptionsAsync(ct);
        return options is null
            ? BadRequest(new { error = "No tenant was resolved for this request." })
            : Ok(options);
    }

    [HttpPost("reservations/payment-attempts/{attemptId:guid}/refresh")]
    public async Task<IActionResult> RefreshPaymentAttempt(Guid attemptId, CancellationToken ct)
    {
        var attempt = await _db.BookingPaymentAttempts.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == attemptId
                && item.BookingType == BookingPaymentType.HotelReservation, ct);
        if (attempt is null)
            return NotFound();
        var result = await _bookingPayments.RefreshPaymentAttemptStatusAsync(attemptId, ct);
        return result.Success
            ? Ok(new { status = result.Status, bookingId = result.BookingId })
            : Conflict(new { error = result.Error });
    }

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
                item.RoomTypeId,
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

    [HttpPost("reservations/{id:guid}/deposit")]
    public async Task<IActionResult> CollectDeposit(
        Guid id,
        [FromBody] CollectHotelDepositDto dto,
        CancellationToken ct) =>
        FolioOperationResult(await _folioService.CollectDepositAsync(
            new CollectHotelDepositRequest(
                id, dto.IdempotencyKey, dto.Amount, dto.AssetAccountId,
                dto.DepositLiabilityChargeCodeId, dto.PaymentMethod),
            ct));

    [HttpGet("folios/{folioId:guid}/windows")]
    public async Task<IActionResult> ListFolioWindows(Guid folioId, CancellationToken ct) =>
        Ok(await _folioService.ListWindowsAsync(folioId, ct));

    [HttpGet("folios/{folioId:guid}")]
    public async Task<IActionResult> GetFolio(Guid folioId, CancellationToken ct)
    {
        var folio = await _folioService.GetFolioDetailsAsync(folioId, ct);
        return folio is null ? NotFound(new { error = "Guest folio not found." }) : Ok(folio);
    }

    [HttpPost("folios/{folioId:guid}/windows")]
    public async Task<IActionResult> CreateFolioWindow(
        Guid folioId,
        [FromBody] CreateHotelFolioWindowDto dto,
        CancellationToken ct) =>
        FolioOperationResult(await _folioService.CreateWindowAsync(
            new CreateHotelFolioWindowRequest(folioId, dto.Name), ct));

    [HttpPost("folios/{folioId:guid}/charges")]
    public async Task<IActionResult> PostFolioCharge(
        Guid folioId,
        [FromBody] PostHotelFolioChargeDto dto,
        CancellationToken ct) =>
        FolioOperationResult(await _folioService.PostChargeAsync(
            new PostHotelFolioChargeRequest(
                folioId, dto.FolioWindowId, dto.ChargeCodeId, dto.IdempotencyKey,
                dto.Description, dto.Amount, dto.BusinessDate, dto.AdjustmentReason),
            ct));

    [HttpPost("folios/{folioId:guid}/payments")]
    public async Task<IActionResult> CollectFolioPayment(
        Guid folioId,
        [FromBody] CollectHotelFolioPaymentDto dto,
        CancellationToken ct) =>
        FolioOperationResult(await _folioService.CollectPaymentAsync(
            new CollectHotelFolioPaymentRequest(
                folioId, dto.FolioWindowId, dto.IdempotencyKey, dto.Amount,
                dto.AssetAccountId, dto.PaymentMethod),
            ct));

    [HttpPost("folios/{folioId:guid}/deposit-applications")]
    public async Task<IActionResult> ApplyDeposit(
        Guid folioId,
        [FromBody] ApplyHotelDepositDto dto,
        CancellationToken ct) =>
        FolioOperationResult(await _folioService.ApplyDepositAsync(
            new ApplyHotelDepositRequest(folioId, dto.PaymentId, dto.IdempotencyKey, dto.Amount), ct));

    [HttpPost("folio-payments/{paymentId:guid}/refund")]
    public async Task<IActionResult> RefundFolioPayment(
        Guid paymentId,
        [FromBody] RefundHotelFolioPaymentDto dto,
        CancellationToken ct) =>
        FolioOperationResult(await _folioService.RefundPaymentAsync(
            new RefundHotelFolioPaymentRequest(
                paymentId, dto.IdempotencyKey, dto.Amount, dto.AssetAccountId, dto.Reason), ct));

    [HttpPost("folios/{folioId:guid}/adjustment-requests")]
    public async Task<IActionResult> RequestFolioAdjustment(
        Guid folioId,
        [FromBody] RequestHotelFolioAdjustmentDto dto,
        CancellationToken ct)
    {
        var actorId = CurrentActorId();
        if (actorId is null)
            return Unauthorized(new { error = "An authenticated PMS user is required." });
        return FolioOperationResult(await _folioService.RequestAdjustmentAsync(
            new RequestHotelFolioAdjustmentRequest(
                folioId, dto.ActionType, dto.FolioWindowId, dto.ChargeCodeId, dto.ChargeId,
                dto.IdempotencyKey, dto.Amount, dto.Description, dto.Reason, actorId.Value), ct));
    }

    [HttpPost("adjustment-requests/{requestId:guid}/decision")]
    public async Task<IActionResult> DecideFolioAdjustment(
        Guid requestId,
        [FromBody] DecideHotelFolioAdjustmentDto dto,
        CancellationToken ct)
    {
        var actorId = CurrentActorId();
        if (actorId is null)
            return Unauthorized(new { error = "An authenticated PMS user is required." });
        return FolioOperationResult(await _folioService.DecideAdjustmentAsync(
            new DecideHotelFolioAdjustmentRequest(
                requestId, dto.Approve, dto.DecisionReason, actorId.Value), ct));
    }

    [HttpPost("folios/{folioId:guid}/city-ledger-settlement")]
    public async Task<IActionResult> SettleFolioToCityLedger(
        Guid folioId,
        [FromBody] SettleHotelFolioToCityLedgerDto dto,
        CancellationToken ct)
    {
        var actorId = CurrentActorId();
        if (actorId is null)
            return Unauthorized(new { error = "An authenticated PMS user is required." });
        return FolioOperationResult(await _folioService.SettleToCityLedgerAsync(
            new SettleHotelFolioToCityLedgerRequest(
                folioId, dto.IdempotencyKey, dto.DueDate, actorId.Value), ct));
    }

    [HttpPost("folios/{folioId:guid}/close")]
    public async Task<IActionResult> CloseFolio(
        Guid folioId,
        [FromBody] CloseHotelFolioDto dto,
        CancellationToken ct)
    {
        var actorId = CurrentActorId();
        if (actorId is null)
            return Unauthorized(new { error = "An authenticated PMS user is required." });
        return FolioOperationResult(await _folioService.CloseSettledFolioAsync(
            new CloseHotelFolioRequest(folioId, dto.IdempotencyKey, actorId.Value), ct));
    }

    [HttpPost("folio-charges/{chargeId:guid}/transfer")]
    public async Task<IActionResult> TransferFolioCharge(
        Guid chargeId,
        [FromBody] TransferHotelFolioChargeDto dto,
        CancellationToken ct) =>
        FolioOperationResult(await _folioService.TransferChargeAsync(
            new TransferHotelFolioChargeRequest(
                chargeId, dto.ToWindowId, dto.IdempotencyKey, dto.Reason), ct));

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet("reports/occupancy")]
    public async Task<IActionResult> OccupancyReport(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
    {
        if (to < from)
            return BadRequest(new { error = "to must not be earlier than from." });
        return Ok(await _reportService.GetOccupancyAsync(venueId, from, to, ct));
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet("reports/arrivals-departures")]
    public async Task<IActionResult> ArrivalsAndDeparturesReport(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly businessDate,
        CancellationToken ct) =>
        Ok(await _reportService.GetArrivalsAndDeparturesAsync(venueId, businessDate, ct));

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet("reports/in-house")]
    public async Task<IActionResult> InHouseReport(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly businessDate,
        CancellationToken ct) =>
        Ok(await _reportService.GetInHouseAsync(venueId, businessDate, ct));

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet("reports/revenue-by-charge-code")]
    public async Task<IActionResult> RevenueByChargeCodeReport(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
    {
        if (to < from)
            return BadRequest(new { error = "to must not be earlier than from." });
        return Ok(await _reportService.GetRevenueByChargeCodeAsync(venueId, from, to, ct));
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet("reports/cancellations-no-shows")]
    public async Task<IActionResult> CancellationAndNoShowReport(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
    {
        if (to < from)
            return BadRequest(new { error = "to must not be earlier than from." });
        try
        {
            return Ok(await _reportService.GetCancellationAndNoShowAsync(venueId, from, to, ct));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet("reports/housekeeping-productivity")]
    public async Task<IActionResult> HousekeepingProductivityReport(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
    {
        if (to < from)
            return BadRequest(new { error = "to must not be earlier than from." });
        try
        {
            return Ok(await _reportService.GetHousekeepingProductivityAsync(venueId, from, to, ct));
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet("reports/flash")]
    public async Task<IActionResult> ManagerFlashReport(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly businessDate,
        CancellationToken ct)
    {
        var report = await _reportService.GetFlashReportAsync(venueId, businessDate, ct);
        return report is null ? NotFound(new { error = "No closed night-audit report exists for that business date." }) : Ok(report);
    }

    [HttpGet("night-audits")]
    public async Task<IActionResult> ListNightAudits(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        CancellationToken ct)
    {
        if (from is not null && to is not null && to < from)
            return BadRequest(new { error = "to must not be earlier than from." });
        var audits = _db.HotelNightAudits.AsNoTracking()
            .Where(audit => audit.VenueId == venueId);
        if (from is not null)
            audits = audits.Where(audit => audit.BusinessDate >= from);
        if (to is not null)
            audits = audits.Where(audit => audit.BusinessDate <= to);
        return Ok(await audits.OrderByDescending(audit => audit.BusinessDate)
            .Select(audit => new
            {
                audit.Id,
                audit.VenueId,
                audit.BusinessDate,
                audit.Status,
                audit.JournalEntryId,
                audit.ReportSnapshotJson,
                audit.ClosedAt,
                audit.ClosedByUserId
            })
            .ToListAsync(ct));
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost("night-audits/close")]
    public async Task<IActionResult> CloseNightAudit(
        [FromQuery] Guid venueId,
        [FromQuery] DateOnly businessDate,
        [FromBody] CloseHotelNightAuditDto dto,
        CancellationToken ct)
    {
        var actorId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedActorId)
            ? parsedActorId
            : (Guid?)null;
        return NightAuditOperationResult(await _nightAuditService.CloseAsync(
            venueId, businessDate, dto.IdempotencyKey, actorId, ct));
    }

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

    private IActionResult FolioOperationResult(HotelFolioOperationResult result)
    {
        if (result.NotFound)
            return NotFound(new { error = result.Error });
        if (result.Invalid)
            return BadRequest(new { error = result.Error });
        if (!result.Success)
            return Conflict(new { error = result.Error });
        return Ok(new { id = result.Id, alreadyApplied = result.AlreadyApplied });
    }

    private Guid? CurrentActorId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)
            ? actorId
            : null;

    private IActionResult NightAuditOperationResult(HotelNightAuditOperationResult result)
    {
        if (result.NotFound)
            return NotFound(new { error = result.Error });
        if (result.Invalid)
            return BadRequest(new { error = result.Error });
        if (!result.Success)
            return Conflict(new { error = result.Error });
        return Ok(new { id = result.AuditId, alreadyApplied = result.AlreadyApplied });
    }
}
