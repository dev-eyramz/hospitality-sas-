using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using System.Linq;

namespace HospitalitySaaS.Application.Deliveries;

public record CreateDeliveryRequest(
    Guid OrderId,
    Guid VenueId,
    string? DeliveryAddress,
    decimal? Latitude,
    decimal? Longitude,
    Guid? RiderId = null);
public record AssignDriverRequest(Guid DriverId);
public record DeliveryOperationResult(bool Success, string? Error, Guid? Id = null);

/// <summary>
/// Delivery tracking for orders with FulfillmentType == Delivery.
/// Tracks the delivery lifecycle: pending → assigned → in-transit →
/// delivered/failed. Links to a staff member (driver) and the
/// originating order.
/// </summary>
public class DeliveryService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly DeliveryRiderService _riderService;

    public DeliveryService(AppDbContext db, ITenantContext tenantContext, DeliveryRiderService riderService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _riderService = riderService;
    }

    public static string? FormatDeliveryAddress(Order order)
    {
        var regionAndPostalCode = string.Join(' ', new[] { order.DeliveryRegion, order.DeliveryPostalCode }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
        var parts = new[] { order.DeliveryStreet, order.DeliveryCity, regionAndPostalCode }
            .Where(part => !string.IsNullOrWhiteSpace(part));
        return string.Join(", ", parts);
    }

    public async Task<DeliveryOperationResult> CreateAsync(CreateDeliveryRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new DeliveryOperationResult(false, "No tenant resolved for this request.");

        var order = await _db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == request.OrderId, ct);
        if (order is null)
            return new DeliveryOperationResult(false, "Order not found.");

        if (order.FulfillmentType != FulfillmentType.Delivery)
            return new DeliveryOperationResult(false, "Order is not a delivery order.");

        var latitude = request.Latitude ?? order.DeliveryLatitude;
        var longitude = request.Longitude ?? order.DeliveryLongitude;
        if ((latitude is null) != (longitude is null)
            || latitude is < -90 or > 90
            || longitude is < -180 or > 180)
            return new DeliveryOperationResult(false, "Delivery map coordinates must be supplied together and within valid ranges.");

        // Check if delivery already exists for this order
        var existing = await _db.Deliveries.AsNoTracking()
            .FirstOrDefaultAsync(d => d.OrderId == request.OrderId, ct);
        if (existing is not null)
            return new DeliveryOperationResult(false, "A delivery already exists for this order.", existing.Id);

        if (request.RiderId is Guid riderId)
        {
            if (!await _riderService.IsApprovedLinkAsync(_tenantContext.TenantId.Value, riderId, ct))
                return new DeliveryOperationResult(false, "Selected rider is not approved for this tenant.");

            if (order.Status is not (OrderStatus.Ready or OrderStatus.OutForDelivery))
                return new DeliveryOperationResult(false, "A rider can only be assigned when the order is ready for delivery.");
        }

        var now = DateTimeOffset.UtcNow;
        var delivery = new Delivery
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            OrderId = request.OrderId,
            VenueId = request.VenueId,
            DeliveryAddress = request.DeliveryAddress ?? FormatDeliveryAddress(order),
            DeliveryLatitude = latitude,
            DeliveryLongitude = longitude,
            AssignedRiderId = request.RiderId,
            Status = request.RiderId is null ? DeliveryStatus.Pending : DeliveryStatus.Assigned,
            AssignedAt = request.RiderId is null ? null : now,
            CreatedAt = now
        };

        _db.Deliveries.Add(delivery);
        if (request.RiderId is Guid assignedRiderId)
        {
            _db.DeliveryRiderNotifications.Add(new DeliveryRiderNotification
            {
                Id = Guid.NewGuid(),
                RiderAccountId = assignedRiderId,
                Title = "Delivery assigned",
                Body = $"You were assigned delivery for order #{order.OrderNumber}.",
                CreatedAt = now
            });
        }
        await _db.SaveChangesAsync(ct);
        return new DeliveryOperationResult(true, null, delivery.Id);
    }

    public async Task<DeliveryOperationResult> AssignDriverAsync(Guid deliveryId, Guid driverId, CancellationToken ct)
    {
        var delivery = await _db.Deliveries.FirstOrDefaultAsync(d => d.Id == deliveryId, ct);
        if (delivery is null)
            return new DeliveryOperationResult(false, "Delivery not found.");

        if (delivery.Status != DeliveryStatus.Pending)
            return new DeliveryOperationResult(false, "Can only assign a driver to a pending delivery.");

        delivery.AssignedDriverId = driverId;
        delivery.Status = DeliveryStatus.Assigned;
        delivery.AssignedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);
        return new DeliveryOperationResult(true, null, deliveryId);
    }

    public async Task<DeliveryOperationResult> UpdateStatusAsync(Guid deliveryId, DeliveryStatus newStatus, string? driverNotes, CancellationToken ct)
    {
        var delivery = await _db.Deliveries.FirstOrDefaultAsync(d => d.Id == deliveryId, ct);
        if (delivery is null)
            return new DeliveryOperationResult(false, "Delivery not found.");

        // Validate state transitions
        var validTransitions = new Dictionary<DeliveryStatus, DeliveryStatus[]>
        {
            [DeliveryStatus.Pending] = [DeliveryStatus.Assigned, DeliveryStatus.Failed],
            [DeliveryStatus.Assigned] = [DeliveryStatus.InTransit, DeliveryStatus.Failed],
            [DeliveryStatus.InTransit] = [DeliveryStatus.Delivered, DeliveryStatus.Failed],
            [DeliveryStatus.Delivered] = [],
            [DeliveryStatus.Failed] = [DeliveryStatus.Pending] // allow retry
        };

        if (!validTransitions[delivery.Status].Contains(newStatus))
            return new DeliveryOperationResult(false, $"Cannot transition from {delivery.Status} to {newStatus}.");

        delivery.Status = newStatus;
        if (driverNotes is not null) delivery.DriverNotes = driverNotes;

        if (newStatus == DeliveryStatus.Pending)
        {
            delivery.AssignedDriverId = null;
            delivery.AssignedRiderId = null;
            delivery.AssignedAt = null;
            delivery.DepartedAt = null;
            delivery.DeliveredAt = null;
            delivery.DriverNotes = null;
        }
        if (newStatus == DeliveryStatus.InTransit) delivery.DepartedAt = DateTimeOffset.UtcNow;
        if (newStatus == DeliveryStatus.Delivered) delivery.DeliveredAt = DateTimeOffset.UtcNow;
        if (newStatus is DeliveryStatus.Delivered or DeliveryStatus.Failed or DeliveryStatus.Pending)
        {
            delivery.RiderLatitude = null;
            delivery.RiderLongitude = null;
            delivery.RiderLocationUpdatedAt = null;
        }

        await _db.SaveChangesAsync(ct);
        return new DeliveryOperationResult(true, null, deliveryId);
    }
}
