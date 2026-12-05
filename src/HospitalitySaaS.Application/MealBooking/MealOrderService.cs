using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.MealBooking;

/// <summary>
/// Handles meal order placement, cut-off logic, status transitions,
/// and kitchen aggregation reports.
/// </summary>
public class MealOrderService
{
    private readonly AppDbContext _db;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;
    private readonly MealTypeCatalogService _mealTypes;

    public MealOrderService(
        AppDbContext db,
        TenantSessionCommandInterceptor sessionInterceptor,
        MealTypeCatalogService mealTypes)
    {
        _db = db;
        _sessionInterceptor = sessionInterceptor;
        _mealTypes = mealTypes;
    }

    // DTOs
    public record MealOrderDto(
        Guid Id, Guid ContractEntityId, Guid MemberId,
        string MemberName, DateOnly MealDate, string MealType,
        string MenuItemName, int Quantity, decimal UnitPrice, decimal TotalPrice,
        Dictionary<string, object>? Preferences, string Status,
        DateTimeOffset? CutoffTime, DateTimeOffset? ServedAt,
        decimal EntityCoveredAmount, decimal MemberCopayAmount,
        DateTimeOffset CreatedAt
    );

    public record TenantMealBookingDto(
        Guid Id, string MemberName, string? MemberPhone, string ContractEntityName,
        DateOnly MealDate, string MealType, string MenuItemName, int Quantity,
        string Status, DateTimeOffset CreatedAt
    );

    public record PlaceOrderRequest(
        Guid MemberId, DateOnly MealDate, string MealType,
        string MenuItemName, Guid? MenuItemId,
        int Quantity = 1, Dictionary<string, object>? Preferences = null,
        Guid? TeamOrderRequestId = null
    );

    public record BulkPlaceOrderRequest(
        Guid MemberId, List<OrderSelection> Selections
    );

    public record OrderSelection(
        DateOnly MealDate, string MealType,
        string MenuItemName, Guid? MenuItemId,
        int Quantity = 1, Dictionary<string, object>? Preferences = null
    );

    public record KitchenSummaryDto(
        DateOnly DeliveryDate, int TotalOrders,
        Dictionary<string, int> MealTypeBreakdown,
        Dictionary<string, int> DietaryBreakdown,
        List<KitchenOrderLineDto> OrderLines,
        Dictionary<string, decimal> TotalValueByCurrency
    );

    public record KitchenOrderLineDto(
        string MenuItemName, int Quantity,
        Dictionary<string, int> PreferenceCounts
    );

    /// <summary>
    /// Places a meal order for a member. Validates cut-off times,
    /// allowance caps, and credit balance.
    /// </summary>
    public Task<MealOrderDto> PlaceOrderAsync(Guid entityId, PlaceOrderRequest request, CancellationToken ct) =>
        PlaceOrderInternalAsync(entityId, request, isAdditionalMealItemInBatch: false, ct);

