using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Observability;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Kitchen;

public record GenerateTicketsResult(bool Success, string? Error, List<Guid> TicketIds);
public record TicketOperationResult(bool Success, string? Error, bool AllTicketsReadyForOrder = false, bool ShouldAdvanceToPreparing = false, Guid? OrderId = null);

/// <summary>
/// Deliberately has NO dependency on OrderService, and OrderService has
/// no dependency on this class — avoids a circular DI relationship.
/// Orchestration (calling GenerateTicketsForOrderAsync when an order is
/// confirmed, calling OrderService.UpdateStatusAsync when
/// AllTicketsReadyForOrder comes back true) lives in the API
/// controllers instead. That's a real tradeoff: it means the "generate
/// tickets on confirm" behavior only happens through the one endpoint
/// that calls it (OrdersController.UpdateStatus), not automatically
/// for any other code path that might change an order's status later.
/// Acceptable today since that's the only status-changing endpoint;
/// revisit if a second one appears.
/// </summary>
public class KitchenTicketService
{
    // Ticket-age thresholds for the "how late is this" signal a KDS
    // screen would color-code. Flat constants, not per-venue or
    // per-item-complexity config — same kind of placeholder as
    // OrderService.FlatTaxRate. A real KDS would let a venue tune these
    // per station (fryer tickets age faster than salad tickets).
    public static readonly TimeSpan WarningAge = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan LateAge = TimeSpan.FromMinutes(15);

    private static readonly Dictionary<KitchenTicketStatus, KitchenTicketStatus[]> ValidTransitions = new()
    {
        [KitchenTicketStatus.New] = new[] { KitchenTicketStatus.InProgress, KitchenTicketStatus.Voided },
        [KitchenTicketStatus.InProgress] = new[] { KitchenTicketStatus.Ready, KitchenTicketStatus.Voided },
        [KitchenTicketStatus.Ready] = new[] { KitchenTicketStatus.Bumped, KitchenTicketStatus.Voided },
        [KitchenTicketStatus.Bumped] = Array.Empty<KitchenTicketStatus>(),
        [KitchenTicketStatus.Voided] = Array.Empty<KitchenTicketStatus>(),
    };

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly BusinessMetrics _metrics;

    public KitchenTicketService(AppDbContext db, ITenantContext tenantContext, BusinessMetrics metrics)
    {
        _db = db;
        _tenantContext = tenantContext;
        _metrics = metrics;
    }

    /// <summary>
    /// Fans an order's line items out into one ticket per distinct
    /// kitchen station they touch (items with no station assigned all
    /// land on a single "unrouted" ticket, station_id NULL). Idempotent
    /// guard: if tickets already exist for this order, returns them
    /// rather than duplicating — protects against the controller path
    /// somehow calling this twice for the same order.
    /// </summary>
    public async Task<GenerateTicketsResult> GenerateTicketsForOrderAsync(Guid orderId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new GenerateTicketsResult(false, "No tenant resolved for this request.", new List<Guid>());

        var existing = await _db.Set<KitchenTicket>().AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .Select(t => t.Id)
            .ToListAsync(ct);
        if (existing.Count > 0)
            return new GenerateTicketsResult(true, null, existing);

        var order = await _db.Set<Order>().AsNoTracking()
            .Include(o => o.LineItems)
            .FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new GenerateTicketsResult(false, "Order not found.", new List<Guid>());

        if (order.LineItems.Count == 0)
            return new GenerateTicketsResult(false, "Order has no line items to fire.", new List<Guid>());

        var menuItemIds = order.LineItems.Select(l => l.MenuItemId).Distinct().ToList();
        var stationByMenuItem = await _db.Set<MenuItem>().AsNoTracking()
            .Where(m => menuItemIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.KitchenStationId, ct);

        var groups = order.LineItems.GroupBy(l => stationByMenuItem.GetValueOrDefault(l.MenuItemId));

        var ticketIds = new List<Guid>();
        var tenantId = _tenantContext.TenantId.Value;

        foreach (var group in groups)
        {
            var ticket = new KitchenTicket
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                OrderId = orderId,
                VenueId = order.VenueId,
                StationId = group.Key,
                Status = KitchenTicketStatus.New,
                FiredAt = DateTimeOffset.UtcNow
            };

            _db.Set<KitchenTicket>().Add(ticket);

            foreach (var line in group)
            {
                _db.Set<KitchenTicketLineItem>().Add(new KitchenTicketLineItem
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    TicketId = ticket.Id,
                    OrderLineItemId = line.Id
                });
            }

            ticketIds.Add(ticket.Id);

