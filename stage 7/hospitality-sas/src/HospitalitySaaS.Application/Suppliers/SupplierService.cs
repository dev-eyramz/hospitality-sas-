using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Suppliers;

public record CreateSupplierRequest(string Name, string? ContactName, string? Email, string? Phone, string? Address, string? Notes);
public record CreatePurchaseOrderRequest(
    Guid VenueId, Guid SupplierId, DateTimeOffset ExpectedDeliveryDate, string? Notes,
    List<PurchaseOrderLineRequest> Lines);
public record PurchaseOrderLineRequest(Guid InventoryItemId, decimal QuantityOrdered, decimal UnitCost);
public record SupplierOperationResult(bool Success, string? Error, Guid? Id = null);

/// <summary>
/// Supplier and purchase order management. Purchase orders track
/// what's been ordered from suppliers; receiving a PO updates
/// inventory quantities automatically via the existing stock
/// movement ledger pattern.
/// </summary>
public class SupplierService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public SupplierService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<SupplierOperationResult> CreateSupplierAsync(CreateSupplierRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new SupplierOperationResult(false, "No tenant resolved for this request.");

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            Name = request.Name,
            ContactName = request.ContactName,
            Email = request.Email,
            Phone = request.Phone,
            Address = request.Address,
            Notes = request.Notes,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Suppliers.Add(supplier);
        await _db.SaveChangesAsync(ct);
        return new SupplierOperationResult(true, null, supplier.Id);
    }

    public async Task<SupplierOperationResult> CreatePurchaseOrderAsync(CreatePurchaseOrderRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new SupplierOperationResult(false, "No tenant resolved for this request.");

        if (request.Lines.Count == 0)
            return new SupplierOperationResult(false, "Purchase order must have at least one line.");

        var totalCost = request.Lines.Sum(l => l.QuantityOrdered * l.UnitCost);

        var po = new PurchaseOrder
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            VenueId = request.VenueId,
            SupplierId = request.SupplierId,
            ExpectedDeliveryDate = request.ExpectedDeliveryDate,
            Notes = request.Notes,
            TotalCost = totalCost,
            CreatedAt = DateTimeOffset.UtcNow
        };

        foreach (var line in request.Lines)
        {
            po.Lines.Add(new PurchaseOrderLine
            {
                Id = Guid.NewGuid(),
                TenantId = _tenantContext.TenantId.Value,
                InventoryItemId = line.InventoryItemId,
                QuantityOrdered = line.QuantityOrdered,
                UnitCost = line.UnitCost,
                LineTotal = line.QuantityOrdered * line.UnitCost
            });
        }

        _db.PurchaseOrders.Add(po);
        await _db.SaveChangesAsync(ct);
        return new SupplierOperationResult(true, null, po.Id);
    }

    /// <summary>
    /// Receives a purchase order: marks each line as received and
    /// updates inventory quantities. This is the bridge between
    /// supplier management and inventory — a received PO adds stock.
    /// </summary>
    public async Task<SupplierOperationResult> ReceivePurchaseOrderAsync(Guid purchaseOrderId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new SupplierOperationResult(false, "No tenant resolved for this request.");

        var po = await _db.PurchaseOrders
            .Include(p => p.Lines)
            .FirstOrDefaultAsync(p => p.Id == purchaseOrderId, ct);

        if (po is null)
            return new SupplierOperationResult(false, "Purchase order not found.");

        if (po.Status == PurchaseOrderStatus.Received)
            return new SupplierOperationResult(false, "Purchase order has already been received.");

        if (po.Status == PurchaseOrderStatus.Cancelled)
            return new SupplierOperationResult(false, "Cannot receive a cancelled purchase order.");

        po.Status = PurchaseOrderStatus.Received;
        po.ReceivedAt = DateTimeOffset.UtcNow;

        // Update inventory: add received quantities
        foreach (var line in po.Lines)
        {
            line.QuantityReceived = line.QuantityOrdered;

            var item = await _db.InventoryItems.FirstOrDefaultAsync(i => i.Id == line.InventoryItemId, ct);
            if (item is not null)
            {
                item.CurrentQuantity += line.QuantityReceived;
                // "Last cost" costing — see 048_menu_and_inventory_costing.sql's
                // doc comment. Only updated when the line actually has
                // a cost recorded (UnitCost > 0); a PO line entered
                // without a cost shouldn't blank out a previously known
                // one.
                if (line.UnitCost > 0)
                    item.UnitCost = line.UnitCost;

                _db.StockMovements.Add(new StockMovement
                {
                    Id = Guid.NewGuid(),
                    TenantId = _tenantContext.TenantId.Value,
                    InventoryItemId = item.Id,
                    MovementType = StockMovementType.Received,
                    QuantityDelta = line.QuantityReceived,
                    Notes = $"Purchase order {po.Id}",
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }
        }

        await _db.SaveChangesAsync(ct);
        return new SupplierOperationResult(true, null, purchaseOrderId);
    }

    public async Task<SupplierOperationResult> CancelPurchaseOrderAsync(Guid purchaseOrderId, CancellationToken ct)
    {
        var po = await _db.PurchaseOrders.FirstOrDefaultAsync(p => p.Id == purchaseOrderId, ct);
        if (po is null)
            return new SupplierOperationResult(false, "Purchase order not found.");

        if (po.Status == PurchaseOrderStatus.Received)
            return new SupplierOperationResult(false, "Cannot cancel a received purchase order.");

        po.Status = PurchaseOrderStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return new SupplierOperationResult(true, null, purchaseOrderId);
    }
}
