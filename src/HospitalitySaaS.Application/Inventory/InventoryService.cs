using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Observability;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Inventory;

public record StockAdjustmentResult(bool Success, string? Error);

/// <summary>
/// The one rule that matters here: CurrentQuantity is NEVER read,
/// decremented in C#, and written back. That's a check-then-act race —
/// two concurrent orders both read quantity=1, both decide "there's
/// enough," both write 0, and you've sold something you didn't have.
/// Same failure class as the shift double-booking bug from earlier
/// rounds, same fix shape: push the guard into a single atomic
/// statement the database executes indivisibly.
///
/// EF Core's ExecuteUpdateAsync compiles to exactly one UPDATE with
/// the sufficiency check as part of the WHERE clause of that same
/// statement — there is no read-then-decide step in the application at
/// all. The CHECK (current_quantity >= 0) constraint in
/// 016_inventory_items.sql is the last-resort backstop if this
/// WHERE-clause guard is ever bypassed by different code.
///
/// IMPORTANT FOR CALLERS: ExecuteUpdateAsync executes immediately
/// against the database — it does NOT wait for SaveChangesAsync the
/// way normal tracked-entity changes do. For a multi-ingredient order
/// (multiple TryDecrementAsync calls), the caller MUST wrap the whole
/// sequence in an explicit `_db.Database.BeginTransactionAsync()` so
/// that if ingredient 3 of 5 fails, ingredients 1-2's already-applied
/// decrements roll back too. See OrderService.PlaceOrderAsync for the
/// pattern. This is a deliberate, narrowly-scoped exception to the "no
/// explicit request-level transactions" rule established for
/// TenantSessionCommandInterceptor — that rule was about not holding a
/// transaction open for a whole HTTP request; this is a short-lived
/// transaction around one specific atomic multi-statement business
/// operation, a legitimate and different use case.
/// </summary>
public class InventoryService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly BusinessMetrics _metrics;

    public InventoryService(AppDbContext db, ITenantContext tenantContext, BusinessMetrics metrics)
    {
        _db = db;
        _tenantContext = tenantContext;
        _metrics = metrics;
    }

    /// <summary>
    /// Attempts to decrement stock by exactly `quantity`. Returns
    /// failure (without throwing) if insufficient stock — callers
    /// combine this with a transaction so a multi-ingredient order
    /// that fails partway rolls back everything, not just the failed
    /// ingredient.
    /// </summary>
    public async Task<StockAdjustmentResult> TryDecrementAsync(
        Guid inventoryItemId, decimal quantity, Guid? referenceOrderId, CancellationToken ct)
    {
        if (quantity <= 0)
            return new StockAdjustmentResult(false, "Quantity must be positive.");

        var rowsAffected = await _db.Set<InventoryItem>()
            .Where(i => i.Id == inventoryItemId && i.CurrentQuantity >= quantity)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CurrentQuantity, i => i.CurrentQuantity - quantity), ct);

        if (rowsAffected == 0)
        {
            // Could be "doesn't exist" or "insufficient stock" — a
            // targeted lookup gives the caller a useful message either way.
            var exists = await _db.Set<InventoryItem>().AsNoTracking().AnyAsync(i => i.Id == inventoryItemId, ct);
            return new StockAdjustmentResult(false, exists ? "Insufficient stock." : "Inventory item not found.");
        }

        _db.Set<StockMovement>().Add(new StockMovement
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId!.Value,
            InventoryItemId = inventoryItemId,
            MovementType = StockMovementType.Sold,
            QuantityDelta = -quantity,
            ReferenceOrderId = referenceOrderId,
            CreatedAt = DateTimeOffset.UtcNow
        });

        await CheckLowStockAsync(inventoryItemId, ct);

        return new StockAdjustmentResult(true, null);
    }

    /// <summary>
    /// Reverses a prior decrement — used on order cancellation. Unlike
    /// TryDecrementAsync there's no "insufficient stock" failure mode
    /// (you can always add stock back), but it's still one atomic
    /// UPDATE, not read-then-write, purely for consistency of pattern.
    /// </summary>
    public async Task RestockAsync(Guid inventoryItemId, decimal quantity, Guid? referenceOrderId, StockMovementType movementType, string? notes, CancellationToken ct)
    {
        await _db.Set<InventoryItem>()
            .Where(i => i.Id == inventoryItemId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CurrentQuantity, i => i.CurrentQuantity + quantity), ct);

        _db.Set<StockMovement>().Add(new StockMovement
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId!.Value,
            InventoryItemId = inventoryItemId,
            MovementType = movementType,
            QuantityDelta = quantity,
            ReferenceOrderId = referenceOrderId,
            Notes = notes,
            CreatedAt = DateTimeOffset.UtcNow
        });
    }

    /// <summary>
    /// Direct manual adjustment (receiving stock, waste/breakage, a
    /// recount correction) — distinct from TryDecrementAsync/RestockAsync,
    /// which are called by OrderService as part of a larger transaction.
    /// This one commits on its own.
    /// </summary>
    public async Task<StockAdjustmentResult> AdjustAsync(Guid inventoryItemId, StockMovementType movementType, decimal quantityDelta, string? notes, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new StockAdjustmentResult(false, "No tenant resolved for this request.");

        int rowsAffected;
        if (quantityDelta >= 0)
        {
            rowsAffected = await _db.Set<InventoryItem>()
                .Where(i => i.Id == inventoryItemId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.CurrentQuantity, i => i.CurrentQuantity + quantityDelta), ct);
        }
        else
        {
            rowsAffected = await _db.Set<InventoryItem>()
                .Where(i => i.Id == inventoryItemId && i.CurrentQuantity >= -quantityDelta)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.CurrentQuantity, i => i.CurrentQuantity + quantityDelta), ct);
        }

        if (rowsAffected == 0)
        {
            var exists = await _db.Set<InventoryItem>().AsNoTracking().AnyAsync(i => i.Id == inventoryItemId, ct);
            return new StockAdjustmentResult(false, exists ? "Adjustment would take stock below zero." : "Inventory item not found.");
        }

        _db.Set<StockMovement>().Add(new StockMovement
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            InventoryItemId = inventoryItemId,
            MovementType = movementType,
            QuantityDelta = quantityDelta,
            Notes = notes,
            CreatedAt = DateTimeOffset.UtcNow
        });

        await CheckLowStockAsync(inventoryItemId, ct);
        await _db.SaveChangesAsync(ct);

        return new StockAdjustmentResult(true, null);
    }

    private async Task CheckLowStockAsync(Guid inventoryItemId, CancellationToken ct)
    {
        var item = await _db.Set<InventoryItem>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == inventoryItemId, ct);
        if (item is null)
            return;

        if (item.CurrentQuantity <= item.ReorderThreshold)
        {
            _db.PublishOutboxEvent(item.TenantId, "Inventory.LowStock", new
            {
                InventoryItemId = item.Id,
                item.VenueId,
                item.Name,
                item.CurrentQuantity,
                item.ReorderThreshold
            });
            _metrics.LowStockEvent(item.TenantId, item.VenueId);
        }
    }

    /// <summary>
    /// Closes "Par levels / auto-reorder." Generates one DRAFT
    /// PurchaseOrder per supplier (never auto-submits — see the
    /// return shape's doc comment below) covering every below-threshold
    /// item that supplier is the PreferredSupplierId for. An item
    /// missing either ParLevel or PreferredSupplierId is SKIPPED, not
    /// defaulted — auto-reorder has no honest way to guess either of
    /// those, and guessing a reorder quantity or vendor wrong is worse
    /// than not generating an order at all. Skipped items are returned
    /// so a manager can see exactly what needs those two fields set
    /// before this can help them.
    /// </summary>
    public async Task<AutoReorderResult> GenerateAutoReorderAsync(Guid venueId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new AutoReorderResult(new List<Guid>(), new List<AutoReorderSkippedItem>());

        var candidates = await _db.Set<InventoryItem>().AsNoTracking()
            .Where(i => i.VenueId == venueId && i.IsActive && i.CurrentQuantity <= i.ReorderThreshold)
            .ToListAsync(ct);

        var skipped = new List<AutoReorderSkippedItem>();
        var eligible = new List<InventoryItem>();

        foreach (var item in candidates)
        {
            if (item.PreferredSupplierId is null)
                skipped.Add(new AutoReorderSkippedItem(item.Id, item.Name, "No PreferredSupplierId set."));
            else if (item.ParLevel is null)
                skipped.Add(new AutoReorderSkippedItem(item.Id, item.Name, "No ParLevel set."));
            else if (item.ParLevel <= item.CurrentQuantity)
                skipped.Add(new AutoReorderSkippedItem(item.Id, item.Name, "ParLevel is not above current quantity — nothing to order."));
            else
                eligible.Add(item);
        }

        var createdOrderIds = new List<Guid>();

        foreach (var supplierGroup in eligible.GroupBy(i => i.PreferredSupplierId!.Value))
        {
            var order = new PurchaseOrder
            {
                Id = Guid.NewGuid(),
                TenantId = _tenantContext.TenantId.Value,
                VenueId = venueId,
                SupplierId = supplierGroup.Key,
                Status = PurchaseOrderStatus.Draft,
                Notes = "Auto-generated by par-level reorder.",
                ExpectedDeliveryDate = DateTimeOffset.UtcNow.AddDays(3), // no lead-time data exists per supplier to base this on — a reasonable default, not a real estimate
                CreatedAt = DateTimeOffset.UtcNow
            };

            decimal orderTotal = 0;
            foreach (var item in supplierGroup)
            {
                var quantityToOrder = item.ParLevel!.Value - item.CurrentQuantity;
                var unitCost = item.UnitCost ?? 0; // unknown cost still generates the order — a $0-costed line is visibly wrong and promptable to fix, silently skipping the whole order because one item lacks a cost would defeat the point of auto-reorder
                var lineTotal = Math.Round(quantityToOrder * unitCost, 2);
                orderTotal += lineTotal;

                _db.Set<PurchaseOrderLine>().Add(new PurchaseOrderLine
                {
                    Id = Guid.NewGuid(),
                    TenantId = _tenantContext.TenantId.Value,
                    PurchaseOrderId = order.Id,
                    InventoryItemId = item.Id,
                    QuantityOrdered = quantityToOrder,
                    UnitCost = unitCost,
                    LineTotal = lineTotal
                });
            }

            order.TotalCost = orderTotal;
            _db.Set<PurchaseOrder>().Add(order);
            createdOrderIds.Add(order.Id);
        }

        await _db.SaveChangesAsync(ct);
        return new AutoReorderResult(createdOrderIds, skipped);
    }

    /// <summary>
    /// Closes "Inventory counts / audits" (start side). Pre-populates
    /// one line per active item at its CURRENT system quantity —
    /// staff then overwrite CountedQuantity per line as they physically
    /// count (via RecordCountLineAsync), rather than starting from an
    /// empty list they'd have to add every item to by hand.
    /// </summary>
    public async Task<Guid?> StartCountAsync(Guid venueId, string? notes, CancellationToken ct)
    {
        // Force-unwrap deliberate, not lazy: every caller reaches this
        // through [Authorize]-gated controller actions, so a null
        // tenant here means TenantResolutionMiddleware/ITenantContext
        // is broken, not a normal user-facing error this Task<Guid>
        // signature has room to report gracefully — failing loudly
        // with a clear message beats a bare NullReferenceException.
        if (_tenantContext.TenantId is null)
            throw new InvalidOperationException("No tenant resolved for this request.");

        if (!await _db.Venues.AnyAsync(v => v.Id == venueId, ct))
            return null;

        var tenantId = _tenantContext.TenantId.Value;

        var items = await _db.Set<InventoryItem>().AsNoTracking()
            .Where(i => i.VenueId == venueId && i.IsActive)
            .Select(i => new { i.Id, i.CurrentQuantity })
            .ToListAsync(ct);

        var count = new InventoryCount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            VenueId = venueId,
            Status = "Draft",
            Notes = notes,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.Set<InventoryCount>().Add(count);

        foreach (var item in items)
        {
            _db.Set<InventoryCountLine>().Add(new InventoryCountLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                InventoryCountId = count.Id,
                InventoryItemId = item.Id,
                SystemQuantity = item.CurrentQuantity,
                CountedQuantity = item.CurrentQuantity, // starting value = system quantity, overwritten as each line is actually counted
                IsCounted = false,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        await _db.SaveChangesAsync(ct);
        return count.Id;
    }

    public async Task<RecordCountLineResult> RecordCountLineAsync(Guid countId, Guid inventoryItemId, decimal countedQuantity, CancellationToken ct)
    {
        if (countedQuantity < 0)
            return new RecordCountLineResult(false, "Counted quantity cannot be negative.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var count = await GetCountForUpdateAsync(countId, ct);
        if (count is null)
            return new RecordCountLineResult(false, "Inventory count not found.", NotFound: true);
        if (count.Status != "Draft")
            return new RecordCountLineResult(false, $"Count is already '{count.Status}'.");

        var line = await _db.Set<InventoryCountLine>()
            .FirstOrDefaultAsync(l => l.InventoryCountId == countId && l.InventoryItemId == inventoryItemId, ct);
        if (line is null)
            return new RecordCountLineResult(false, "Inventory count line not found.", NotFound: true);

        line.CountedQuantity = countedQuantity;
        line.IsCounted = true;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new RecordCountLineResult(true, null);
    }

    /// <summary>
    /// Reconciles every line whose CountedQuantity differs from
    /// SystemQuantity by calling THIS SAME CLASS's AdjustAsync
    /// (MovementType.Adjusted) — so a count-driven correction shows up
    /// in ordinary stock movement history exactly like a manual
    /// adjustment would, not as some separate, harder-to-audit
    /// mechanism. Lines that match need no adjustment and are skipped.
    /// </summary>
    public async Task<CompleteCountResult> CompleteCountAsync(Guid countId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var count = await GetCountForUpdateAsync(countId, ct);
        if (count is null)
        {
            await transaction.RollbackAsync(ct);
            return new CompleteCountResult(false, "Inventory count not found.", 0);
        }
        if (count.Status != "Draft")
        {
            await transaction.RollbackAsync(ct);
            return new CompleteCountResult(false, $"Count is already '{count.Status}'.", 0);
        }

        var lines = await _db.Set<InventoryCountLine>().AsNoTracking()
            .Where(l => l.InventoryCountId == countId)
            .OrderBy(l => l.InventoryItemId)
            .ToListAsync(ct);

        if (lines.Any(line => !line.IsCounted))
        {
            await transaction.RollbackAsync(ct);
            return new CompleteCountResult(false, "Every inventory count line must be recorded before completion.", 0);
        }

        if (lines.Any(line => line.CountedQuantity < 0))
        {
            await transaction.RollbackAsync(ct);
            return new CompleteCountResult(false, "Counted quantities cannot be negative.", 0);
        }

        var adjustedCount = 0;
        foreach (var line in lines)
        {
            var item = await GetInventoryItemForUpdateAsync(line.InventoryItemId, ct);
            if (item is null)
            {
                await transaction.RollbackAsync(ct);
                return new CompleteCountResult(false, "An inventory item in this count no longer exists.", 0);
            }

            var delta = line.CountedQuantity - item.CurrentQuantity;
            if (delta == 0)
                continue;

            var adjustment = await AdjustAsync(
                line.InventoryItemId,
                StockMovementType.Adjusted,
                delta,
                $"Inventory count reconciliation ({countId})",
                ct);
            if (!adjustment.Success)
            {
                await transaction.RollbackAsync(ct);
                return new CompleteCountResult(false, adjustment.Error, 0);
            }
            adjustedCount++;
        }

        count.Status = "Completed";
        count.CompletedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new CompleteCountResult(true, null, adjustedCount);
    }

    private Task<InventoryCount?> GetCountForUpdateAsync(Guid countId, CancellationToken ct) =>
        _db.InventoryCounts
            .FromSqlInterpolated($"SELECT * FROM inventory_counts WHERE id = {countId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);

    private Task<InventoryItem?> GetInventoryItemForUpdateAsync(Guid inventoryItemId, CancellationToken ct) =>
        _db.InventoryItems
            .FromSqlInterpolated($"SELECT * FROM inventory_items WHERE id = {inventoryItemId} FOR UPDATE")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);
}

public record AutoReorderSkippedItem(Guid InventoryItemId, string Name, string Reason);
public record RecordCountLineResult(bool Success, string? Error, bool NotFound = false);

/// <summary>
/// CreatedPurchaseOrderIds are all DRAFT — this never auto-submits a
/// PO to a supplier. Submitting is a deliberate, separate action —
/// SuppliersController.SubmitPurchaseOrder, added alongside this
/// feature specifically because auto-reorder generating Draft orders
/// with no existing way to move them to Submitted would have been a
/// dead end otherwise (checked first: this codebase had Create/
/// Receive/Cancel for purchase orders but no submit transition at
/// all). A human still decides WHETHER to actually send an order —
/// auto-reorder only decides WHAT to order.
/// </summary>
public record AutoReorderResult(List<Guid> CreatedPurchaseOrderIds, List<AutoReorderSkippedItem> SkippedItems);

public record CompleteCountResult(bool Success, string? Error, int AdjustedLineCount);
