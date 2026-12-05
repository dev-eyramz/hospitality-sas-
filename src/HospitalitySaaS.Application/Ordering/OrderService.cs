using System.Text.Json;
using HospitalitySaaS.Application.Deliveries;
using HospitalitySaaS.Application.Inventory;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Observability;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Ordering;

public record OrderLineRequest(Guid MenuItemId, int Quantity, string? Notes);

public record DeliveryAddressRequest(
    string Street,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country,
    string? Notes,
    decimal? Latitude = null,
    decimal? Longitude = null);

public record PlaceOrderRequest(
    Guid VenueId,
    FulfillmentType FulfillmentType,
    OrderChannel Channel,
    List<OrderLineRequest> Lines,
    Guid? DiningTableId = null,
    string? CustomerName = null,
    string? CustomerPhone = null,
    DeliveryAddressRequest? DeliveryAddress = null,
    Guid? ServedByStaffMemberId = null,
    Guid? CustomerAccountId = null,
    string? ExternalChannel = null,
    string? ExternalOrderId = null,
    string? PaymentMethod = null);

public record OrderOperationResult(
    bool Success, string? Error, Guid? OrderId = null, decimal? Total = null, int? OrderNumber = null);
public record OrderWorkflowOptionsDto(
    IReadOnlyList<string> Statuses,
    IReadOnlyList<string> FulfillmentTypes,
    IReadOnlyList<string> Channels,
    IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedTransitions,
    IReadOnlyList<string> LineMutableStatuses,
    string? CurrencyCode);

/// <summary>
/// Tax is computed per line item via TaxService (see 026_tax_rates.sql
/// for that component's scope — merchant-configured rates, not a
/// jurisdiction-aware tax engine), using each menu item's Category to
/// look up a category-specific rate before falling back to the
/// venue's default. This replaced an earlier flat hardcoded 8% rate
/// that was simply wrong for every venue not literally in an 8%
/// jurisdiction.
/// </summary>
public class OrderService
{
    private sealed record RecipeIngredientSnapshot(Guid InventoryItemId, decimal QuantityRequired);

    // Valid forward transitions. Cancellation is allowed through
    // Preparing only while no kitchen ticket is already Ready or
    // Bumped; prepared items cannot be safely restocked with the rest
    // of the order. Modeled here rather than in the DB because this
    // workflow rule may eventually need tenant-level tuning.
    private static readonly Dictionary<OrderStatus, OrderStatus[]> ValidTransitions = new()
    {
        [OrderStatus.Placed] = new[] { OrderStatus.Confirmed, OrderStatus.Cancelled },
        [OrderStatus.Confirmed] = new[] { OrderStatus.Preparing, OrderStatus.Cancelled },
        [OrderStatus.Preparing] = new[] { OrderStatus.Ready, OrderStatus.Cancelled },
        [OrderStatus.Ready] = new[] { OrderStatus.Completed, OrderStatus.OutForDelivery },
        [OrderStatus.OutForDelivery] = new[] { OrderStatus.Completed },
        [OrderStatus.Completed] = Array.Empty<OrderStatus>(),
        [OrderStatus.Cancelled] = Array.Empty<OrderStatus>(),
    };

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly InventoryService _inventory;
    private readonly TaxService _taxService;
    private readonly BusinessMetrics _metrics;

    public OrderService(AppDbContext db, ITenantContext tenantContext, InventoryService inventory, TaxService taxService, BusinessMetrics metrics)
    {
        _db = db;
        _tenantContext = tenantContext;
        _inventory = inventory;
        _taxService = taxService;
        _metrics = metrics;
    }

