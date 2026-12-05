using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Application.Reservations;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record StorefrontCreateReservationDto(
    [param: Required] Guid VenueId,
    [param: Range(1, 20)] int PartySize,
    [param: Required] DateTimeOffset ReservationTime,
    [param: StringLength(500)] string? Notes,
    Guid? DiningTableId = null,
    Guid? ServicePackageId = null,
    BookingCollectionDetails? Collection = null);

public record StorefrontTableAvailabilityQuery(
    [param: Required] Guid VenueId,
    [param: Range(1, 20)] int PartySize,
    [param: Required] DateTimeOffset ReservationTime);

[ApiController]
[Authorize(Roles = "Customer")]
[Route("api/v1/storefront/reservations")]
[RequireModuleEntitlement("tables_reservations")]
public sealed class StorefrontReservationsController : ControllerBase
{
    private readonly ReservationService _service;
    private readonly BookingPaymentService _bookingPayments;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public StorefrontReservationsController(
        ReservationService service,
        BookingPaymentService bookingPayments,
        AppDbContext db,
        ITenantContext tenantContext)
    {
        _service = service;
        _bookingPayments = bookingPayments;
        _db = db;
        _tenantContext = tenantContext;
    }

    private Guid AccountId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await _service.ListForCustomerAsync(AccountId, ct));

    [HttpGet("packages")]
    public async Task<IActionResult> Packages([FromQuery] Guid venueId, CancellationToken ct) =>
        Ok(await _bookingPayments.ListPackagesAsync(venueId, activeOnly: true, ct));

    [HttpGet("payment-options")]
    public async Task<IActionResult> BookingPaymentOptions(CancellationToken ct)
    {
        var options = await _bookingPayments.GetCollectionOptionsAsync(ct);
        return options is null
            ? BadRequest(new { error = "No tenant was resolved for this request." })
            : Ok(options);
    }

    [HttpGet("payment-settings")]
    public async Task<IActionResult> BookingPaymentSettings(CancellationToken ct) =>
        Ok(await _bookingPayments.GetSettingsAsync(ct));

    [HttpPost("payment-attempts/{attemptId:guid}/refresh")]
    public async Task<IActionResult> RefreshPaymentAttempt(Guid attemptId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return NotFound();
        var attempt = await _db.BookingPaymentAttempts.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == attemptId && item.TenantId == tenantId, ct);
        if (attempt?.ReservationId is not Guid reservationId
            || !await _db.Reservations.AsNoTracking().AnyAsync(item =>
                item.Id == reservationId && item.CustomerAccountId == AccountId, ct))
            return NotFound();
        var result = await _bookingPayments.RefreshPaymentAttemptStatusAsync(attemptId, ct);
        return result.Success
            ? Ok(new { status = result.Status, bookingId = result.BookingId })
            : Conflict(new { error = result.Error });
    }

    [HttpGet("availability/tables")]
    public async Task<IActionResult> AvailableTables(
        [FromQuery] StorefrontTableAvailabilityQuery query,
        CancellationToken ct)
    {
        try
        {
            return Ok(await _service.GetAvailableDiningTablesAsync(
                query.VenueId, query.PartySize, query.ReservationTime, ct));
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
    }

    [HttpPost]
    public async Task<IActionResult> Create(StorefrontCreateReservationDto dto, CancellationToken ct)
    {
        var result = await _service.CreateForCustomerAsync(
            AccountId,
            new StorefrontReservationRequest(
                dto.VenueId, dto.PartySize, dto.ReservationTime, dto.Notes, dto.DiningTableId),
            ct);

        if (!result.Success || result.ReservationId is not Guid reservationId)
            return result.Error?.Contains("not available", StringComparison.OrdinalIgnoreCase) == true
                ? Conflict(new { error = result.Error })
                : BadRequest(new { error = result.Error });

        var payment = await _bookingPayments.StartTableReservationPaymentAsync(
            reservationId, dto.ServicePackageId, dto.Collection, ct);
        if (!payment.Success)
            return Conflict(new { error = payment.Error, reservationId, status = payment.Status });

        return Accepted(new
        {
            id = reservationId,
            status = payment.Status,
            depositAmount = payment.Amount,
            currency = payment.Currency,
            paymentAttemptId = payment.PaymentAttemptId,
            clientSecret = payment.ClientSecret,
            redirectHtml = payment.RedirectHtml
        });
    }

    [HttpPost("{reservationId:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid reservationId, CancellationToken ct)
    {
        var result = await _service.CancelForCustomerAsync(AccountId, reservationId, ct);
        if (result.Success)
            return string.IsNullOrWhiteSpace(result.Error)
                ? NoContent()
                : Ok(new { refundWarning = result.Error });
        return result.Error == "Reservation not found."
            ? NotFound(new { error = result.Error })
            : Conflict(new { error = result.Error });
    }
}
