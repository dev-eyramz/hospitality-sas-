using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Deliveries;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record CreateDeliveryDto(Guid OrderId, Guid VenueId, string? DeliveryAddress, decimal? Latitude, decimal? Longitude);
public record AssignDriverDto(Guid DriverId);
public record UpdateDeliveryStatusDto(string Status, string? DriverNotes);

[ApiController]
[Route("api/v1/deliveries")]
[RequireModuleEntitlement("delivery_fulfillment")]
public class DeliveriesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly DeliveryService _service;

    public DeliveriesController(AppDbContext db, DeliveryService service)
    {
        _db = db;
        _service = service;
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
                DriverName = d.AssignedDriver != null
                    ? d.AssignedDriver.FirstName + " " + d.AssignedDriver.LastName
                    : null,
                d.AssignedDriverId,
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
            .FirstOrDefaultAsync(d => d.Id == id, ct);
        if (delivery is null) return NotFound();

        return Ok(new
        {
            delivery.Id, delivery.OrderId,
            OrderNumber = delivery.Order!.OrderNumber,
            Status = delivery.Status.ToString(),
            delivery.DeliveryAddress,
            delivery.DeliveryLatitude, delivery.DeliveryLongitude,
            DriverName = delivery.AssignedDriver != null
                ? delivery.AssignedDriver.FirstName + " " + delivery.AssignedDriver.LastName
                : null,
            delivery.AssignedDriverId,
            delivery.DriverNotes,
            delivery.AssignedAt, delivery.DepartedAt, delivery.DeliveredAt, delivery.CreatedAt
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateDeliveryDto dto, CancellationToken ct)
    {
        var result = await _service.CreateAsync(
            new CreateDeliveryRequest(dto.OrderId, dto.VenueId, dto.DeliveryAddress, dto.Latitude, dto.Longitude), ct);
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
}