    public async Task<OrderOperationResult> PlaceOrderAsync(PlaceOrderRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new OrderOperationResult(false, "No tenant resolved for this request.");

        if (request.Lines.Count == 0)
            return new OrderOperationResult(false, "Order must have at least one line item.");

        var paymentMethod = request.PaymentMethod?.Trim().ToLowerInvariant();
        if (paymentMethod is not null && paymentMethod is not ("cash" or "mobile_money" or "card" or "bank_transfer"))
            return new OrderOperationResult(false, "Payment method must be cash, mobile_money, card, or bank_transfer.");

        if (request.FulfillmentType == FulfillmentType.DineIn && request.DiningTableId is null)
            return new OrderOperationResult(false, "Dine-in orders require a table.");

        if (request.FulfillmentType == FulfillmentType.Delivery && string.IsNullOrWhiteSpace(request.DeliveryAddress?.Street))
            return new OrderOperationResult(false, "Delivery orders require at least a street address.");
        if (request.DeliveryAddress is { } deliveryAddress
            && ((deliveryAddress.Latitude is null) != (deliveryAddress.Longitude is null)
                || deliveryAddress.Latitude is < -90 or > 90
                || deliveryAddress.Longitude is < -180 or > 180))
            return new OrderOperationResult(false, "Delivery map coordinates must be supplied together and within valid ranges.");

        if ((request.ExternalChannel is null) != (request.ExternalOrderId is null))
            return new OrderOperationResult(false, "External channel and external order ID must be provided together.");
        if (request.ExternalChannel is not null
            && (request.ExternalChannel is not ("meta" or "jumia" or "bolt_food" or "uber_eats")
                || string.IsNullOrWhiteSpace(request.ExternalOrderId)
                || request.ExternalOrderId.Length > 200))
            return new OrderOperationResult(false, "External order identifiers are invalid.");

        var tenantId = _tenantContext.TenantId.Value;
        if (request.ExternalChannel is not null)
        {
            var existingOrderId = await _db.Orders
                .Where(order => order.ExternalChannel == request.ExternalChannel
                    && order.ExternalOrderId == request.ExternalOrderId
                    && order.VenueId == request.VenueId)
                .Select(order => order.Id)
                .FirstOrDefaultAsync(ct);
            if (existingOrderId != Guid.Empty)
                return new OrderOperationResult(true, null, existingOrderId);
        }

        // Load and validate every requested menu item up front, before
        // touching inventory or starting the transaction.
        var menuItemIds = request.Lines.Select(l => l.MenuItemId).Distinct().ToList();
        var menuItems = await _db.Set<MenuItem>()
            .AsNoTracking()
            .Where(m => menuItemIds.Contains(m.Id))
            .Include(m => m.Ingredients)
            .ToDictionaryAsync(m => m.Id, ct);

        foreach (var line in request.Lines)
        {
            if (!menuItems.TryGetValue(line.MenuItemId, out var item))
                return new OrderOperationResult(false, $"Menu item {line.MenuItemId} not found.");

            if (item.VenueId != request.VenueId)
                return new OrderOperationResult(false, $"Menu item '{item.Name}' does not belong to this venue.");

            if (!item.IsActive || !item.IsAvailable)
                return new OrderOperationResult(false, $"'{item.Name}' is not currently available.");

            if (line.Quantity <= 0)
                return new OrderOperationResult(false, $"Quantity for '{item.Name}' must be positive.");
        }

        // Explode recipes and aggregate required consumption PER
        // INGREDIENT across all lines — two different menu items
        // sharing an ingredient (e.g. two pizzas both using the same
        // mozzarella) must be checked against their COMBINED draw on
        // that one inventory item, not checked independently (checking
        // independently could pass two checks that individually look
        // fine but together overdraw the item).
        var orderId = Guid.NewGuid();
        var requiredByIngredient = new Dictionary<Guid, decimal>();
        foreach (var line in request.Lines)
        {
            var item = menuItems[line.MenuItemId];
            foreach (var ingredient in item.Ingredients)
            {
                var needed = ingredient.QuantityRequired * line.Quantity;
                requiredByIngredient[ingredient.InventoryItemId] =
                    requiredByIngredient.GetValueOrDefault(ingredient.InventoryItemId) + needed;
            }
        }

        // Explicit transaction: this method mixes ExecuteUpdateAsync
        // (executes immediately) with tracked-entity SaveChangesAsync
        // (deferred) across MULTIPLE inventory items plus the new
        // order/lines/movements — all of it needs to commit or roll
        // back as one unit. See InventoryService's class doc comment
        // for why this is a deliberate, scoped exception to the
        // "no request-level transactions" rule elsewhere, not a
        // contradiction of it.
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        if (request.ExternalChannel is not null)
        {
            var idempotencyKey = $"{tenantId:N}:{request.VenueId:N}:{request.ExternalChannel}:{request.ExternalOrderId}";
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({idempotencyKey}, 0))", ct);

            var existingOrderId = await _db.Orders
                .Where(order => order.ExternalChannel == request.ExternalChannel
                    && order.ExternalOrderId == request.ExternalOrderId
                    && order.VenueId == request.VenueId)
                .Select(order => order.Id)
                .FirstOrDefaultAsync(ct);
            if (existingOrderId != Guid.Empty)
            {
                await transaction.CommitAsync(ct);
                return new OrderOperationResult(true, null, existingOrderId);
            }
        }

