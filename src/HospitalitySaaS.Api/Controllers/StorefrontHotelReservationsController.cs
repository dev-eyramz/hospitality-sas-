using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Application.Hotel;
using HospitalitySaaS.Application.Reservations;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public sealed record StorefrontHotelAvailabilityQuery(
    [param: Required] Guid VenueId,
    [param: Required] DateOnly CheckIn,
    [param: Required] DateOnly CheckOut,
    [param: Range(1, 20)] int Adults = 1,
    [param: Range(0, 20)] int Children = 0,
    Guid? RoomTypeId = null,
    Guid? RatePlanId = null);

public sealed record StorefrontCreateHotelReservationDto(
    [param: Required] Guid IdempotencyKey,
    [param: Required] Guid VenueId,
    [param: Required] Guid RoomId,
    [param: Required] DateOnly CheckIn,
    [param: Required] DateOnly CheckOut,
    [param: Range(1, 20)] int Adults = 1,
    [param: Range(0, 20)] int Children = 0,
    Guid? RatePlanId = null,
    BookingCollectionDetails? Collection = null);

[ApiController]
[Authorize(Roles = "Customer")]
[Route("api/v1/storefront/hotel-reservations")]
[RequireModuleEntitlement("hotel_pms")]
public sealed class StorefrontHotelReservationsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly HotelPmsService _hotelService;
    private readonly BookingPaymentService _bookingPayments;

    public StorefrontHotelReservationsController(
        AppDbContext db,
        ITenantContext tenantContext,
        HotelPmsService hotelService,
        BookingPaymentService bookingPayments)
    {
        _db = db;
        _tenantContext = tenantContext;
        _hotelService = hotelService;
        _bookingPayments = bookingPayments;
    }

    private Guid AccountId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("availability")]
    public async Task<IActionResult> Availability(
        [FromQuery] StorefrontHotelAvailabilityQuery query,
        CancellationToken ct)
    {
        try
        {
            var rooms = await _hotelService.GetAvailabilityAsync(
                query.VenueId, query.RoomTypeId, query.CheckIn, query.CheckOut,
                query.Adults, query.Children, ct, query.RatePlanId);
            return Ok(rooms.Where(room => room.RoomId != Guid.Empty && !room.IsOverbookedSlot));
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

    [HttpGet("payment-options")]
    public async Task<IActionResult> BookingPaymentOptions(CancellationToken ct)
    {
        var options = await _bookingPayments.GetCollectionOptionsAsync(ct);
        return options is null
            ? BadRequest(new { error = "No tenant was resolved for this request." })
            : Ok(options);
    }

    [HttpPost("payment-attempts/{attemptId:guid}/refresh")]
    public async Task<IActionResult> RefreshPaymentAttempt(Guid attemptId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return NotFound();
        var attempt = await _db.BookingPaymentAttempts.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == attemptId && item.TenantId == tenantId, ct);
        if (attempt?.HotelReservationId is not Guid reservationId
            || !await _db.HotelReservations.AsNoTracking()
                .Where(reservation => reservation.Id == reservationId && reservation.TenantId == tenantId)
                .Join(_db.HotelGuests.AsNoTracking(), reservation => reservation.GuestId, guest => guest.Id,
                    (reservation, guest) => guest)
                .AnyAsync(guest => guest.CustomerAccountId == AccountId, ct))
            return NotFound();
        var result = await _bookingPayments.RefreshPaymentAttemptStatusAsync(attemptId, ct);
        return result.Success
            ? Ok(new { status = result.Status, bookingId = result.BookingId })
            : Conflict(new { error = result.Error });
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return NotFound();

        var reservations =
            from reservation in _db.HotelReservations.AsNoTracking()
            join guest in _db.HotelGuests.AsNoTracking() on reservation.GuestId equals guest.Id
            join room in _db.HotelRooms.AsNoTracking() on reservation.RoomId equals room.Id into rooms
            from room in rooms.DefaultIfEmpty()
            join roomType in _db.RoomTypes.AsNoTracking() on reservation.RoomTypeId equals roomType.Id into roomTypes
            from roomType in roomTypes.DefaultIfEmpty()
            where reservation.TenantId == tenantId && guest.CustomerAccountId == AccountId
            orderby reservation.CheckIn descending
            select new
            {
                reservation.Id,
                reservation.VenueId,
                reservation.Status,
                reservation.CheckIn,
                reservation.CheckOut,
                reservation.Adults,
                reservation.Children,
                reservation.CurrencyCode,
                reservation.RoomRate,
                reservation.DepositRequiredAmount,
                reservation.DepositCollectedAmount,
                reservation.Balance,
                RoomNumber = room == null ? null : room.RoomNumber,
                RoomTypeName = roomType == null ? null : roomType.Name
            };

        return Ok(await reservations.ToListAsync(ct));
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] StorefrontCreateHotelReservationDto dto,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return BadRequest(new { error = "No tenant resolved for this request." });
        if (dto.IdempotencyKey == Guid.Empty || dto.VenueId == Guid.Empty || dto.RoomId == Guid.Empty ||
            dto.CheckOut <= dto.CheckIn || dto.Adults < 1 || dto.Children < 0)
            return BadRequest(new { error = "Room, stay dates, guest counts, and idempotency key are required." });

        var account = await _db.CustomerAccounts.FirstOrDefaultAsync(
            item => item.Id == AccountId && item.TenantId == tenantId, ct);
        if (account is null || account.Status != CustomerAccountStatus.Approved || !account.IsActive)
            return Forbid();

        var guest = await _db.HotelGuests.FirstOrDefaultAsync(
            item => item.TenantId == tenantId && item.CustomerAccountId == account.Id, ct);
        if (guest is null)
        {
            var (firstName, lastName) = GuestName(account);
            var guestResult = await _hotelService.CreateGuestAsync(new CreateHotelGuestRequest(
                account.Id,
                firstName,
                lastName,
                account.Email,
                account.Phone,
                null,
                null,
                null,
                account.Id), ct);
            if (!guestResult.Success || guestResult.EntityId is not Guid guestId)
                return Conflict(new { error = guestResult.Error ?? "Could not create the hotel guest profile." });

            guest = await _db.HotelGuests.FirstOrDefaultAsync(
                item => item.Id == guestId && item.TenantId == tenantId, ct);
            if (guest is null)
                return Conflict(new { error = "The hotel guest profile could not be loaded after creation." });
        }

        var result = await _hotelService.CreateReservationAsync(new CreateHotelReservationRequest(
            dto.IdempotencyKey,
            dto.VenueId,
            guest.Id,
            dto.RoomId,
            dto.CheckIn,
            dto.CheckOut,
            dto.Adults,
            dto.Children,
            dto.RatePlanId), ct);

        if (!result.Success)
        {
            if (result.NotFound) return NotFound(new { error = result.Error });
            if (result.Invalid) return BadRequest(new { error = result.Error });
            return Conflict(new { error = result.Error });
        }

        if (result.EntityId is not Guid reservationId)
            return Conflict(new { error = "Hotel reservation could not be loaded after creation." });
        var collection = dto.Collection is null
            ? null
            : dto.Collection with { Email = dto.Collection.Email ?? account.Email };
        var payment = await _bookingPayments.StartHotelDepositPaymentAsync(reservationId, collection, ct);
        if (!payment.Success)
            return Conflict(new { error = payment.Error, reservationId, status = payment.Status });

        return Ok(new
        {
            id = reservationId,
            status = payment.Status,
            alreadyApplied = result.AlreadyApplied,
            depositAmount = payment.Amount,
            currency = payment.Currency,
            paymentAttemptId = payment.PaymentAttemptId,
            clientSecret = payment.ClientSecret,
            redirectHtml = payment.RedirectHtml
        });
    }

    private static (string FirstName, string LastName) GuestName(CustomerAccount account)
    {
        if (account.EntityType == CustomerEntityType.Individual)
            return (account.FirstName ?? "Customer", account.LastName ?? "Guest");

        var adminParts = (account.AdminName ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (adminParts.Length > 1)
            return (adminParts[0], string.Join(' ', adminParts.Skip(1)));
        return (adminParts.FirstOrDefault() ?? "Customer", account.TeamName ?? "Guest");
    }
}
