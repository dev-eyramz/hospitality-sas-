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
        if (string.IsNullOrWhiteSpace(request.Name))
            return new SupplierOperationResult(false, "Supplier name is required.");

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

        if (request.Lines is null || request.Lines.Count == 0)
            return new SupplierOperationResult(false, "Purchase order must have at least one line.");
        if (request.Lines.Any(line => line.InventoryItemId == Guid.Empty || line.QuantityOrdered <= 0 || line.UnitCost < 0))
            return new SupplierOperationResult(false, "Each line must have an inventory item, a positive quantity, and a nonnegative unit cost.");
        if (request.Lines.Select(line => line.InventoryItemId).Distinct().Count() != request.Lines.Count)
            return new SupplierOperationResult(false, "An inventory item can appear only once on a purchase order.");

        if (!await _db.Venues.AnyAsync(venue => venue.Id == request.VenueId, ct))
            return new SupplierOperationResult(false, "Venue not found.");
        if (!await _db.Suppliers.AnyAsync(supplier => supplier.Id == request.SupplierId && supplier.IsActive, ct))
            return new SupplierOperationResult(false, "Active supplier not found.");

        var inventoryItemIds = request.Lines.Select(line => line.InventoryItemId).ToList();
        var validItemCount = await _db.InventoryItems
            .CountAsync(item => item.VenueId == request.VenueId && inventoryItemIds.Contains(item.Id), ct);
        if (validItemCount != inventoryItemIds.Count)
            return new SupplierOperationResult(false, "Every purchase order item must belong to the selected venue.");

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

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var po = await _db.PurchaseOrders
            .FromSqlInterpolated($"SELECT * FROM purchase_orders WHERE id = {purchaseOrderId} FOR UPDATE")
            .FirstOrDefaultAsync(p => p.Id == purchaseOrderId, ct);

        if (po is null)
        {
            await transaction.RollbackAsync(ct);
            return new SupplierOperationResult(false, "Purchase order not found.");
        }

        if (po.Status == PurchaseOrderStatus.Received)
        {
            await transaction.RollbackAsync(ct);
            return new SupplierOperationResult(false, "Purchase order has already been received.");
        }
        if (po.Status != PurchaseOrderStatus.Submitted)
        {
            await transaction.RollbackAsync(ct);
            if (po.Status == PurchaseOrderStatus.Cancelled)
                return new SupplierOperationResult(false, "Cannot receive a cancelled purchase order.");
            return new SupplierOperationResult(false, "Only a submitted purchase order can be received.");
        }

        var lines = await _db.PurchaseOrderLines
            .Where(line => line.PurchaseOrderId == purchaseOrderId)
            .OrderBy(line => line.InventoryItemId)
            .ToListAsync(ct);
        if (lines.Count == 0)
        {
            await transaction.RollbackAsync(ct);
            return new SupplierOperationResult(false, "Purchase order has no lines.");
        }

        foreach (var line in lines)
        {
            if (line.QuantityOrdered <= 0 || line.QuantityReceived != 0)
            {
                await transaction.RollbackAsync(ct);
                return new SupplierOperationResult(false, "Purchase order contains an invalid or previously received line.");
            }

            var item = await _db.InventoryItems
                .FromSqlInterpolated($"SELECT * FROM inventory_items WHERE id = {line.InventoryItemId} FOR UPDATE")
                .AsNoTracking()
                .FirstOrDefaultAsync(ct);
            if (item is null)
            {
                await transaction.RollbackAsync(ct);
                return new SupplierOperationResult(false, "A purchase order inventory item no longer exists.");
            }

            line.QuantityReceived = line.QuantityOrdered;
            var itemQuery = _db.InventoryItems.Where(i => i.Id == line.InventoryItemId);
            var rowsAffected = line.UnitCost > 0
                ? await itemQuery.ExecuteUpdateAsync(update => update
                    .SetProperty(i => i.CurrentQuantity, i => i.CurrentQuantity + line.QuantityReceived)
                    .SetProperty(i => i.UnitCost, line.UnitCost), ct)
                : await itemQuery.ExecuteUpdateAsync(update => update
                    .SetProperty(i => i.CurrentQuantity, i => i.CurrentQuantity + line.QuantityReceived), ct);
            if (rowsAffected != 1)
            {
                await transaction.RollbackAsync(ct);
                return new SupplierOperationResult(false, "Could not update inventory for a purchase order line.");
            }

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

        po.Status = PurchaseOrderStatus.Received;
        po.ReceivedAt = DateTimeOffset.UtcNow;

        var financeSettings = await _db.TenantFinanceSettings.AsNoTracking()
            .FirstOrDefaultAsync(ct);
        if (string.Equals(financeSettings?.PurchaseOrderReceiveFinanceMode, "AutoDraftAp", StringComparison.OrdinalIgnoreCase))
        {
            var existingLinkedAp = await _db.ApInvoices.AsNoTracking()
                .AnyAsync(invoice => invoice.PurchaseOrderId == purchaseOrderId, ct);
            if (!existingLinkedAp)
            {
                var baseCurrency = financeSettings?.BaseCurrencyCode;
                if (!string.IsNullOrWhiteSpace(baseCurrency))
                {
                    _db.ApInvoices.Add(new ApInvoice
                    {
                        Id = Guid.NewGuid(),
                        TenantId = _tenantContext.TenantId.Value,
                        VenueId = po.VenueId,
                        SupplierId = po.SupplierId,
                        InvoiceNumber = $"PO-{po.Id:N}".ToUpperInvariant()[..20],
                        CurrencyCode = baseCurrency,
                        Subtotal = po.TotalCost,
                        Tax = 0m,
                        Total = po.TotalCost,
                        Balance = po.TotalCost,
                        DueDate = DateOnly.FromDateTime(po.ExpectedDeliveryDate.UtcDateTime),
                        Status = "Draft",
                        IssuedAt = DateTimeOffset.UtcNow,
                        InvoiceDate = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime),
                        AccountingBasis = financeSettings?.AccountingBasis,
                        BaseTotal = po.TotalCost,
                        BaseBalance = po.TotalCost,
                        PurchaseOrderId = purchaseOrderId,
                        Memo = "Auto-created draft AP from PO receive. Review, assign accounts, and post through Finance workflow."
                    });
                }
            }
        }

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new SupplierOperationResult(true, null, purchaseOrderId);
    }

    public async Task<SupplierOperationResult> CancelPurchaseOrderAsync(Guid purchaseOrderId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new SupplierOperationResult(false, "No tenant resolved for this request.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var po = await _db.PurchaseOrders
            .FromSqlInterpolated($"SELECT * FROM purchase_orders WHERE id = {purchaseOrderId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (po is null)
        {
            await transaction.RollbackAsync(ct);
            return new SupplierOperationResult(false, "Purchase order not found.");
        }

        if (po.Status == PurchaseOrderStatus.Received)
        {
            await transaction.RollbackAsync(ct);
            return new SupplierOperationResult(false, "Cannot cancel a received purchase order.");
        }
        if (po.Status == PurchaseOrderStatus.Cancelled)
        {
            await transaction.RollbackAsync(ct);
            return new SupplierOperationResult(false, "Purchase order has already been cancelled.");
        }

        po.Status = PurchaseOrderStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new SupplierOperationResult(true, null, purchaseOrderId);
    }
}