        foreach (var (inventoryItemId, quantity) in requiredByIngredient)
        {
            var result = await _inventory.TryDecrementAsync(inventoryItemId, quantity, orderId, ct);
            if (!result.Success)
            {
                await transaction.RollbackAsync(ct);
                _metrics.OrderPlacementFailed(tenantId, "insufficient_stock");
                return new OrderOperationResult(false, $"Insufficient stock: {result.Error}");
            }
        }

        if (request.DiningTableId is not null)
        {
            var tableRows = await _db.Set<DiningTable>()
                .Where(t => t.Id == request.DiningTableId
                    && t.VenueId == request.VenueId
                    && t.Status == TableStatus.Available)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TableStatus.Occupied), ct);

            if (tableRows == 0)
            {
                await transaction.RollbackAsync(ct);
                return new OrderOperationResult(false, "Dining table not found for this venue.");
            }
        }

        // Per-venue, per-day order number — see 019_orders.sql for the
        // atomic-upsert mechanics and the UTC-day-not-venue-local-day
        // caveat. orderDate is computed once here and reused for both
        // the function call and the stored order_date column so they
        // can never disagree even if this method runs right at a UTC
        // day boundary.
        var orderDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var orderNumber = await _db.Database
            .SqlQuery<int>($"SELECT next_order_number({request.VenueId}, {orderDate}) AS \"Value\"")
            .SingleAsync(ct);

        var order = new Order
        {
            Id = orderId,
            TenantId = tenantId,
            VenueId = request.VenueId,
            OrderDate = orderDate,
            OrderNumber = orderNumber,
            FulfillmentType = request.FulfillmentType,
            Channel = request.Channel,
            Status = OrderStatus.Placed,
            DiningTableId = request.DiningTableId,
            CustomerAccountId = request.CustomerAccountId,
            CustomerName = request.CustomerName,
            CustomerPhone = request.CustomerPhone,
            ServedByStaffMemberId = request.ServedByStaffMemberId,
            PaymentMethod = paymentMethod,
            ExternalChannel = request.ExternalChannel,
            ExternalOrderId = request.ExternalOrderId,
            DeliveryStreet = request.DeliveryAddress?.Street,
            DeliveryCity = request.DeliveryAddress?.City,
            DeliveryRegion = request.DeliveryAddress?.Region,
            DeliveryPostalCode = request.DeliveryAddress?.PostalCode,
            DeliveryCountry = request.DeliveryAddress?.Country,
            DeliveryNotes = request.DeliveryAddress?.Notes,
            DeliveryLatitude = request.DeliveryAddress?.Latitude,
            DeliveryLongitude = request.DeliveryAddress?.Longitude,
            PlacedAt = DateTimeOffset.UtcNow,
            PaymentStatus = PaymentStatus.Unpaid
        };

        // Tax computed PER LINE, not on the subtotal as a whole — a
        // venue with an alcohol-specific rate needs a $12 cocktail and
        // a $12 appetizer to be taxed differently even though they're
        // the same price. See TaxService for the category/default
        // lookup and its fail-safe (0%, logged) behavior when
        // unconfigured.
        decimal subtotal = 0;
        decimal tax = 0;
        foreach (var line in request.Lines)
        {
            var item = menuItems[line.MenuItemId];
            var lineTotal = item.Price * line.Quantity;
            subtotal += lineTotal;

            var rate = await _taxService.GetApplicableRateAsync(request.VenueId, item.Category, ct);
            var lineTax = Math.Round(lineTotal * rate, 2);
            tax += lineTax;

            order.LineItems.Add(new OrderLineItem
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                OrderId = order.Id,
                MenuItemId = item.Id,
                MenuItemNameSnapshot = item.Name,
                Quantity = line.Quantity,
                UnitPrice = item.Price,
                LineTotal = lineTotal,
                TaxAmount = lineTax,
                RecipeSnapshot = CaptureRecipe(item),
                Notes = line.Notes
            });
        }

        order.Subtotal = subtotal;
        order.Tax = tax;
        order.TipAmount = 0; // tips are added later, via SetTipAsync — see that method's doc comment for why
        order.Total = order.Subtotal + order.Tax + order.TipAmount - order.DiscountAmount;

        _db.Set<Order>().Add(order);
        var customerEmail = order.CustomerAccountId.HasValue
            ? await _db.CustomerAccounts.AsNoTracking()
                .Where(account => account.TenantId == tenantId && account.Id == order.CustomerAccountId.Value)
                .Select(account => account.Email)
                .FirstOrDefaultAsync(ct)
            : null;

        _db.PublishOutboxEvent(tenantId, "Order.Placed", new
        {
            OrderId = order.Id,
            OrderNumber = order.OrderNumber,
            order.VenueId,
            order.FulfillmentType,
            order.Channel,
            CustomerEmail = customerEmail,
            order.CustomerPhone,
            order.Total,
            LineCount = order.LineItems.Count
        });

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        _metrics.OrderPlaced(tenantId, order.VenueId, order.FulfillmentType.ToString());

        return new OrderOperationResult(true, null, order.Id, order.Total, order.OrderNumber);
    }

    /// <summary>
    /// Tips are commonly decided AFTER the order is placed — at the
    /// card-reader tip screen, at payment time — not necessarily known
    /// when the food is ordered. This is the entry point for that.
    /// Only allowed while the order is still Unpaid: once a payment
    /// has succeeded, the amount actually charged is fixed, and
    /// changing TipAmount afterward would desync the order's Total
    /// from what the customer was actually billed. Adjusting a tip
    /// after payment (a correction, a dispute) is a refund/re-charge
    /// concern, not a field update — out of scope here, same category
    /// as the rest of this system's payment-adjustment gaps.
    /// </summary>
    public async Task<OrderOperationResult> SetTipAsync(Guid orderId, decimal tipAmount, CancellationToken ct)
    {
        if (tipAmount < 0)
            return new OrderOperationResult(false, "Tip amount cannot be negative.");

        var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new OrderOperationResult(false, "Order not found.");

        if (await HasPaymentActivityAsync(orderId, ct))
            return new OrderOperationResult(false, "Refund or reconcile the order's payment before changing its tip.");

        order.TipAmount = tipAmount;
        order.Total = order.Subtotal + order.Tax + order.TipAmount - order.DiscountAmount;

        await _db.SaveChangesAsync(ct);
        return new OrderOperationResult(true, null, order.Id);
    }

    public async Task<OrderOperationResult> UpdateStatusAsync(Guid orderId, OrderStatus newStatus, CancellationToken ct)
    {
        await using var transaction = _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;

        var order = await _db.Set<Order>()
            .FromSqlInterpolated($"SELECT * FROM orders WHERE id = {orderId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (order is null)
        {
            if (transaction is not null)
                await transaction.RollbackAsync(ct);
            return new OrderOperationResult(false, "Order not found.");
        }

        if (await HasPaymentActivityAsync(orderId, ct))
        {
            if (transaction is not null)
                await transaction.RollbackAsync(ct);
            return new OrderOperationResult(false, "Refund or reconcile the order's payment before cancelling it.");
        }

        if (!ValidTransitions.TryGetValue(order.Status, out var allowed) || !allowed.Contains(newStatus))
        {
            if (transaction is not null)
                await transaction.RollbackAsync(ct);
            return new OrderOperationResult(false, $"Cannot transition from {order.Status} to {newStatus}.");
        }

        if (newStatus == OrderStatus.Cancelled)
        {
            if (await HasPreparedKitchenTicketsAsync(orderId, ct))
            {
                if (transaction is not null)
                    await transaction.RollbackAsync(ct);
                return new OrderOperationResult(false, "Cannot cancel an order after any kitchen ticket is ready or served.");
            }

            var cancellation = await CancelInternalAsync(order, "Cancelled via status update", ct);
            if (transaction is not null && cancellation.Success)
                await transaction.CommitAsync(ct);
            else if (transaction is not null)
                await transaction.RollbackAsync(ct);
            return cancellation;
        }

        order.Status = newStatus;
        switch (newStatus)
        {
            case OrderStatus.Ready:
                order.ReadyAt = DateTimeOffset.UtcNow;
                if (order.FulfillmentType == FulfillmentType.Delivery
                    && !await _db.Deliveries.AnyAsync(delivery => delivery.OrderId == order.Id, ct))
                {
                    _db.Deliveries.Add(new Delivery
                    {
                        Id = Guid.NewGuid(),
                        TenantId = order.TenantId,
                        OrderId = order.Id,
                        VenueId = order.VenueId,
                        DeliveryAddress = DeliveryService.FormatDeliveryAddress(order),
                        DeliveryLatitude = order.DeliveryLatitude,
                        DeliveryLongitude = order.DeliveryLongitude,
                        CreatedAt = DateTimeOffset.UtcNow
                    });
                }
                break;
            case OrderStatus.Completed:
                order.CompletedAt = DateTimeOffset.UtcNow;
                if (order.DiningTableId is not null)
                {
                    await _db.Set<DiningTable>()
                        .Where(t => t.Id == order.DiningTableId)
                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TableStatus.Available), ct);
                }
                break;
        }

        var customerEmail = order.CustomerAccountId.HasValue
            ? await _db.CustomerAccounts.AsNoTracking()
                .Where(account => account.TenantId == order.TenantId && account.Id == order.CustomerAccountId.Value)
                .Select(account => account.Email)
                .FirstOrDefaultAsync(ct)
            : null;
        _db.PublishOutboxEvent(order.TenantId, "Order.StatusChanged", new
        {
            OrderId = order.Id,
            order.OrderNumber,
            order.VenueId,
            NewStatus = newStatus.ToString(),
            order.CustomerPhone,
            CustomerEmail = customerEmail
        });
        await _db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);

        return new OrderOperationResult(true, null, order.Id);
    }

    public async Task<OrderOperationResult> CancelAsync(Guid orderId, string reason, CancellationToken ct)
    {
        await using var transaction = _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;

        var order = await _db.Set<Order>()
            .FromSqlInterpolated($"SELECT * FROM orders WHERE id = {orderId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (order is null)
        {
            if (transaction is not null)
                await transaction.RollbackAsync(ct);
            return new OrderOperationResult(false, "Order not found.");
        }

        if (await HasPaymentActivityAsync(orderId, ct))
        {
            if (transaction is not null)
                await transaction.RollbackAsync(ct);
            return new OrderOperationResult(false, "Refund or reconcile the order's payment before cancelling it.");
        }

        if (!ValidTransitions.TryGetValue(order.Status, out var allowed) || !allowed.Contains(OrderStatus.Cancelled))
        {
            if (transaction is not null)
                await transaction.RollbackAsync(ct);
            return new OrderOperationResult(false, $"Order in status {order.Status} can no longer be cancelled.");
        }

        if (await HasPreparedKitchenTicketsAsync(orderId, ct))
        {
            if (transaction is not null)
                await transaction.RollbackAsync(ct);
            return new OrderOperationResult(false, "Cannot cancel an order after any kitchen ticket is ready or served.");
        }

        var result = await CancelInternalAsync(order, reason, ct);
        if (transaction is not null && result.Success)
            await transaction.CommitAsync(ct);
        else if (transaction is not null)
            await transaction.RollbackAsync(ct);
        return result;
    }

    private Task<bool> HasPreparedKitchenTicketsAsync(Guid orderId, CancellationToken ct) =>
        _db.Set<KitchenTicket>().AsNoTracking()
            .AnyAsync(ticket => ticket.OrderId == orderId
                && (ticket.Status == KitchenTicketStatus.Ready || ticket.Status == KitchenTicketStatus.Bumped), ct);

    private async Task<bool> HasPaymentActivityAsync(Guid orderId, CancellationToken ct) =>
        await _db.Set<Payment>().AsNoTracking().AnyAsync(payment =>
                payment.OrderId == orderId
                && (payment.Status == PaymentRecordStatus.Pending
                    || payment.Status == PaymentRecordStatus.Succeeded
                    || payment.Status == PaymentRecordStatus.Refunded), ct)
            || await _db.Set<OrderSplit>().AsNoTracking().AnyAsync(split =>
                split.OrderId == orderId && split.PaymentStatus != SplitPaymentStatus.Unpaid, ct);

    // Statuses in which the order's line items are still safe to
    // mutate. Preparing is included — see KitchenTicketService's
    // AddLineToTicketAsync/VoidLineOnTicketAsync, which push the
    // change onto the already-fired ticket (append a line / void a
    // line) rather than requiring the ticket not exist yet. Excluded
    // past that point (Ready/OutForDelivery/Completed/Cancelled)
    // because by then the food is plated or already served — a "line
    // change" at that point isn't a kitchen-ticket amendment problem
    // anymore, it's a new order (extra item) or a comp (removed item
    // the guest already got), both of which have their own endpoints.
    private static readonly OrderStatus[] LineMutableStatuses =
        { OrderStatus.Placed, OrderStatus.Confirmed, OrderStatus.Preparing };

    public static OrderWorkflowOptionsDto GetWorkflowOptions(string? currencyCode) =>
        new(
            Enum.GetNames<OrderStatus>(),
            Enum.GetNames<FulfillmentType>(),
            Enum.GetNames<OrderChannel>(),
            ValidTransitions.ToDictionary(
                transition => transition.Key.ToString(),
                transition => (IReadOnlyList<string>)transition.Value.Select(status => status.ToString()).ToArray()),
            LineMutableStatuses.Select(status => status.ToString()).ToArray(),
            currencyCode);

    /// <summary>
    /// Adds one line to an existing order — same availability/
    /// inventory checks as PlaceOrderAsync's per-line path, just for a
    /// single line against an order that already exists. Recomputes
    /// Subtotal/Tax/Total from scratch afterward rather than
    /// incrementing them, so this can never drift from "sum of current
    /// non-voided lines" no matter how many times it's called.
    ///
    /// Does NOT touch kitchen tickets itself — see OrdersController's
    /// orchestration of this alongside
    /// KitchenTicketService.AddLineToTicketAsync, same
    /// OrderService/KitchenTicketService decoupling this codebase uses
    /// for order-confirm -> ticket-generation.
    /// </summary>
    public async Task<OrderOperationResult> AddLineAsync(Guid orderId, OrderLineRequest line, CancellationToken ct)
    {
        var order = await _db.Set<Order>().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new OrderOperationResult(false, "Order not found.");

        if (!LineMutableStatuses.Contains(order.Status))
            return new OrderOperationResult(false, $"Cannot add a line to an order in status {order.Status}.");

        if (line.Quantity <= 0)
            return new OrderOperationResult(false, "Quantity must be positive.");

        var item = await _db.Set<MenuItem>().AsNoTracking().Include(m => m.Ingredients)
            .FirstOrDefaultAsync(m => m.Id == line.MenuItemId, ct);
        if (item is null || item.VenueId != order.VenueId)
            return new OrderOperationResult(false, "Menu item not found for this venue.");
        if (!item.IsActive || !item.IsAvailable)
            return new OrderOperationResult(false, $"'{item.Name}' is not currently available.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        foreach (var ingredient in item.Ingredients)
        {
            var result = await _inventory.TryDecrementAsync(
                ingredient.InventoryItemId, ingredient.QuantityRequired * line.Quantity, order.Id, ct);
            if (!result.Success)
            {
                await transaction.RollbackAsync(ct);
                return new OrderOperationResult(false, $"Insufficient stock: {result.Error}");
            }
        }

        var lineTotal = item.Price * line.Quantity;
        var rate = await _taxService.GetApplicableRateAsync(order.VenueId, item.Category, ct);
        var lineTax = Math.Round(lineTotal * rate, 2);

        order.LineItems.Add(new OrderLineItem
        {
            Id = Guid.NewGuid(),
            TenantId = order.TenantId,
            OrderId = order.Id,
            MenuItemId = item.Id,
            MenuItemNameSnapshot = item.Name,
            Quantity = line.Quantity,
            UnitPrice = item.Price,
            LineTotal = lineTotal,
            TaxAmount = lineTax,
            RecipeSnapshot = CaptureRecipe(item),
            Notes = line.Notes
        });

        RecomputeOrderTotals(order);

        _db.PublishOutboxEvent(order.TenantId, "Order.LineAdded", new { OrderId = order.Id, item.Id, line.Quantity });

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new OrderOperationResult(true, null, order.Id);
    }

    /// <summary>
    /// Marks one line voided and restocks exactly what that line drew
    /// (recomputed from its own recipe snapshot, same approach
    /// CancelInternalAsync uses for a whole order). Does NOT touch
    /// kitchen tickets itself — see
    /// KitchenTicketService.VoidLineOnTicketAsync and
    /// OrdersController's orchestration of the two together.
    /// </summary>
    public async Task<OrderOperationResult> VoidLineAsync(Guid orderId, Guid lineItemId, string reason, CancellationToken ct)
    {
        var order = await _db.Set<Order>().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new OrderOperationResult(false, "Order not found.");

        if (!LineMutableStatuses.Contains(order.Status))
            return new OrderOperationResult(false, $"Cannot void a line on an order in status {order.Status}.");

        var lineItem = order.LineItems.FirstOrDefault(l => l.Id == lineItemId);
        if (lineItem is null)
            return new OrderOperationResult(false, "Line item not found on this order.");
        if (await HasPaymentActivityAsync(orderId, ct))
            return new OrderOperationResult(false, "Refund or reconcile the order's payment before voiding a line.");
        if (lineItem.IsVoided)
            return new OrderOperationResult(false, "Line item is already voided.");
        if (order.LineItems.Count(l => !l.IsVoided) <= 1)
            return new OrderOperationResult(false, "Cannot void the only remaining line — cancel the order instead.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var recipe = await GetRecipeSnapshotAsync(lineItem, ct);
        foreach (var ingredient in recipe)
        {
            await _inventory.RestockAsync(
                ingredient.InventoryItemId, ingredient.QuantityRequired * lineItem.Quantity, order.Id,
                StockMovementType.Adjusted, $"Restock from voided line {lineItem.Id}", ct);
        }

        lineItem.IsVoided = true;
        lineItem.VoidedAt = DateTimeOffset.UtcNow;
        lineItem.VoidReason = reason;

        RecomputeOrderTotals(order);

        _db.PublishOutboxEvent(order.TenantId, "Order.LineVoided", new { OrderId = order.Id, LineItemId = lineItem.Id, Reason = reason });

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new OrderOperationResult(true, null, order.Id);
    }

    /// <summary>
    /// A flat discount, distinct from CompAsync below: this reduces
    /// Total by a manager-specified amount but leaves Subtotal/Tax as
    /// the true record of what was ordered — the discount is a
    /// separate, visible line on the order, not a rewrite of what was
    /// sold. Clamped so a discount can never push Total negative.
    /// </summary>
    public async Task<OrderOperationResult> ApplyDiscountAsync(Guid orderId, decimal amount, string reason, CancellationToken ct)
    {
        if (amount < 0)
            return new OrderOperationResult(false, "Discount amount cannot be negative.");

        var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new OrderOperationResult(false, "Order not found.");
        if (await HasPaymentActivityAsync(orderId, ct))
            return new OrderOperationResult(false, "Refund or reconcile the order's payment before changing its discount.");
        if (amount > order.Subtotal + order.Tax)
            return new OrderOperationResult(false, "Discount cannot exceed the order's subtotal plus tax.");

        order.DiscountAmount = amount;
        order.DiscountReason = reason;
        order.Total = order.Subtotal + order.Tax + order.TipAmount - order.DiscountAmount;

        await _db.SaveChangesAsync(ct);
        return new OrderOperationResult(true, null, order.Id);
    }

    /// <summary>
    /// A full manager comp — zeroes out food/tax cost entirely
    /// (any tip stands, since that's the customer's money to the
    /// server, not the house's to comp). Recorded who and when
    /// separately from a partial discount's reason-only trail, since
    /// "who authorized giving away the whole check" is the detail an
    /// owner actually audits for.
    /// </summary>
    public async Task<OrderOperationResult> CompAsync(Guid orderId, Guid compedByStaffId, string reason, CancellationToken ct)
    {
        var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new OrderOperationResult(false, "Order not found.");
        if (await HasPaymentActivityAsync(orderId, ct))
            return new OrderOperationResult(false, "Refund or reconcile the order's payment before comping it.");

        order.DiscountAmount = order.Subtotal + order.Tax;
        order.DiscountReason = reason;
        order.CompedByStaffId = compedByStaffId;
        order.CompedAt = DateTimeOffset.UtcNow;
        order.Total = order.TipAmount;

        _db.PublishOutboxEvent(order.TenantId, "Order.Comped", new { OrderId = order.Id, compedByStaffId, Reason = reason });

        await _db.SaveChangesAsync(ct);
        return new OrderOperationResult(true, null, order.Id);
    }

    public async Task<OrderOperationResult> UpdateNotesAsync(Guid orderId, string? customerName, string? customerPhone, string? notes, CancellationToken ct)
    {
        var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new OrderOperationResult(false, "Order not found.");
        if (order.Status is OrderStatus.Completed or OrderStatus.Cancelled)
            return new OrderOperationResult(false, $"Cannot edit a {order.Status} order.");

        if (customerName is not null) order.CustomerName = customerName;
        if (customerPhone is not null) order.CustomerPhone = customerPhone;
        if (notes is not null) order.Notes = notes;

        await _db.SaveChangesAsync(ct);
        return new OrderOperationResult(true, null, order.Id);
    }

    private static void RecomputeOrderTotals(Order order)
    {
        var activeLines = order.LineItems.Where(l => !l.IsVoided).ToList();
        order.Subtotal = activeLines.Sum(l => l.LineTotal);
        order.Tax = activeLines.Sum(l => l.TaxAmount);
        order.DiscountAmount = Math.Min(order.DiscountAmount, order.Subtotal + order.Tax);
        order.Total = order.Subtotal + order.Tax + order.TipAmount - order.DiscountAmount;
    }

    private async Task<OrderOperationResult> CancelInternalAsync(Order order, string reason, CancellationToken ct)
    {
        await using var transaction = _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;

        // Restock everything this order consumed. Aggregated the same
        // way PlaceOrderAsync computed the draw, recomputed from the
        // order's own line items (snapshotted quantities) rather than
        // re-reading current menu_item_ingredients — a recipe change
        // after the order was placed must not affect how much gets
        // restocked on cancellation.
        var lineItems = await _db.Set<OrderLineItem>().AsNoTracking()
            .Where(l => l.OrderId == order.Id && !l.IsVoided)
            .ToListAsync(ct);
        var legacyMenuItemIds = lineItems
            .Where(l => l.RecipeSnapshot == null)
            .Select(l => l.MenuItemId)
            .Distinct()
            .ToList();
        var legacyRecipes = legacyMenuItemIds.Count == 0
            ? new List<MenuItemIngredient>()
            : await _db.Set<MenuItemIngredient>().AsNoTracking()
                .Where(r => legacyMenuItemIds.Contains(r.MenuItemId))
                .ToListAsync(ct);

        var toRestock = new Dictionary<Guid, decimal>();
        foreach (var line in lineItems)
        {
            var recipe = line.RecipeSnapshot is null
                ? legacyRecipes
                    .Where(r => r.MenuItemId == line.MenuItemId)
                    .Select(r => new RecipeIngredientSnapshot(r.InventoryItemId, r.QuantityRequired))
                : DeserializeRecipe(line.RecipeSnapshot);

            foreach (var ingredient in recipe)
            {
                var qty = ingredient.QuantityRequired * line.Quantity;
                toRestock[ingredient.InventoryItemId] = toRestock.GetValueOrDefault(ingredient.InventoryItemId) + qty;
            }
        }

        foreach (var (inventoryItemId, quantity) in toRestock)
        {
            await _inventory.RestockAsync(inventoryItemId, quantity, order.Id, StockMovementType.Adjusted,
                $"Restock from cancelled order {order.Id}", ct);
        }

        if (order.DiningTableId is not null)
        {
            await _db.Set<DiningTable>()
                .Where(t => t.Id == order.DiningTableId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TableStatus.Available), ct);
        }

        order.Status = OrderStatus.Cancelled;
        order.CancelledAt = DateTimeOffset.UtcNow;
        order.CancellationReason = reason;

        var customerEmail = order.CustomerAccountId.HasValue
            ? await _db.CustomerAccounts.AsNoTracking()
                .Where(account => account.TenantId == order.TenantId && account.Id == order.CustomerAccountId.Value)
                .Select(account => account.Email)
                .FirstOrDefaultAsync(ct)
            : null;
        _db.PublishOutboxEvent(order.TenantId, "Order.Cancelled", new
        {
            OrderId = order.Id,
            OrderNumber = order.OrderNumber,
            NewStatus = OrderStatus.Cancelled.ToString(),
            CustomerEmail = customerEmail,
            order.CustomerPhone,
            Reason = reason
        });

        await _db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);

        return new OrderOperationResult(true, null, order.Id);
    }

    private static string CaptureRecipe(MenuItem menuItem) =>
        JsonSerializer.Serialize(menuItem.Ingredients.Select(i =>
            new RecipeIngredientSnapshot(i.InventoryItemId, i.QuantityRequired)));

    private static IReadOnlyList<RecipeIngredientSnapshot> DeserializeRecipe(string json) =>
        JsonSerializer.Deserialize<List<RecipeIngredientSnapshot>>(json)
        ?? throw new InvalidOperationException("Stored order recipe snapshot is invalid.");

    private async Task<IReadOnlyList<RecipeIngredientSnapshot>> GetRecipeSnapshotAsync(
        OrderLineItem lineItem, CancellationToken ct)
    {
        if (lineItem.RecipeSnapshot is not null)
            return DeserializeRecipe(lineItem.RecipeSnapshot);

        return await _db.Set<MenuItemIngredient>().AsNoTracking()
            .Where(r => r.MenuItemId == lineItem.MenuItemId)
            .Select(r => new RecipeIngredientSnapshot(r.InventoryItemId, r.QuantityRequired))
            .ToListAsync(ct);
    }
}
