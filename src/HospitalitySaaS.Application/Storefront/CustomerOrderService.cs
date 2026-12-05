using System.Text.Json.Serialization;
using HospitalitySaaS.Application.Ordering;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Storefront;

public record StorefrontOrderLineRequest(Guid MenuItemId, int Quantity, string? Notes);
public record StorefrontDeliveryAddressRequest(
    string Street,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country,
    string? Notes,
    decimal? Latitude = null,
    decimal? Longitude = null);

public record PlaceStorefrontOrderRequest(
    Guid VenueId,
    FulfillmentType FulfillmentType,
    List<StorefrontOrderLineRequest> Lines,
    StorefrontDeliveryAddressRequest? DeliveryAddress = null,
    string? CustomerName = null,
    string? CustomerPhone = null,
    string? PaymentMethod = null);

public record CreateRecurringTemplateRequest(
    Guid VenueId,
    string Name,
    FulfillmentType FulfillmentType,
    List<StorefrontOrderLineRequest> Lines,
    string ActiveDays,
    StorefrontDeliveryAddressRequest? DeliveryAddress = null);

public record RecurringTemplateDto(
    Guid Id, Guid VenueId, string Name, [property: JsonConverter(typeof(JsonStringEnumConverter))] FulfillmentType FulfillmentType,
    List<RecurringOrderTemplateLine> LineItems, string ActiveDays,
    bool IsActive, DateTimeOffset? LastPlacedAt, DateTimeOffset CreatedAt);
