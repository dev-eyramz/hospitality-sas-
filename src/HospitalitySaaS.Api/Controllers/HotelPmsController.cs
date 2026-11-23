using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Hotel;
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

public sealed record CreateRoomTypeDto(
    Guid IdempotencyKey,
    Guid VenueId,
    string Name,
    decimal BaseRate,
    int Capacity);

public sealed record CreateHotelRoomDto(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid RoomTypeId,
    string RoomNumber,
    string? Floor,
    string InitialStatus);

public sealed record CreateHotelReservationDto(
    Guid IdempotencyKey,
    Guid VenueId,
    Guid GuestId,
    Guid RoomId,
    DateOnly CheckIn,
    DateOnly CheckOut,
    int Adults,
    int Children);

public sealed record CreateHousekeepingTaskDto(
    Guid IdempotencyKey,
    Guid RoomId,
    string Priority,
    DateTimeOffset? DueAt);

public sealed record ChangeHotelStatusDto(string Status);

[ApiController]
[Authorize(Roles = "Owner,Manager")]
[Route("api/v1/hotel")]
public sealed class HotelPmsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly HotelPmsService _service;

    public HotelPmsController(AppDbContext db, HotelPmsService service)
    {
        _db = db;
        _service = service;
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
                dto.IdempotencyKey, dto.VenueId, dto.Name, dto.BaseRate, dto.Capacity),
            ct);
        return OperationResult(result);
    }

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
                    room.Status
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
                dto.InitialStatus),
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
        CancellationToken ct = default)
    {
        try
        {
            return Ok(await _service.GetAvailabilityAsync(
                venueId, roomTypeId, checkIn, checkOut, adults, children, ct));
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
        var query = _db.HotelGuests.AsNoTracking();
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
                guest.CreatedAt
            })
            .ToPagedResultAsync(page ?? new PageRequest(), ct);
        return Ok(result);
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
                dto.Children),
            ct);
        if (!result.Success)
            return OperationResult(result);
        return CreatedAtAction(nameof(GetReservation), new { id = result.EntityId }, new
        {
            id = result.EntityId,
            alreadyApplied = result.AlreadyApplied
        });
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
                item.Status,
                item.CheckIn,
                item.CheckOut,
                item.Adults,
                item.Children,
                item.CurrencyCode,
                item.RoomRate,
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
