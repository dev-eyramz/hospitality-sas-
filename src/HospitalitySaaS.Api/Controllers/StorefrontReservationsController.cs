using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Application.Reservations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

public record StorefrontCreateReservationDto(
    [property: Required] Guid VenueId,
    [property: Range(1, 20)] int PartySize,
    [property: Required] DateTimeOffset ReservationTime,
    [property: StringLength(500)] string? Notes);

[ApiController]
[Authorize(Roles = "Customer")]
[Route("api/v1/storefront/reservations")]
[RequireModuleEntitlement("tables_reservations")]
public sealed class StorefrontReservationsController : ControllerBase
{
    private readonly ReservationService _service;

    public StorefrontReservationsController(ReservationService service)
    {
        _service = service;
    }

    private Guid AccountId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await _service.ListForCustomerAsync(AccountId, ct));

    [HttpPost]
    public async Task<IActionResult> Create(StorefrontCreateReservationDto dto, CancellationToken ct)
    {
        var result = await _service.CreateForCustomerAsync(
            AccountId,
            new StorefrontReservationRequest(dto.VenueId, dto.PartySize, dto.ReservationTime, dto.Notes),
            ct);

        return result.Success
            ? Accepted(new { id = result.ReservationId, status = "Requested" })
            : BadRequest(new { error = result.Error });
    }

    [HttpPost("{reservationId:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid reservationId, CancellationToken ct)
    {
        var result = await _service.CancelForCustomerAsync(AccountId, reservationId, ct);
        if (result.Success)
            return NoContent();
        return result.Error == "Reservation not found."
            ? NotFound(new { error = result.Error })
            : Conflict(new { error = result.Error });
    }
}