    private async Task<MealOrderDto> PlaceOrderInternalAsync(
        Guid entityId,
        PlaceOrderRequest request,
        bool isAdditionalMealItemInBatch,
        CancellationToken ct)
    {
        var mealType = MealTypeCatalogService.NormalizeCode(request.MealType);
        var activeMealTypes = await _mealTypes.GetActiveCodesAsync(_db.CurrentTenantId, ct);
        if (mealType is null || !activeMealTypes.Contains(mealType, StringComparer.Ordinal))
            throw new InvalidOperationException("Select an active meal type from this tenant's catalog.");

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;
        var entity = await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {_db.CurrentTenantId} AND id = {entityId} FOR UPDATE")
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Contract entity not found.");

        var member = await _db.EntityMembers
            .Include(m => m.Preferences)
            .FirstOrDefaultAsync(m => m.Id == request.MemberId && m.ContractEntityId == entityId, ct)
            ?? throw new InvalidOperationException("Member not found.");

        if (!member.IsActive)
            throw new InvalidOperationException("Member is not active.");
        if (entity.Status != "ACTIVE")
            throw new InvalidOperationException("Contract entity is not active.");
        if (entity.BillingMode == BillingMode.PayAsYouEat
            && entity.PayAsYouEatCollectionDays is not (>= 1 and <= 365))
            throw new InvalidOperationException("The tenant has not configured a valid Pay As You Eat payment window.");
        if (request.Quantity is < 1 or > 1000)
            throw new InvalidOperationException("Order quantity must be between 1 and 1000.");

        if (request.TeamOrderRequestId is { } teamRequestId)
        {
            var existing = await _db.MealOrders.Include(order => order.Member)
                .FirstOrDefaultAsync(order => order.TenantId == entity.TenantId
                    && order.TeamOrderRequestId == teamRequestId, ct);
            if (existing is not null)
            {
                if (existing.ContractEntityId != entityId || existing.MemberId != member.Id)
                    throw new InvalidOperationException("The team order request is already linked to a different meal order.");
                return ToDto(existing, member);
            }

            var teamRequestIsValid = await _db.TeamMealOrderRequests.AnyAsync(teamRequest =>
                teamRequest.Id == teamRequestId
                && teamRequest.TenantId == entity.TenantId
                && teamRequest.ContractEntityId == entityId
                && teamRequest.MemberId == request.MemberId
                && teamRequest.Status == "AWAITING_APPROVAL", ct);
            if (!teamRequestIsValid)
                throw new InvalidOperationException("The team order request is no longer awaiting approval.");
        }

        // Check cut-off time
        var cutoffTime = request.MealDate.ToDateTime(TimeOnly.MinValue).AddDays(-1)
            .AddHours(24 - entity.CutoffHoursBefore);
        if (DateTime.UtcNow > cutoffTime)
            throw new InvalidOperationException($"Orders for {request.MealDate} have passed the cut-off time.");

        // Check if member already has an order for this date+mealType
        var existingOrder = await _db.MealOrders
            .AnyAsync(o => o.MemberId == member.Id && o.MealDate == request.MealDate
                && o.MealType == mealType && o.Status != "CANCELLED", ct);
        if (existingOrder && !isAdditionalMealItemInBatch)
            throw new InvalidOperationException("Member already has an order for this date and meal type.");

        var memberPeriodSpend = 0m;
        var memberPeriodMeals = 0;
        if (request.TeamOrderRequestId is not null)
        {
            if (member.PersonalAllowanceAmount is null || member.PersonalMealCountLimit is null
                || member.PersonalAllowancePeriod is null)
                throw new InvalidOperationException("The member does not have a meal budget and meal-count allocation.");

            var activeMemberAllocations = await (
                from candidate in _db.EntityMembers
                join account in _db.CustomerAccounts on candidate.Id equals account.EntityMemberId
                where candidate.ContractEntityId == entityId && candidate.IsActive
                    && account.ContractEntityId == entityId
                    && account.TenantId == entity.TenantId
                    && account.TeamRole == "Member" && account.IsActive
                select new { candidate.PersonalAllowanceAmount, candidate.PersonalMealCountLimit, candidate.PersonalAllowancePeriod })
                .ToListAsync(ct);
            var allocationTotal = activeMemberAllocations.Sum(candidate => candidate.PersonalAllowanceAmount ?? 0m);
            var activeMemberCount = activeMemberAllocations.Count;
            var completeAllocations = activeMemberAllocations.Count(candidate =>
                candidate.PersonalAllowanceAmount is not null
                && candidate.PersonalMealCountLimit is not null
                && candidate.PersonalAllowancePeriod is not null);
            if (allocationTotal != entity.CreditLimit || completeAllocations != activeMemberCount)
                throw new InvalidOperationException("Member budget allocations must add up to the group's total budget before approval.");

            var (periodStart, periodEnd) = GetAllowanceRange(request.MealDate, member.PersonalAllowancePeriod.Value);
            var ordered = await _db.MealOrders
                .Where(order => order.ContractEntityId == entityId && order.MemberId == member.Id
                    && order.MealDate >= periodStart && order.MealDate < periodEnd && order.Status != "CANCELLED")
                .GroupBy(_ => 1)
                .Select(group => new { Meals = group.Sum(order => order.Quantity), Amount = group.Sum(order => order.TotalPrice) })
                .FirstOrDefaultAsync(ct);
            var pending = await _db.TeamMealOrderRequests
                .Where(teamRequest => teamRequest.ContractEntityId == entityId
                    && teamRequest.MemberId == member.Id
                    && teamRequest.Id != request.TeamOrderRequestId
                    && teamRequest.MealDate >= periodStart && teamRequest.MealDate < periodEnd
                    && teamRequest.Status == "AWAITING_APPROVAL")
                .GroupBy(_ => 1)
                .Select(group => new { Meals = group.Sum(teamRequest => teamRequest.Quantity), Amount = group.Sum(teamRequest => teamRequest.TotalPrice) })
                .FirstOrDefaultAsync(ct);
            memberPeriodMeals = (ordered?.Meals ?? 0) + (pending?.Meals ?? 0);
            memberPeriodSpend = (ordered?.Amount ?? 0m) + (pending?.Amount ?? 0m);
            if (memberPeriodMeals + request.Quantity > member.PersonalMealCountLimit.Value)
                throw new InvalidOperationException("Approving this request would exceed the member's meal-count allocation.");
        }

        var dayOffset = ((int)request.MealDate.DayOfWeek + 6) % 7;
        var weekStart = request.MealDate.AddDays(-dayOffset);
        if (entity.MealTimesPerWeek.HasValue)
        {
            var weeklyOrders = await _db.MealOrders.CountAsync(order =>
                order.ContractEntityId == entityId
                && order.MemberId == member.Id
                && order.MealDate >= weekStart
                && order.MealDate < weekStart.AddDays(7)
                && order.Status != "CANCELLED", ct);
            if (weeklyOrders >= entity.MealTimesPerWeek.Value && !isAdditionalMealItemInBatch)
                throw new InvalidOperationException("The member has reached the contract's weekly meal limit.");
        }
        if (entity.MealTimesPerMonth.HasValue)
        {
            var monthStart = new DateOnly(request.MealDate.Year, request.MealDate.Month, 1);
            var monthlyOrders = await _db.MealOrders.CountAsync(order =>
                order.ContractEntityId == entityId
                && order.MemberId == member.Id
                && order.MealDate >= monthStart
                && order.MealDate < monthStart.AddMonths(1)
                && order.Status != "CANCELLED", ct);
            if (monthlyOrders >= entity.MealTimesPerMonth.Value && !isAdditionalMealItemInBatch)
                throw new InvalidOperationException("The member has reached the contract's monthly meal limit.");
        }

        var dayOfWeek = request.MealDate.DayOfWeek.ToString().ToUpperInvariant();
        if (!entity.ActiveDays.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(dayOfWeek, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected day is not included in this contract.");
        var schedules = await _db.MealPlanSchedules.AsNoTracking()
            .Where(s => s.TenantId == entity.TenantId
                && s.Status == "PUBLISHED"
                && s.ValidFrom <= request.MealDate
                && s.ValidTo >= request.MealDate
                && s.ActiveDays.Contains(dayOfWeek)
                && s.MealType == mealType
                && activeMealTypes.Contains(s.MealType))
            .ToListAsync(ct);
        var menuItem = schedules
            .SelectMany(s => s.MenuItems ?? [])
            .FirstOrDefault(item => request.MenuItemId.HasValue
                ? item.MenuItemId == request.MenuItemId
                : string.Equals(item.Name, request.MenuItemName, StringComparison.OrdinalIgnoreCase));
        if (menuItem is null)
            throw new InvalidOperationException("Meal item is not available in a published schedule for the selected date and meal.");
        if (menuItem.Price < 0)
            throw new InvalidOperationException("Meal item price cannot be negative.");
        if (request.TeamOrderRequestId is { } reviewedRequestId)
        {
            var requestedItem = await _db.TeamMealOrderRequests
                .Where(teamRequest => teamRequest.Id == reviewedRequestId)
                .Select(teamRequest => new { teamRequest.MenuItemName, teamRequest.UnitPrice })
                .FirstAsync(ct);
            if (requestedItem.UnitPrice != menuItem.Price
                || !string.Equals(requestedItem.MenuItemName, menuItem.Name, StringComparison.Ordinal))
                throw new InvalidOperationException("The menu item or price changed after the member submitted this request. Ask them to submit it again.");
        }

        var unitPrice = menuItem.Price;
        var totalPrice = unitPrice * request.Quantity;
        if (request.TeamOrderRequestId is not null
            && memberPeriodSpend + totalPrice > member.PersonalAllowanceAmount!.Value)
            throw new InvalidOperationException("Approving this request would exceed the member's meal-budget allocation.");
        if (entity.BillingMode == BillingMode.Prepaid && entity.CreditBalance < totalPrice)
            throw new InvalidOperationException("The contract entity does not have enough prepaid credit.");
        if (entity.BillingMode == BillingMode.Postpaid)
        {
            var unbilledAmount = await _db.MealOrders
                .Where(order => order.ContractEntityId == entityId
                    && order.Status != "CANCELLED"
                    && !_db.EntityInvoiceMealOrders.Any(link =>
                        link.TenantId == entity.TenantId && link.MealOrderId == order.Id))
                .SumAsync(order => (decimal?)order.TotalPrice, ct) ?? 0m;
            var outstandingInvoices = await _db.EntityInvoices
                .Where(invoice => invoice.TenantId == entity.TenantId
                    && invoice.ContractEntityId == entityId
                    && (invoice.Status == "PENDING" || invoice.Status == "OVERDUE"))
                .SumAsync(invoice => (decimal?)invoice.Amount, ct) ?? 0m;
            if (unbilledAmount + outstandingInvoices + totalPrice > entity.CreditLimit)
                throw new InvalidOperationException("The order would exceed the postpaid contract credit limit.");
        }

        // Determine financial allocation
        var entityCovered = totalPrice;
        var memberCopay = 0m;

        var order = new MealOrder
        {
            TenantId = entity.TenantId,
            ContractEntityId = entityId,
            MemberId = member.Id,
            TeamOrderRequestId = request.TeamOrderRequestId,
            MealDate = request.MealDate,
            MealType = mealType,
            MenuItemName = request.MenuItemName,
            MenuItemId = request.MenuItemId,
            Quantity = request.Quantity,
            UnitPrice = unitPrice,
            TotalPrice = totalPrice,
            Preferences = request.Preferences,
            Status = "PENDING",
            CutoffTime = new DateTimeOffset(cutoffTime, TimeSpan.Zero),
            EntityCoveredAmount = entityCovered,
            MemberCopayAmount = memberCopay,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        _db.MealOrders.Add(order);
        // Prepaid orders spend deposited credit; Pay As You Eat orders add to the group's outstanding balance.
        if ((entity.BillingMode is BillingMode.Prepaid or BillingMode.PayAsYouEat) && totalPrice > 0)
        {
            entity.CreditBalance -= totalPrice;
            entity.UpdatedAt = DateTimeOffset.UtcNow;
            var createdAt = DateTimeOffset.UtcNow;

            // Log ledger entry
            var ledgerEntry = new CreditLedgerEntry
            {
                ContractEntityId = entityId,
                TenantId = entity.TenantId,
                TransactionType = "CONSUMPTION",
                Amount = -totalPrice,
                Currency = entity.Currency,
                RunningBalance = entity.CreditBalance,
                ReferenceType = "ORDER",
                ReferenceId = order.Id,
                Description = $"Meal order: {request.MenuItemName} for {member.FirstName} {member.LastName}",
                InitiatedBy = "SYSTEM",
                PaymentDueAt = entity.BillingMode == BillingMode.PayAsYouEat
                    ? createdAt.AddDays(entity.PayAsYouEatCollectionDays!.Value)
                    : null,
                CreatedAt = createdAt
            };
            _db.CreditLedger.Add(ledgerEntry);
        }

        _db.PublishOutboxEvent(order.TenantId, "MealOrder.Placed", new
        {
            OrderId = order.Id,
            MemberName = $"{member.FirstName} {member.LastName}",
            CustomerEmail = member.Email,
            CustomerPhone = member.Phone,
            order.MealDate,
            order.MealType,
            order.MenuItemName,
            Status = order.Status
        });
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return ToDto(order, member);
    }

    /// <summary>
    /// Places multiple orders at once (e.g., weekly meal selection).
    /// </summary>
    public async Task<List<MealOrderDto>> BulkPlaceOrdersAsync(Guid entityId, BulkPlaceOrderRequest request, CancellationToken ct)
    {
        if (request.Selections.Count is < 1 or > 100)
            throw new InvalidOperationException("Select between 1 and 100 meal items for a bulk order.");

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;
        var orders = new List<MealOrderDto>();
        var mealSlots = new HashSet<(DateOnly MealDate, string MealType)>();
        foreach (var selection in request.Selections)
        {
            var normalizedMealType = MealTypeCatalogService.NormalizeCode(selection.MealType) ?? selection.MealType;
            var isAdditionalMealItemInBatch = !mealSlots.Add((selection.MealDate, normalizedMealType));
            var order = await PlaceOrderInternalAsync(entityId, new PlaceOrderRequest(
                request.MemberId, selection.MealDate, selection.MealType,
                selection.MenuItemName, selection.MenuItemId,
                selection.Quantity, selection.Preferences
            ), isAdditionalMealItemInBatch, ct);
            orders.Add(order);
        }
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return orders;
    }

    /// <summary>
    /// Lists orders for a contract entity with optional filters.
    /// </summary>
    public async Task<List<MealOrderDto>> ListOrdersAsync(Guid entityId, DateOnly? date, string? status, CancellationToken ct)
    {
        var query = _db.MealOrders
            .AsNoTracking()
            .Include(o => o.Member)
            .Where(o => o.ContractEntityId == entityId);

        if (date.HasValue)
            query = query.Where(o => o.MealDate == date.Value);
        if (status is not null)
            query = query.Where(o => o.Status == status);

        var orders = await query
            .OrderByDescending(o => o.MealDate).ThenBy(o => o.CreatedAt)
            .ToListAsync(ct);

        return orders.Select(o => ToDto(o, o.Member!)).ToList();
    }

    public async Task<List<TenantMealBookingDto>> ListTenantBookingsAsync(
        Guid tenantId, DateOnly mealDate, CancellationToken ct)
    {
        return await _db.MealOrders
            .AsNoTracking()
            .Where(order => order.TenantId == tenantId
                && order.MealDate == mealDate)
            .OrderBy(order => order.MealType)
            .ThenBy(order => order.CreatedAt)
            .Take(100)
            .Select(order => new TenantMealBookingDto(
                order.Id,
                order.Member!.FirstName + " " + order.Member.LastName,
                order.Member.Phone,
                order.ContractEntity!.Name,
                order.MealDate,
                order.MealType,
                order.MenuItemName,
                order.Quantity,
                order.Status,
                order.CreatedAt))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Updates order status (e.g., CONFIRMED, PREPARING, READY, SERVED).
    /// </summary>
    public async Task<MealOrderDto?> UpdateStatusAsync(Guid orderId, string status, string? servedBy, CancellationToken ct)
    {
        var order = await _db.MealOrders
            .Include(o => o.Member)
            .FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null) return null;

        order.Status = status;
        if (status == "SERVED")
        {
            order.ServedAt = DateTimeOffset.UtcNow;
            order.ServedBy = servedBy;
        }
        order.UpdatedAt = DateTimeOffset.UtcNow;

        _db.PublishOutboxEvent(order.TenantId, "MealOrder.StatusChanged", new
        {
            OrderId = order.Id,
            MemberName = $"{order.Member!.FirstName} {order.Member.LastName}",
            CustomerEmail = order.Member.Email,
            CustomerPhone = order.Member.Phone,
            order.MealDate,
            order.MealType,
            order.MenuItemName,
            Status = order.Status
        });
        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        return ToDto(order, order.Member!);
    }

    /// <summary>
    /// Cancels an order. Refunds credit if prepaid.
    /// </summary>
    public async Task<bool> CancelOrderAsync(Guid orderId, string? reason, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var order = await _db.MealOrders
            .Include(o => o.Member)
            .FirstOrDefaultAsync(o => o.TenantId == _db.CurrentTenantId && o.Id == orderId, ct);
        if (order is null) return false;

        if (order.Status == "SERVED" || order.Status == "CANCELLED")
            return false;

        var entity = await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {order.TenantId} AND id = {order.ContractEntityId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (entity is null)
            return false;

        var isInvoiced = await _db.EntityInvoiceMealOrders.AnyAsync(link =>
            link.TenantId == order.TenantId && link.MealOrderId == order.Id, ct);
        if (isInvoiced)
            return false;

        order.ContractEntity = entity;
        order.Status = "CANCELLED";
        order.CancelledAt = DateTimeOffset.UtcNow;
        order.CancellationReason = reason;
        order.UpdatedAt = DateTimeOffset.UtcNow;

        _db.PublishOutboxEvent(order.TenantId, "MealOrder.StatusChanged", new
        {
            OrderId = order.Id,
            MemberName = $"{order.Member!.FirstName} {order.Member.LastName}",
            CustomerEmail = order.Member.Email,
            CustomerPhone = order.Member.Phone,
            order.MealDate,
            order.MealType,
            order.MenuItemName,
            Status = order.Status
        });

        // Restore prepaid credit or reduce outstanding Pay As You Eat debt when an order is cancelled.
        if ((order.ContractEntity.BillingMode is BillingMode.Prepaid or BillingMode.PayAsYouEat) && order.TotalPrice > 0)
        {
            order.ContractEntity.CreditBalance += order.TotalPrice;
            order.ContractEntity.UpdatedAt = DateTimeOffset.UtcNow;

            var ledgerEntry = new CreditLedgerEntry
            {
                ContractEntityId = order.ContractEntityId,
                TenantId = order.TenantId,
                TransactionType = "REFUND",
                Amount = order.TotalPrice,
                Currency = order.ContractEntity.Currency,
                RunningBalance = order.ContractEntity.CreditBalance,
                ReferenceType = "ORDER",
                ReferenceId = order.Id,
                Description = $"Cancelled order refund: {order.MenuItemName}",
                InitiatedBy = "SYSTEM",
                CreatedAt = DateTimeOffset.UtcNow
            };
            _db.CreditLedger.Add(ledgerEntry);
        }

        await MealBookingSaveChanges.SaveAsync(_db, _sessionInterceptor, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Generates kitchen production report for a specific date.
    /// Aggregates all orders by menu item and dietary preferences.
    /// </summary>
    public async Task<KitchenSummaryDto?> GetKitchenSummaryAsync(Guid tenantId, DateOnly date, CancellationToken ct)
    {
        var orders = await _db.MealOrders
            .AsNoTracking()
            .Where(o => o.TenantId == tenantId && o.MealDate == date && o.Status != "CANCELLED")
            .ToListAsync(ct);

        if (orders.Count == 0) return null;
        var entityIds = orders.Select(order => order.ContractEntityId).Distinct().ToArray();
        var entityCurrencies = await _db.ContractEntities.AsNoTracking()
            .Where(entity => entityIds.Contains(entity.Id))
            .ToDictionaryAsync(entity => entity.Id, entity => entity.Currency, ct);

        var mealTypeBreakdown = orders.GroupBy(o => o.MealType)
            .ToDictionary(g => g.Key, g => g.Count());

        // Aggregate dietary preferences
        var dietaryCounts = new Dictionary<string, int>();
        foreach (var order in orders)
        {
            if (order.Preferences is null) continue;
            // Parse preferences and count
            // This is simplified — in production, would parse the JSON properly
        }

        var orderLines = orders
            .GroupBy(o => o.MenuItemName)
            .Select(g => new KitchenOrderLineDto(
                g.Key,
                g.Sum(o => o.Quantity),
                new Dictionary<string, int>()
            ))
            .ToList();
        var totalValueByCurrency = orders
            .GroupBy(order => entityCurrencies[order.ContractEntityId])
            .ToDictionary(group => group.Key, group => group.Sum(order => order.TotalPrice));

        return new KitchenSummaryDto(
            date, orders.Count,
            mealTypeBreakdown, dietaryCounts, orderLines, totalValueByCurrency
        );
    }

    private static (DateOnly Start, DateOnly End) GetAllowanceRange(DateOnly date, AllowancePeriod period) =>
        period switch
        {
            AllowancePeriod.Daily => (date, date.AddDays(1)),
            AllowancePeriod.Weekly => (
                date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
                date.AddDays(-(((int)date.DayOfWeek + 6) % 7)).AddDays(7)),
            AllowancePeriod.Monthly => (
                new DateOnly(date.Year, date.Month, 1),
                new DateOnly(date.Year, date.Month, 1).AddMonths(1)),
            _ => throw new ArgumentOutOfRangeException(nameof(period), period, "Unsupported allowance period.")
        };

    private static MealOrderDto ToDto(MealOrder o, EntityMember member) => new(
        o.Id, o.ContractEntityId, o.MemberId,
        $"{member.FirstName} {member.LastName}",
        o.MealDate, o.MealType, o.MenuItemName, o.Quantity,
        o.UnitPrice, o.TotalPrice, o.Preferences, o.Status,
        o.CutoffTime, o.ServedAt,
        o.EntityCoveredAmount, o.MemberCopayAmount,
        o.CreatedAt
    );
}
