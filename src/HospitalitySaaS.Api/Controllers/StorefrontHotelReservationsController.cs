using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Application.Hotel;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public sealed record StorefrontHotelAvailabilityQuery(
    [property: Required] Guid VenueId,
    [property: Required] DateOnly CheckIn,
    [property: Required] DateOnly CheckOut,
    [property: Range(1, 20)] int Adults = 1,
    [property: Range(0, 20)] int Children = 0,
    Guid? RoomTypeId = null,
    Guid? RatePlanId = null);

public sealed record StorefrontCreateHotelReservationDto(
    [property: Required] Guid IdempotencyKey,
    [property: Required] Guid VenueId,
    [property: Required] Guid RoomId,
    [property: Required] DateOnly CheckIn,
    [property: Required] DateOnly CheckOut,
    [property: Range(1, 20)] int Adults = 1,
    [property: Range(0, 20)] int Children = 0,
    Guid? RatePlanId = null);

[ApiController]
[Authorize(Roles = "Customer")]
[Route("api/v1/storefront/hotel-reservations")]
[RequireModuleEntitlement("hotel_pms")]
public sealed class StorefrontHotelReservationsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly HotelPmsService _hotelService;

    public StorefrontHotelReservationsController(
        AppDbContext db,
        ITenantContext tenantContext,
        HotelPmsService hotelService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _hotelService = hotelService;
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

        return Ok(new
        {
            id = result.EntityId,
            status = "Reserved",
            alreadyApplied = result.AlreadyApplied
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
