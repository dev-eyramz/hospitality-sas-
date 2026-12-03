using System.ComponentModel.DataAnnotations;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Deliveries;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record CreateDeliveryDto(
    Guid OrderId,
    Guid VenueId,
    string? DeliveryAddress,
    [property: Range(-90, 90)] decimal? Latitude,
    [property: Range(-180, 180)] decimal? Longitude,
    Guid? RiderId = null);
public record AssignDriverDto(Guid DriverId);
public record UpdateDeliveryStatusDto(string Status, string? DriverNotes);

[ApiController]
[Route("api/v1/deliveries")]
[RequireModuleEntitlement("delivery_fulfillment")]
public class DeliveriesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly DeliveryService _service;
    private readonly DeliveryRiderService _riderService;

    public DeliveriesController(AppDbContext db, DeliveryService service, DeliveryRiderService riderService)
    {
        _db = db;
        _service = service;
        _riderService = riderService;
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid venueId,
        [FromQuery] string? status,
        [FromQuery] Guid? driverId,
        [FromQuery] PageRequest page,
        CancellationToken ct)
    {
        var query = _db.Deliveries.AsNoTracking()
            .Include(d => d.Order)
            .Include(d => d.AssignedDriver)
            .Include(d => d.AssignedRider)
            .Where(d => d.VenueId == venueId);

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<DeliveryStatus>(status, true, out var parsedStatus))
            query = query.Where(d => d.Status == parsedStatus);

        if (driverId is not null)
            query = query.Where(d => d.AssignedDriverId == driverId);

        var result = await query
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new
            {
                d.Id, d.OrderId,
                OrderNumber = d.Order!.OrderNumber,
                Status = d.Status.ToString(),
                d.DeliveryAddress,
                d.DeliveryLatitude,
                d.DeliveryLongitude,
                RiderLatitude = d.Status == DeliveryStatus.InTransit ? d.RiderLatitude : null,
                RiderLongitude = d.Status == DeliveryStatus.InTransit ? d.RiderLongitude : null,
                RiderLocationUpdatedAt = d.Status == DeliveryStatus.InTransit ? d.RiderLocationUpdatedAt : null,
                DriverName = d.AssignedDriver != null
                    ? d.AssignedDriver.FirstName + " " + d.AssignedDriver.LastName
                    : d.AssignedRider != null
                        ? d.AssignedRider.FirstName + " " + d.AssignedRider.LastName
                        : null,
                d.AssignedDriverId,
                d.AssignedRiderId,
                d.AssignedAt, d.DepartedAt, d.DeliveredAt, d.DriverNotes, d.CreatedAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var delivery = await _db.Deliveries.AsNoTracking()
            .Include(d => d.Order)
            .Include(d => d.AssignedDriver)
            .Include(d => d.AssignedRider)
            .FirstOrDefaultAsync(d => d.Id == id, ct);
        if (delivery is null) return NotFound();

        return Ok(new
        {
            delivery.Id, delivery.OrderId,
            OrderNumber = delivery.Order!.OrderNumber,
            Status = delivery.Status.ToString(),
            delivery.DeliveryAddress,
            delivery.DeliveryLatitude, delivery.DeliveryLongitude,
            RiderLatitude = delivery.Status == DeliveryStatus.InTransit ? delivery.RiderLatitude : null,
            RiderLongitude = delivery.Status == DeliveryStatus.InTransit ? delivery.RiderLongitude : null,
            RiderLocationUpdatedAt = delivery.Status == DeliveryStatus.InTransit ? delivery.RiderLocationUpdatedAt : null,
            DriverName = delivery.AssignedDriver != null
                ? delivery.AssignedDriver.FirstName + " " + delivery.AssignedDriver.LastName
                : delivery.AssignedRider != null
                    ? delivery.AssignedRider.FirstName + " " + delivery.AssignedRider.LastName
                    : null,
            delivery.AssignedDriverId,
            delivery.AssignedRiderId,
            delivery.DriverNotes,
            delivery.AssignedAt, delivery.DepartedAt, delivery.DeliveredAt, delivery.CreatedAt
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateDeliveryDto dto, CancellationToken ct)
    {
        var result = await _service.CreateAsync(
            new CreateDeliveryRequest(dto.OrderId, dto.VenueId, dto.DeliveryAddress, dto.Latitude, dto.Longitude, dto.RiderId), ct);
        return result.Success ? Ok(new { id = result.Id }) : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/assign")]
    public async Task<IActionResult> AssignDriver(Guid id, [FromBody] AssignDriverDto dto, CancellationToken ct)
    {
        var result = await _service.AssignDriverAsync(id, dto.DriverId, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateDeliveryStatusDto dto, CancellationToken ct)
    {
        if (!Enum.TryParse<DeliveryStatus>(dto.Status, true, out var newStatus))
            return BadRequest(new { error = $"Unknown delivery status '{dto.Status}'." });

        var result = await _service.UpdateStatusAsync(id, newStatus, dto.DriverNotes, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpGet("rider-links")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RiderRequests(CancellationToken ct) =>
        Ok(await _riderService.GetTenantRequestsAsync(_db.CurrentTenantId, ct));

    [HttpGet("riders")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ApprovedRiders(CancellationToken ct) =>
        Ok(await _riderService.GetApprovedRidersAsync(_db.CurrentTenantId, ct));

    [HttpPost("rider-links/{linkId:guid}/review")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ReviewRiderLink(Guid linkId, [FromBody] ReviewRiderLinkDto dto, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var reviewerId))
            return Unauthorized();
        var result = await _riderService.ReviewTenantLinkAsync(
            _db.CurrentTenantId, linkId, reviewerId, dto.Approve, ct);
        return result.Success
            ? Ok(new { emailSent = result.EmailSent, emailError = result.Error })
            : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/assign-rider")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> AssignRider(Guid id, [FromBody] TenantAssignRiderDto dto, CancellationToken ct)
    {
        var result = await _riderService.AssignRiderAsync(_db.CurrentTenantId, id, dto.RiderId, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }
}