            // NOTE ON TIMELINESS: outbox delivery polls every 5 seconds
            // (OutboxDispatcherService) — fine for "email the customer
            // their order is on its way", not fine for "light up a KDS
            // screen the instant a ticket fires". A real-time KDS needs
            // a push channel (SignalR) subscribed by station, not this.
            // Publishing here anyway for any consumer that CAN tolerate
            // the delay (e.g. a prep-time analytics pipeline).
            _db.PublishOutboxEvent(tenantId, "Kitchen.TicketFired", new
            {
                TicketId = ticket.Id,
                OrderId = orderId,
                ticket.VenueId,
                ticket.StationId
            });
        }

        await _db.SaveChangesAsync(ct);
        return new GenerateTicketsResult(true, null, ticketIds);
    }

    /// <summary>
    /// The real fix for "can't push a line change onto an already-fired
    /// ticket": routes the new order line to the same per-station
    /// ticket GenerateTicketsForOrderAsync would have put it on. If
    /// that ticket already exists and is still open (New/InProgress),
    /// the line is appended to it and the ticket is flagged amended —
    /// the kitchen sees a new item show up on a ticket they're already
    /// working. If the ticket had already reached Ready or Bumped, it
    /// is NOT silently reopened into "still cooking": a fully bumped
    /// ticket represents food that's already gone out, so a late
    /// addition gets its own fresh ticket at that station instead,
    /// same as if it were the first item to hit that station. If no
    /// ticket exists yet for that station on this order at all, one is
    /// created exactly as GenerateTicketsForOrderAsync would.
    /// </summary>
    public async Task<TicketOperationResult> AddLineToTicketAsync(Guid orderId, Guid orderLineItemId, CancellationToken ct)
    {
        var line = await _db.Set<OrderLineItem>().AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == orderLineItemId && l.OrderId == orderId, ct);
        if (line is null)
            return new TicketOperationResult(false, "Order line item not found on this order.");

        var order = await _db.Set<Order>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new TicketOperationResult(false, "Order not found.");

        var menuItem = await _db.Set<MenuItem>().AsNoTracking().FirstOrDefaultAsync(m => m.Id == line.MenuItemId, ct);
        var stationId = menuItem?.KitchenStationId;
        var tenantId = order.TenantId;

        var openTicket = await _db.Set<KitchenTicket>()
            .Where(t => t.OrderId == orderId && t.StationId == stationId
                        && (t.Status == KitchenTicketStatus.New || t.Status == KitchenTicketStatus.InProgress))
            .FirstOrDefaultAsync(ct);

        Guid ticketId;
        if (openTicket is not null)
        {
            _db.Set<KitchenTicketLineItem>().Add(new KitchenTicketLineItem
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                TicketId = openTicket.Id,
                OrderLineItemId = line.Id
            });

            openTicket.IsAmended = true;
            openTicket.LastAmendedAt = DateTimeOffset.UtcNow;
            ticketId = openTicket.Id;
        }
        else
        {
            var ticket = new KitchenTicket
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                OrderId = orderId,
                VenueId = order.VenueId,
                StationId = stationId,
                Status = KitchenTicketStatus.New,
                FiredAt = DateTimeOffset.UtcNow,
                // A ticket created by an amendment (not the initial
                // fire) is itself flagged amended from birth — it
                // exists BECAUSE the order changed after the original
                // fire, which the kitchen needs to know just as much
                // as "a line was added to an existing ticket".
                IsAmended = true,
                LastAmendedAt = DateTimeOffset.UtcNow
            };

            _db.Set<KitchenTicket>().Add(ticket);
            _db.Set<KitchenTicketLineItem>().Add(new KitchenTicketLineItem
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                TicketId = ticket.Id,
                OrderLineItemId = line.Id
            });

            ticketId = ticket.Id;
        }

        _db.PublishOutboxEvent(tenantId, "Kitchen.TicketAmended", new { TicketId = ticketId, OrderId = orderId, order.VenueId, orderLineItemId, Reason = "LineAdded" });

        await _db.SaveChangesAsync(ct);
        return new TicketOperationResult(true, null, OrderId: orderId);
    }

    /// <summary>
    /// Counterpart to AddLineToTicketAsync: pulls one line off whatever
    /// ticket(s) it's on (normally exactly one, but nothing stops a
    /// pathological case of the same OrderLineItemId appearing twice —
    /// this covers all of them) without touching the rest of that
    /// ticket's lines. If every line on a ticket ends up voided, the
    /// ticket itself is voided too — an empty open ticket sitting on a
    /// KDS screen with nothing left to cook is exactly the bug
    /// VoidTicketsForOrderAsync exists to prevent at the whole-order
    /// level; this is that same guarantee at the single-line level.
    /// </summary>
    public async Task VoidLineOnTicketAsync(Guid orderLineItemId, CancellationToken ct)
    {
        var ticketLines = await _db.Set<KitchenTicketLineItem>()
            .Where(kl => kl.OrderLineItemId == orderLineItemId && !kl.IsVoided)
            .ToListAsync(ct);

        if (ticketLines.Count == 0)
            return;

        var now = DateTimeOffset.UtcNow;
        var affectedTicketIds = ticketLines.Select(kl => kl.TicketId).Distinct().ToList();

        foreach (var kl in ticketLines)
        {
            kl.IsVoided = true;
            kl.VoidedAt = now;
        }

        var tickets = await _db.Set<KitchenTicket>()
            .Where(t => affectedTicketIds.Contains(t.Id))
            .ToListAsync(ct);

        foreach (var ticket in tickets)
        {
            ticket.IsAmended = true;
            ticket.LastAmendedAt = now;

            var stillHasActiveLine = await _db.Set<KitchenTicketLineItem>().AsNoTracking()
                .AnyAsync(kl => kl.TicketId == ticket.Id && !kl.IsVoided, ct);

            if (!stillHasActiveLine && ticket.Status is KitchenTicketStatus.New or KitchenTicketStatus.InProgress)
            {
                ticket.Status = KitchenTicketStatus.Voided;
                ticket.VoidedAt = now;
                ticket.VoidReason = "All line items voided";
            }

            _db.PublishOutboxEvent(ticket.TenantId, "Kitchen.TicketAmended", new { TicketId = ticket.Id, ticket.OrderId, ticket.VenueId, orderLineItemId, Reason = "LineVoided" });
        }

        await _db.SaveChangesAsync(ct);
    }

    public async Task<TicketOperationResult> UpdateTicketStatusAsync(Guid ticketId, KitchenTicketStatus newStatus, CancellationToken ct)
    {
        var ticket = await _db.Set<KitchenTicket>().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null)
            return new TicketOperationResult(false, "Ticket not found.");

        if (!ValidTransitions.TryGetValue(ticket.Status, out var allowed) || !allowed.Contains(newStatus))
            return new TicketOperationResult(false, $"Cannot transition from {ticket.Status} to {newStatus}.");

        ticket.Status = newStatus;
        var now = DateTimeOffset.UtcNow;
        switch (newStatus)
        {
            case KitchenTicketStatus.InProgress: ticket.StartedAt = now; break;
            case KitchenTicketStatus.Ready:
                ticket.ReadyAt = now;
                _metrics.KitchenTicketCompleted(ticket.TenantId, now - ticket.FiredAt);
                break;
            case KitchenTicketStatus.Bumped: ticket.BumpedAt = now; break;
        }

        await _db.SaveChangesAsync(ct);

        // Two signals the controller layer acts on to advance the
        // ORDER's own status (see OrderService.ValidTransitions —
        // Confirmed only advances to Preparing, never straight to
        // Ready, so both signals matter, not just "all ready"):
        //  - first ticket starting work -> order should leave Confirmed
        //    for Preparing
        //  - every ticket reaching Ready/Bumped -> order should advance
        //    to Ready
        var shouldAdvanceToPreparing = newStatus == KitchenTicketStatus.InProgress;
        var allReady = await AllTicketsReadyOrBeyondAsync(ticket.OrderId, ct);

        return new TicketOperationResult(true, null, allReady, shouldAdvanceToPreparing, ticket.OrderId);
    }

    /// <summary>
    /// Closes out any open tickets for an order that's being cancelled
    /// — without this, cancelling an order mid-prep leaves its tickets
    /// stuck in New/InProgress forever with no way to reach a terminal
    /// state, which would quietly corrupt any "active tickets" view a
    /// KDS screen queries.
    /// </summary>
    public async Task VoidTicketsForOrderAsync(Guid orderId, CancellationToken ct)
    {
        await _db.Set<KitchenTicket>()
            .Where(t => t.OrderId == orderId && t.Status != KitchenTicketStatus.Bumped && t.Status != KitchenTicketStatus.Voided)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, KitchenTicketStatus.Voided), ct);
    }

    /// <summary>
    /// True once every non-voided ticket for the order has reached
    /// Ready or Bumped — the signal OrdersController uses to advance
    /// the order itself to OrderStatus.Ready. A fully-voided order
    /// (all tickets voided, e.g. every item cancelled) does NOT count
    /// as "ready" — there's nothing to serve.
    /// </summary>
    private async Task<bool> AllTicketsReadyOrBeyondAsync(Guid orderId, CancellationToken ct)
    {
        var tickets = await _db.Set<KitchenTicket>().AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .Select(t => t.Status)
            .ToListAsync(ct);

        var active = tickets.Where(s => s != KitchenTicketStatus.Voided).ToList();
        if (active.Count == 0)
            return false;

        return active.All(s => s is KitchenTicketStatus.Ready or KitchenTicketStatus.Bumped);
    }
}