public record StorefrontOrderHistoryPage(IReadOnlyList<object> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => TotalCount == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

/// <summary>
/// Order placement for Individual storefront CustomerAccounts, plus
/// their recurring-order templates — closes two of the "Open items"
/// from PHASE3_STOREFRONT_NOTES.md.
///
/// This is deliberately a thin wrapper around the existing
/// OrderService.PlaceOrderAsync (019/Ordering), not a parallel order
/// pipeline: a storefront Individual's order goes through the exact
/// same inventory-decrement, tax computation, and kitchen-ticket path
/// as a dine-in order rung in by staff. The only thing this layer adds
/// is (a) verifying the calling CustomerAccount is Approved/active
/// before letting it place anything, and (b) stamping
/// Order.CustomerAccountId so "my orders" can be queried later.
///
/// Team-entity orders are explicitly NOT handled here — they already
/// have MealOrderService/MealOrder/ContractEntity (055), which this
/// class leaves untouched. This class is the Individual path only;
/// see StorefrontOrdersController for the [Authorize(Roles =
/// "Customer")] + EntityType == Individual guard that enforces that.
///
/// "Recurring" (CustomerRecurringOrderTemplate) is currently a SAVED
/// SHAPE the customer re-triggers, not an autonomous scheduler.
/// (CORRECTION to an earlier version of this comment, which said the
/// solution has no background-job infrastructure: it does —
/// OutboxDispatcherService and PaymentStatusPoller are BackgroundServices.
/// Unattended firing is feasible; it is deferred because it needs a
/// reliable cross-tenant way to discover due templates under FORCE ROW
/// LEVEL SECURITY and a decision on payment for unattended orders. See
/// PHASE3_STOREFRONT_NOTES.md.) PlaceFromTemplateAsync is the explicit
/// entry point a scheduler would call. ActiveDays is information for that
/// trigger and is not enforced here, so an explicit customer tap on an
/// "inactive" day is never silently swallowed.
/// </summary>
public class CustomerOrderService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly OrderService _orderService;

    public CustomerOrderService(AppDbContext db, ITenantContext tenantContext, OrderService orderService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _orderService = orderService;
    }

    private Guid TenantId => _tenantContext.TenantId
        ?? throw new InvalidOperationException("No tenant resolved for this request.");

    /// <summary>
    /// Loads and validates the calling CustomerAccount is a real,
    /// Approved, active, Individual account in THIS tenant — every
    /// method below calls this first. Rejects Team accounts
    /// deliberately: a Team's admin/members order through
    /// MealOrderService's EntityMember/ContractEntity path instead, so
    /// a Team CustomerAccount reaching this service is either a client
    /// bug or an attempt to use the wrong path, not a case to silently
    /// accommodate.
    /// </summary>
    private async Task<(CustomerAccount? Account, string? Error)> LoadIndividualAccountAsync(Guid customerAccountId, CancellationToken ct)
    {
        var account = await _db.CustomerAccounts
            .FirstOrDefaultAsync(a => a.Id == customerAccountId && a.TenantId == TenantId, ct);

        if (account is null) return (null, "Account not found.");
        if (account.Status != CustomerAccountStatus.Approved || !account.IsActive)
            return (null, "This account is not active.");
        if (account.EntityType != CustomerEntityType.Individual)
            return (null, "Team accounts place orders through their contract entity, not this endpoint.");

        return (account, null);
    }

    public async Task<OrderOperationResult> PlaceOrderAsync(Guid customerAccountId, PlaceStorefrontOrderRequest request, CancellationToken ct)
    {
        var (account, error) = await LoadIndividualAccountAsync(customerAccountId, ct);
        if (account is null) return new OrderOperationResult(false, error);

        // Venue-level switches from the staff-managed storefront settings (063).
        var settings = await _db.StorefrontSettings.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == TenantId, ct);
        if (settings is { OrderingPaused: true })
            return new OrderOperationResult(false, settings.PausedMessage ?? "Online ordering is paused right now. Please try again shortly.");
        if (settings is { MinOrderAmount: > 0 })
        {
            // Price comes from the menu, never from the client.
            var ids = request.Lines.Select(l => l.MenuItemId).Distinct().ToList();
            var prices = await _db.Set<MenuItem>().AsNoTracking()
                .Where(m => ids.Contains(m.Id) && m.TenantId == TenantId)
                .ToDictionaryAsync(m => m.Id, m => m.Price, ct);
            var subtotal = request.Lines.Sum(l => prices.GetValueOrDefault(l.MenuItemId) * l.Quantity);
            if (subtotal < settings.MinOrderAmount)
                return new OrderOperationResult(false, $"The minimum order is {settings.MinOrderAmount:0.00}.");
        }

        var orderRequest = new PlaceOrderRequest(
            VenueId: request.VenueId,
            FulfillmentType: request.FulfillmentType,
            Channel: OrderChannel.Online,
            Lines: request.Lines.Select(l => new OrderLineRequest(l.MenuItemId, l.Quantity, l.Notes)).ToList(),
            CustomerName: request.CustomerName?.Trim(),
            CustomerPhone: request.CustomerPhone?.Trim(),
            DeliveryAddress: request.DeliveryAddress is null ? null : new DeliveryAddressRequest(
                request.DeliveryAddress.Street, request.DeliveryAddress.City, request.DeliveryAddress.Region,
                request.DeliveryAddress.PostalCode, request.DeliveryAddress.Country, request.DeliveryAddress.Notes,
                request.DeliveryAddress.Latitude, request.DeliveryAddress.Longitude),
            CustomerAccountId: account.Id,
            PaymentMethod: request.PaymentMethod);

        return await _orderService.PlaceOrderAsync(orderRequest, ct);
    }

    public async Task<StorefrontOrderHistoryPage> ListMyOrdersAsync(
        Guid customerAccountId, int requestedPage, int requestedPageSize, CancellationToken ct)
    {
        var page = Math.Clamp(requestedPage, 1, int.MaxValue / 100);
        var pageSize = Math.Clamp(requestedPageSize, 1, 100);
        var query = _db.Set<Order>()
            .AsNoTracking()
            .Where(o => o.CustomerAccountId == customerAccountId && o.TenantId == TenantId);
        var totalCount = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(o => o.PlacedAt)
            .ThenByDescending(o => o.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(o => new
            {
                o.Id, o.OrderNumber, o.VenueId, o.Status, o.FulfillmentType, o.PlacedAt, o.ReadyAt,
                o.CompletedAt, o.Total, o.PaymentStatus, o.PaymentMethod, o.CustomerName, o.CustomerPhone
            })
            .ToListAsync(ct);

        var orderIds = rows.Select(order => order.Id).ToList();
        var deliveries = await _db.Set<Delivery>().AsNoTracking()
            .Where(delivery => delivery.TenantId == TenantId && orderIds.Contains(delivery.OrderId))
            .Select(delivery => new
            {
                delivery.OrderId,
                delivery.Status,
                delivery.CreatedAt,
                delivery.RiderLatitude,
                delivery.RiderLongitude,
                delivery.RiderLocationUpdatedAt
            })
            .ToListAsync(ct);
        var latestDeliveries = deliveries
            .GroupBy(delivery => delivery.OrderId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(delivery => delivery.CreatedAt).First());

        // Names, not numbers — no global string-enum JSON setting exists.
        var orders = rows.Select(o => new
        {
            o.Id, o.OrderNumber, o.VenueId,
            Status = o.Status.ToString(),
            FulfillmentType = o.FulfillmentType.ToString(),
            o.PlacedAt, o.ReadyAt, o.CompletedAt, o.Total,
            o.CustomerName, o.CustomerPhone,
            PaymentStatus = o.PaymentStatus.ToString(),
            o.PaymentMethod,
            DeliveryStatus = latestDeliveries.TryGetValue(o.Id, out var delivery)
                ? delivery.Status.ToString()
                : null,
            RiderLatitude = delivery is { Status: DeliveryStatus.InTransit } ? delivery.RiderLatitude : null,
            RiderLongitude = delivery is { Status: DeliveryStatus.InTransit } ? delivery.RiderLongitude : null,
            RiderLocationUpdatedAt = delivery is { Status: DeliveryStatus.InTransit } ? delivery.RiderLocationUpdatedAt : null,
        }).ToList();

        return new StorefrontOrderHistoryPage(orders.Cast<object>().ToList(), page, pageSize, totalCount);
    }

    public async Task<(RecurringTemplateDto? Template, string? Error)> CreateTemplateAsync(Guid customerAccountId, CreateRecurringTemplateRequest request, CancellationToken ct)
    {
        var (account, error) = await LoadIndividualAccountAsync(customerAccountId, ct);
        if (account is null) return (null, error);

        if (request.Lines.Count == 0)
            return (null, "A template needs at least one line item.");

        var now = DateTimeOffset.UtcNow;
        var template = new CustomerRecurringOrderTemplate
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CustomerAccountId = customerAccountId,
            VenueId = request.VenueId,
            Name = request.Name,
            FulfillmentType = request.FulfillmentType,
            LineItems = request.Lines.Select(l => new RecurringOrderTemplateLine(l.MenuItemId, l.Quantity, l.Notes)).ToList(),
            ActiveDays = request.ActiveDays,
            DeliveryStreet = request.DeliveryAddress?.Street,
            DeliveryCity = request.DeliveryAddress?.City,
            DeliveryRegion = request.DeliveryAddress?.Region,
            DeliveryPostalCode = request.DeliveryAddress?.PostalCode,
            DeliveryCountry = request.DeliveryAddress?.Country,
            DeliveryNotes = request.DeliveryAddress?.Notes,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };

        _db.CustomerRecurringOrderTemplates.Add(template);
        await _db.SaveChangesAsync(ct);

        return (ToDto(template), null);
    }

    public async Task<List<RecurringTemplateDto>> ListTemplatesAsync(Guid customerAccountId, CancellationToken ct)
    {
        var templates = await _db.CustomerRecurringOrderTemplates
            .AsNoTracking()
            .Where(t => t.CustomerAccountId == customerAccountId && t.TenantId == TenantId && t.IsActive)
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync(ct);

        return templates.Select(ToDto).ToList();
    }

    public async Task<ApprovalResult> DeactivateTemplateAsync(Guid customerAccountId, Guid templateId, CancellationToken ct)
    {
        var template = await _db.CustomerRecurringOrderTemplates
            .FirstOrDefaultAsync(t => t.Id == templateId && t.CustomerAccountId == customerAccountId && t.TenantId == TenantId, ct);
        if (template is null) return new ApprovalResult(false, "Template not found.");

        template.IsActive = false;
        template.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return new ApprovalResult(true, null);
    }

    /// <summary>
    /// Re-triggers a saved template into a real order — "recurring"
    /// orders, in the only sense this platform can currently support
    /// (see class doc comment: this is caller-triggered, not a
    /// background scheduler). Converts the template's saved
    /// LineItems/delivery fields 1:1 into the same PlaceOrderRequest
    /// shape an ordinary one-time checkout uses, so a recurring order
    /// gets identical inventory/tax/kitchen-ticket handling.
    /// </summary>
    public async Task<OrderOperationResult> PlaceFromTemplateAsync(Guid customerAccountId, Guid templateId, CancellationToken ct)
    {
        var (account, error) = await LoadIndividualAccountAsync(customerAccountId, ct);
        if (account is null) return new OrderOperationResult(false, error);

        var template = await _db.CustomerRecurringOrderTemplates
            .FirstOrDefaultAsync(t => t.Id == templateId && t.CustomerAccountId == customerAccountId && t.TenantId == TenantId, ct);
        if (template is null) return new OrderOperationResult(false, "Template not found.");
        if (!template.IsActive) return new OrderOperationResult(false, "This template has been deactivated.");

        var orderRequest = new PlaceOrderRequest(
            VenueId: template.VenueId,
            FulfillmentType: template.FulfillmentType,
            Channel: OrderChannel.Online,
            Lines: template.LineItems.Select(l => new OrderLineRequest(l.MenuItemId, l.Quantity, l.Notes)).ToList(),
            CustomerName: $"{account.FirstName} {account.LastName}".Trim(),
            CustomerPhone: account.Phone,
            DeliveryAddress: template.DeliveryStreet is null ? null : new DeliveryAddressRequest(
                template.DeliveryStreet, template.DeliveryCity, template.DeliveryRegion,
                template.DeliveryPostalCode, template.DeliveryCountry, template.DeliveryNotes),
            CustomerAccountId: account.Id);

        var result = await _orderService.PlaceOrderAsync(orderRequest, ct);

        if (result.Success)
        {
            template.LastPlacedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        return result;
    }

    private static RecurringTemplateDto ToDto(CustomerRecurringOrderTemplate t) => new(
        t.Id, t.VenueId, t.Name, t.FulfillmentType, t.LineItems, t.ActiveDays,
        t.IsActive, t.LastPlacedAt, t.CreatedAt);
}
