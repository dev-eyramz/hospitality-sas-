using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Ordering;

public record LineAllocationRequest(Guid OrderLineItemId, int Quantity);
public record CreateSplitRequest(string Label, List<LineAllocationRequest> LineAllocations);
public record SplitOperationResult(bool Success, string? Error, List<Guid>? SplitIds = null);

/// <summary>
/// A genuinely different shape of problem than line mutation (see
/// OrderService): that mutates WHAT was ordered, this divides HOW the
/// existing order gets PAID. Kept as its own service/file rather than
/// folded into OrderService for that reason — it never touches
/// Subtotal/Tax/Total on the Order itself, only reads them.
/// </summary>
public class OrderSplitService
{
    private readonly AppDbContext _db;

    public OrderSplitService(AppDbContext db)
    {
        _db = db;
    }

    public Task<List<OrderSplit>> ListAsync(Guid orderId, CancellationToken ct) =>
        _db.Set<OrderSplit>().AsNoTracking()
            .Where(s => s.OrderId == orderId)
            .OrderBy(s => s.CreatedAt)
            .ToListAsync(ct);

    /// <summary>
    /// Divides the order's current Subtotal/Tax/Total by `count`, with
    /// any leftover cent(s) from integer division landing on the
    /// FIRST split(s) rather than being lost or making splits disagree
    /// in a way that doesn't sum back to the order total. No line-item
    /// association at all — this mode makes no claim about who ordered
    /// what, only "N people are splitting this bill evenly".
    /// </summary>
    public async Task<SplitOperationResult> CreateEvenSplitAsync(Guid orderId, int count, CancellationToken ct)
    {
        if (count < 2)
            return new SplitOperationResult(false, "An even split needs at least 2 ways.");

        var order = await _db.Set<Order>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new SplitOperationResult(false, "Order not found.");

        var guard = await GuardAgainstExistingPaidSplitsAsync(orderId, ct);
        if (!guard.Success)
            return guard;

        await ClearUnpaidSplitsAsync(orderId, ct);

        var subtotalShares = DivideEvenly(order.Subtotal, count);
        var taxShares = DivideEvenly(order.Tax, count);
        var totalShares = DivideEvenly(order.Total, count);

        var splits = new List<OrderSplit>();
        for (var i = 0; i < count; i++)
        {
            splits.Add(new OrderSplit
            {
                Id = Guid.NewGuid(),
                TenantId = order.TenantId,
                OrderId = orderId,
                Label = $"Split {i + 1} of {count}",
                Subtotal = subtotalShares[i],
                Tax = taxShares[i],
                Total = totalShares[i],
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        _db.Set<OrderSplit>().AddRange(splits);
        await _db.SaveChangesAsync(ct);

        return new SplitOperationResult(true, null, splits.Select(s => s.Id).ToList());
    }

    /// <summary>
    /// Assigns specific quantities of specific order lines to named
    /// splits — "Alex had the burger and a beer, Sam had the salad".
    /// Every non-voided unit of every non-voided line on the order
    /// must end up allocated to EXACTLY one split, no more, no less —
    /// partial coverage would mean part of the bill belongs to nobody,
    /// and over-allocation would double-charge for an item. Tax is
    /// allocated proportionally per unit from the line's own
    /// TaxAmount, not recomputed — see OrderLineItem.TaxAmount's doc
    /// comment on why that value is the source of truth.
    /// </summary>
    public async Task<SplitOperationResult> CreateItemizedSplitAsync(Guid orderId, List<CreateSplitRequest> requests, CancellationToken ct)
    {
        if (requests.Count < 2)
            return new SplitOperationResult(false, "An itemized split needs at least 2 checks.");

        var order = await _db.Set<Order>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new SplitOperationResult(false, "Order not found.");

        var guard = await GuardAgainstExistingPaidSplitsAsync(orderId, ct);
        if (!guard.Success)
            return guard;

        var lines = await _db.Set<OrderLineItem>().AsNoTracking()
            .Where(l => l.OrderId == orderId && !l.IsVoided)
            .ToDictionaryAsync(l => l.Id, ct);

        // Validate every allocation references a real, active line on
        // THIS order, then validate full coverage — every unit
        // allocated exactly once.
        var allocatedByLine = new Dictionary<Guid, int>();
        foreach (var request in requests)
        {
            foreach (var alloc in request.LineAllocations)
            {
                if (!lines.ContainsKey(alloc.OrderLineItemId))
                    return new SplitOperationResult(false, $"Line item {alloc.OrderLineItemId} is not an active line on this order.");
                if (alloc.Quantity <= 0)
                    return new SplitOperationResult(false, "Allocated quantity must be positive.");

                allocatedByLine[alloc.OrderLineItemId] = allocatedByLine.GetValueOrDefault(alloc.OrderLineItemId) + alloc.Quantity;
            }
        }

        foreach (var (lineId, line) in lines)
        {
            var allocated = allocatedByLine.GetValueOrDefault(lineId);
            if (allocated != line.Quantity)
                return new SplitOperationResult(false,
                    $"Line '{line.MenuItemNameSnapshot}' has quantity {line.Quantity} but {allocated} were allocated across splits — every unit must be assigned to exactly one split.");
        }

        await ClearUnpaidSplitsAsync(orderId, ct);

        var splitIds = new List<Guid>();
        foreach (var request in requests)
        {
            var split = new OrderSplit
            {
                Id = Guid.NewGuid(),
                TenantId = order.TenantId,
                OrderId = orderId,
                Label = request.Label,
                CreatedAt = DateTimeOffset.UtcNow
            };

            decimal subtotal = 0, tax = 0;
            foreach (var alloc in request.LineAllocations)
            {
                var line = lines[alloc.OrderLineItemId];
                var perUnitPrice = line.LineTotal / line.Quantity;
                var perUnitTax = line.TaxAmount / line.Quantity;

                subtotal += perUnitPrice * alloc.Quantity;
                tax += perUnitTax * alloc.Quantity;

                split.LineAllocations.Add(new OrderSplitLineAllocation
                {
                    Id = Guid.NewGuid(),
                    TenantId = order.TenantId,
                    OrderSplitId = split.Id,
                    OrderLineItemId = alloc.OrderLineItemId,
                    QuantityAllocated = alloc.Quantity
                });
            }

            split.Subtotal = Math.Round(subtotal, 2);
            split.Tax = Math.Round(tax, 2);
            split.Total = split.Subtotal + split.Tax;

            _db.Set<OrderSplit>().Add(split);
            splitIds.Add(split.Id);
        }

        await _db.SaveChangesAsync(ct);
        return new SplitOperationResult(true, null, splitIds);
    }

    private async Task<SplitOperationResult> GuardAgainstExistingPaidSplitsAsync(Guid orderId, CancellationToken ct)
    {
        var hasPaidSplit = await _db.Set<OrderSplit>().AsNoTracking()
            .AnyAsync(s => s.OrderId == orderId && s.PaymentStatus != SplitPaymentStatus.Unpaid, ct);

        return hasPaidSplit
            ? new SplitOperationResult(false, "Cannot re-split an order that already has a paid or refunded split — those payments are final.")
            : new SplitOperationResult(true, null);
    }

    /// <summary>
    /// Re-splitting (a party changes their mind about how to divide
    /// the check) replaces any PRIOR, still-unpaid split plan
    /// entirely — never leaves stale splits behind that don't match
    /// the new plan. Guarded by GuardAgainstExistingPaidSplitsAsync
    /// above, so this only ever deletes rows nobody has paid against.
    /// </summary>
    private async Task ClearUnpaidSplitsAsync(Guid orderId, CancellationToken ct)
    {
        var existingIds = await _db.Set<OrderSplit>()
            .Where(s => s.OrderId == orderId)
            .Select(s => s.Id)
            .ToListAsync(ct);

        if (existingIds.Count == 0)
            return;

        await _db.Set<OrderSplitLineAllocation>().Where(a => existingIds.Contains(a.OrderSplitId)).ExecuteDeleteAsync(ct);
        await _db.Set<OrderSplit>().Where(s => existingIds.Contains(s.Id)).ExecuteDeleteAsync(ct);
    }

    private static List<decimal> DivideEvenly(decimal amount, int count)
    {
        var cents = Math.Round(amount * 100, 0, MidpointRounding.AwayFromZero);
        var baseCents = (long)(cents / count);
        var remainder = (long)cents - baseCents * count;

        var result = new List<decimal>();
        for (var i = 0; i < count; i++)
        {
            var share = baseCents + (i < remainder ? 1 : 0);
            result.Add(share / 100m);
        }

        return result;
    }
}
