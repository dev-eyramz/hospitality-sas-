using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.Ordering;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Storefront;

public sealed record StorefrontChannelConnectionDto(
    Guid Id, Guid VenueId, string Provider, string ProviderName, string ExternalAccountId,
    bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record StorefrontChannelProviderDto(
    string Provider, string Name, bool EndpointConfigured, string? ConfigurationMessage,
    StorefrontChannelConnectionDto? Connection);

public sealed record StorefrontChannelReviewDto(
    Guid Id, Guid ConnectionId, Guid VenueId, string Provider, string ProviderName,
    Guid MenuItemId, string Operation, string SnapshotJson, string Status, string? LastError,
    DateTimeOffset CreatedAt, DateTimeOffset? ReviewedAt, DateTimeOffset? SyncedAt);

public sealed record StorefrontChannelInboundOrderDto(
    Guid Id, Guid ConnectionId, Guid VenueId, string Provider, string ExternalOrderId,
    string Status, Guid? LocalOrderId, string? LastError, DateTimeOffset CreatedAt, DateTimeOffset? ProcessedAt);

public sealed record ConfigureStorefrontChannelRequest(
    Guid VenueId, string Provider, string ExternalAccountId, string AccessToken);

public sealed record StorefrontMenuItemSnapshot(
    Guid Id, Guid VenueId, string Name, string? Description, string? Category,
    decimal Price, string? CurrencyCode, bool IsAvailable, bool IsActive, string? ImageUrl, string? Sku = null);

public sealed record StorefrontChannelOrderLine(
    string RemoteProductId, int Quantity, decimal UnitPrice, string? Notes);

public sealed record StorefrontChannelOrderWebhook(
    string ExternalOrderId,
    string CurrencyCode,
    string FulfillmentType,
    List<StorefrontChannelOrderLine> Lines,
    string? CustomerName = null,
    string? CustomerPhone = null,
    string? DeliveryStreet = null,
    string? DeliveryCity = null,
    string? DeliveryRegion = null,
    string? DeliveryPostalCode = null,
    string? DeliveryCountry = null,
    string? DeliveryNotes = null);

public sealed class StorefrontChannelSyncService
{
    public const string CatalogApprovedEvent = "StorefrontChannel.CatalogChangeApproved";
    public const string InboundOrderReceivedEvent = "StorefrontChannel.InboundOrderReceived";

    private static readonly (string Key, string Name)[] Providers =
    [
        ("meta", "Meta Shops (Facebook / Instagram)"),
        ("jumia", "Jumia"),
        ("bolt_food", "Bolt Food"),
        ("uber_eats", "Uber Eats")
    ];

    private readonly AppDbContext _db;
    private readonly PlatformModuleBillingService _billing;
    private readonly IDataProtectionProvider _dataProtection;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ITenantContext _tenantContext;
    private readonly OrderService _orderService;

    public StorefrontChannelSyncService(
        AppDbContext db,
        PlatformModuleBillingService billing,
        IDataProtectionProvider dataProtection,
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ITenantContext tenantContext,
        OrderService orderService)
    {
        _db = db;
        _billing = billing;
        _dataProtection = dataProtection;
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _tenantContext = tenantContext;
        _orderService = orderService;
    }

    public async Task<IReadOnlyList<StorefrontChannelProviderDto>> GetChannelsAsync(Guid? venueId, CancellationToken ct)
    {
        var connections = await _db.StorefrontChannelConnections.AsNoTracking()
            .Where(connection => connection.IsActive && (venueId == null || connection.VenueId == venueId))
            .ToListAsync(ct);
        var connectionsByProvider = connections
            .GroupBy(connection => connection.Provider, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.UpdatedAt).First(), StringComparer.Ordinal);

        return Providers.Select(provider =>
        {
            connectionsByProvider.TryGetValue(provider.Key, out var connection);
            var endpointConfigured = TryGetProviderOptions(provider.Key, out _, out var message);
            return new StorefrontChannelProviderDto(
                provider.Key,
                provider.Name,
                endpointConfigured,
                message,
                connection is null ? null : ToDto(connection, provider.Name));
        }).ToArray();
    }

    public async Task<(StorefrontChannelConnectionDto? Connection, string? Error)> ConfigureAsync(
        ConfigureStorefrontChannelRequest request, CancellationToken ct)
    {
        var tenantId = _tenantContext.TenantId;
        if (tenantId is null)
            return (null, "No tenant resolved for this request.");

        var provider = Providers.FirstOrDefault(item =>
            string.Equals(item.Key, request.Provider, StringComparison.Ordinal));
        if (provider.Key is null)
            return (null, "Unsupported sales channel.");
        if (!TryGetProviderOptions(provider.Key, out _, out var configurationMessage))
            return (null, configurationMessage);
        if (string.IsNullOrWhiteSpace(request.ExternalAccountId) || request.ExternalAccountId.Length > 200)
            return (null, "A valid external account or shop ID is required.");
        var accessToken = request.AccessToken?.Trim() ?? "";
        if (accessToken.Length > 8192)
            return (null, "The channel access token is too long.");
        if (!await _db.Venues.AnyAsync(venue => venue.Id == request.VenueId, ct))
            return (null, "The selected venue was not found.");

        var normalizedAccountId = request.ExternalAccountId.Trim();
        var normalizedProvider = provider.Key;
        var connection = await _db.StorefrontChannelConnections.FirstOrDefaultAsync(
            item => item.VenueId == request.VenueId && item.Provider == normalizedProvider, ct);
        var needsInitialReview = connection is null || !connection.IsActive;
        if ((connection is null || string.IsNullOrEmpty(connection.ProtectedAccessToken)) && accessToken.Length == 0)
            return (null, "A channel access token is required when connecting or reconnecting.");
        if (connection is not null
            && connection.IsActive
            && !string.Equals(connection.ExternalAccountId, normalizedAccountId, StringComparison.Ordinal))
            return (null, "Disconnect the existing account before connecting a different account.");
        if (connection is not null && !connection.IsActive
            && !string.Equals(connection.ExternalAccountId, normalizedAccountId, StringComparison.Ordinal))
        {
            var oldMappings = await _db.StorefrontChannelItemMappings
                .Where(mapping => mapping.ConnectionId == connection.Id)
                .ToListAsync(ct);
            _db.StorefrontChannelItemMappings.RemoveRange(oldMappings);
        }
        var now = DateTimeOffset.UtcNow;
        if (connection is null)
        {
            connection = new StorefrontChannelConnection
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                VenueId = request.VenueId,
                Provider = normalizedProvider,
                CreatedAt = now
            };
            _db.StorefrontChannelConnections.Add(connection);
        }

        connection.ExternalAccountId = normalizedAccountId;
        if (accessToken.Length > 0)
            connection.ProtectedAccessToken = ProtectToken(tenantId.Value, normalizedProvider, accessToken);
        connection.IsActive = true;
        connection.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        if (needsInitialReview)
        {
            await StageVenueCatalogAsync(connection, ct);
            await _db.SaveChangesAsync(ct);
        }

        return (ToDto(connection, provider.Name), null);
    }

    public async Task<bool> DisconnectAsync(Guid connectionId, CancellationToken ct)
    {
        var connection = await _db.StorefrontChannelConnections
            .FirstOrDefaultAsync(item => item.Id == connectionId, ct);
        if (connection is null) return false;
        connection.IsActive = false;
        connection.ProtectedAccessToken = "";
        connection.WebhookSecretHash = null;
        connection.UpdatedAt = DateTimeOffset.UtcNow;
        var pendingReviews = await _db.StorefrontChannelChangeReviews
            .Where(review => review.ConnectionId == connectionId && review.Status == "pending_review")
            .ToListAsync(ct);
        _db.StorefrontChannelChangeReviews.RemoveRange(pendingReviews);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<StorefrontChannelReviewDto>> GetReviewsAsync(Guid? venueId, CancellationToken ct)
    {
        var staleBefore = DateTimeOffset.UtcNow.AddMinutes(-5);
        await _db.StorefrontChannelChangeReviews
            .Where(review => (review.Status == "syncing" || review.Status == "queued") && review.UpdatedAt < staleBefore)
            .ExecuteUpdateAsync(update => update
                .SetProperty(review => review.Status, "failed")
                .SetProperty(review => review.LastError, "Channel sync did not finish. Retry the update.")
                .SetProperty(review => review.UpdatedAt, DateTimeOffset.UtcNow), ct);

        var reviews = await (
            from review in _db.StorefrontChannelChangeReviews.AsNoTracking()
            join connection in _db.StorefrontChannelConnections.AsNoTracking()
                on new { review.TenantId, review.ConnectionId } equals new { connection.TenantId, ConnectionId = connection.Id }
            where venueId == null || connection.VenueId == venueId
            orderby review.CreatedAt descending
            select new { Review = review, connection.VenueId, connection.Provider })
            .Take(250)
            .ToListAsync(ct);

        var providerNames = Providers.ToDictionary(item => item.Key, item => item.Name, StringComparer.Ordinal);
        return reviews.Select(item => new StorefrontChannelReviewDto(
            item.Review.Id,
            item.Review.ConnectionId,
            item.VenueId,
            item.Provider,
            providerNames.GetValueOrDefault(item.Provider, item.Provider),
            item.Review.MenuItemId,
            item.Review.Operation,
            item.Review.SnapshotJson,
            item.Review.Status,
            item.Review.LastError,
            item.Review.CreatedAt,
            item.Review.ReviewedAt,
            item.Review.SyncedAt)).ToArray();
    }

    public async Task<(bool Found, bool Success, string? Error)> ApproveAsync(Guid reviewId, CancellationToken ct) =>
        await QueueReviewAsync(reviewId, "pending_review", ct);

    public async Task<(bool Found, bool Success, string? Error)> RetryAsync(Guid reviewId, CancellationToken ct) =>
        await QueueReviewAsync(reviewId, "failed", ct);

    public async Task<(bool Found, bool Success, string? Error)> ProcessQueuedReviewAsync(Guid reviewId, CancellationToken ct) =>
        await RunSyncAsync(reviewId, "queued", ct);

    private async Task<(bool Found, bool Success, string? Error)> QueueReviewAsync(
        Guid reviewId, string expectedStatus, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var changed = await _db.StorefrontChannelChangeReviews
            .Where(review => review.Id == reviewId && review.Status == expectedStatus)
            .ExecuteUpdateAsync(update => update
                .SetProperty(review => review.Status, "queued")
                .SetProperty(review => review.LastError, (string?)null)
                .SetProperty(review => review.ReviewedAt, now)
                .SetProperty(review => review.UpdatedAt, now), ct);
        if (changed != 1)
        {
            await transaction.RollbackAsync(ct);
            return (false, false, "This change is no longer available for that action.");
        }

        var review = await _db.StorefrontChannelChangeReviews.FirstAsync(item => item.Id == reviewId, ct);
        _db.PublishOutboxEvent(review.TenantId, CatalogApprovedEvent, new { ReviewId = review.Id });
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (true, true, null);
    }

    public async Task<(string? Secret, string? Error)> RotateWebhookSecretAsync(Guid connectionId, CancellationToken ct)
    {
        var connection = await _db.StorefrontChannelConnections
            .FirstOrDefaultAsync(item => item.Id == connectionId && item.IsActive, ct);
        if (connection is null)
            return (null, "The active channel connection was not found.");

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        connection.WebhookSecretHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
        connection.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (secret, null);
    }

    public async Task<bool> RejectAsync(Guid reviewId, CancellationToken ct)
    {
        var changed = await _db.StorefrontChannelChangeReviews
            .Where(review => review.Id == reviewId && review.Status == "pending_review")
            .ExecuteUpdateAsync(update => update
                .SetProperty(review => review.Status, "rejected")
                .SetProperty(review => review.ReviewedAt, DateTimeOffset.UtcNow)
                .SetProperty(review => review.UpdatedAt, DateTimeOffset.UtcNow), ct);
        return changed == 1;
    }

    public async Task<IReadOnlyList<StorefrontChannelInboundOrderDto>> GetInboundOrdersAsync(
        Guid? venueId, CancellationToken ct)
    {
        var staleBefore = DateTimeOffset.UtcNow.AddMinutes(-5);
        await _db.StorefrontChannelInboundOrders
            .Where(order => order.Status == "processing" && order.UpdatedAt < staleBefore)
            .ExecuteUpdateAsync(update => update
                .SetProperty(order => order.Status, "failed")
                .SetProperty(order => order.LastError, "Order import did not finish. Retry the import.")
                .SetProperty(order => order.UpdatedAt, DateTimeOffset.UtcNow), ct);

        var orders = await (
            from order in _db.StorefrontChannelInboundOrders.AsNoTracking()
            join connection in _db.StorefrontChannelConnections.AsNoTracking()
                on new { order.TenantId, order.ConnectionId } equals new { connection.TenantId, ConnectionId = connection.Id }
            where venueId == null || connection.VenueId == venueId
            orderby order.CreatedAt descending
            select new { Order = order, connection.VenueId, connection.Provider })
            .Take(250)
            .ToListAsync(ct);

        return orders.Select(item => new StorefrontChannelInboundOrderDto(
            item.Order.Id,
            item.Order.ConnectionId,
            item.VenueId,
            item.Provider,
            item.Order.ExternalOrderId,
            item.Order.Status,
            item.Order.LocalOrderId,
            item.Order.LastError,
            item.Order.CreatedAt,
            item.Order.ProcessedAt)).ToArray();
    }

    public async Task<bool> RetryInboundOrderAsync(Guid receiptId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var changed = await _db.StorefrontChannelInboundOrders
            .Where(order => order.Id == receiptId && order.Status == "failed")
            .ExecuteUpdateAsync(update => update
                .SetProperty(order => order.Status, "received")
                .SetProperty(order => order.LastError, (string?)null)
                .SetProperty(order => order.UpdatedAt, DateTimeOffset.UtcNow), ct);
        if (changed != 1)
        {
            await transaction.RollbackAsync(ct);
            return false;
        }

        var receipt = await _db.StorefrontChannelInboundOrders.FirstAsync(order => order.Id == receiptId, ct);
        _db.PublishOutboxEvent(receipt.TenantId, InboundOrderReceivedEvent, new { ReceiptId = receipt.Id });
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task ProcessInboundOrderAsync(Guid receiptId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            throw new InvalidOperationException("No tenant resolved for the channel order event.");

        var receipt = await _db.StorefrontChannelInboundOrders
            .FirstOrDefaultAsync(order => order.Id == receiptId && order.TenantId == tenantId, ct);
        if (receipt is null || receipt.Status is "imported" or "failed")
            return;

        receipt.Status = "processing";
        receipt.LastError = null;
        receipt.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        var connection = await _db.StorefrontChannelConnections
            .FirstOrDefaultAsync(item => item.Id == receipt.ConnectionId && item.IsActive, ct);
        if (connection is null)
        {
            await FailInboundOrderAsync(receipt, "The sales channel connection is no longer active.", ct);
            return;
        }

        StorefrontChannelOrderWebhook? order;
        try
        {
            order = JsonSerializer.Deserialize<StorefrontChannelOrderWebhook>(receipt.PayloadJson);
        }
        catch (JsonException)
        {
            await FailInboundOrderAsync(receipt, "The normalized channel order payload is invalid.", ct);
            return;
        }

        if (order is null)
        {
            await FailInboundOrderAsync(receipt, "The normalized channel order payload is invalid.", ct);
            return;
        }

        var venueCurrency = await _db.Venues.AsNoTracking()
            .Where(venue => venue.Id == connection.VenueId)
            .Select(venue => venue.CurrencyCode)
            .FirstOrDefaultAsync(ct);
        if (!string.Equals(venueCurrency, order.CurrencyCode, StringComparison.OrdinalIgnoreCase))
        {
            await FailInboundOrderAsync(receipt, "The order currency does not match the venue currency.", ct);
            return;
        }

        var remoteProductIds = order.Lines.Select(line => line.RemoteProductId).Distinct().ToList();
        var mappings = await _db.StorefrontChannelItemMappings.AsNoTracking()
            .Where(mapping => mapping.ConnectionId == connection.Id && remoteProductIds.Contains(mapping.RemoteProductId))
            .ToDictionaryAsync(mapping => mapping.RemoteProductId, mapping => mapping.MenuItemId, ct);
        if (order.Lines.Any(line => !mappings.ContainsKey(line.RemoteProductId)))
        {
            await FailInboundOrderAsync(receipt, "One or more external products are not mapped to this venue's catalog.", ct);
            return;
        }

        var menuItemIds = order.Lines.Select(line => mappings[line.RemoteProductId]).Distinct().ToList();
        var menuItems = await _db.MenuItems.AsNoTracking()
            .Where(item => menuItemIds.Contains(item.Id) && item.VenueId == connection.VenueId)
            .ToDictionaryAsync(item => item.Id, ct);
        foreach (var line in order.Lines)
        {
            if (!menuItems.TryGetValue(mappings[line.RemoteProductId], out var menuItem))
            {
                await FailInboundOrderAsync(receipt, "A mapped product no longer belongs to this venue.", ct);
                return;
            }
            if (decimal.Round(line.UnitPrice, 2) != decimal.Round(menuItem.Price, 2))
            {
                await FailInboundOrderAsync(receipt, $"The channel price for '{menuItem.Name}' differs from the local catalog; review required.", ct);
                return;
            }
        }

        var fulfillmentType = string.Equals(order.FulfillmentType, "delivery", StringComparison.OrdinalIgnoreCase)
            ? FulfillmentType.Delivery
            : FulfillmentType.Pickup;
        var result = await _orderService.PlaceOrderAsync(new PlaceOrderRequest(
            connection.VenueId,
            fulfillmentType,
            OrderChannel.Online,
            order.Lines.Select(line => new OrderLineRequest(mappings[line.RemoteProductId], line.Quantity, line.Notes)).ToList(),
            CustomerName: order.CustomerName,
            CustomerPhone: order.CustomerPhone,
            DeliveryAddress: fulfillmentType == FulfillmentType.Delivery
                ? new DeliveryAddressRequest(order.DeliveryStreet!, order.DeliveryCity, order.DeliveryRegion,
                    order.DeliveryPostalCode, order.DeliveryCountry, order.DeliveryNotes)
                : null,
            ExternalChannel: connection.Provider,
            ExternalOrderId: receipt.ExternalOrderId), ct);

        if (!result.Success || result.OrderId is null)
        {
            await FailInboundOrderAsync(receipt, result.Error ?? "The order could not be imported.", ct);
            return;
        }

        receipt.Status = "imported";
        receipt.LocalOrderId = result.OrderId;
        receipt.LastError = null;
        receipt.ProcessedAt = DateTimeOffset.UtcNow;
        receipt.UpdatedAt = receipt.ProcessedAt.Value;
        await _db.SaveChangesAsync(ct);
    }

    private async Task FailInboundOrderAsync(
        StorefrontChannelInboundOrder receipt, string error, CancellationToken ct)
    {
        receipt.Status = "failed";
        receipt.LastError = error;
        receipt.ProcessedAt = DateTimeOffset.UtcNow;
        receipt.UpdatedAt = receipt.ProcessedAt.Value;
        await _db.SaveChangesAsync(ct);
    }

    public async Task StageMenuItemChangeAsync(MenuItem item, string operation, CancellationToken ct)
    {
        await StageMenuItemsChangeAsync([item], operation, ct);
    }

    public async Task StageMenuItemsChangeAsync(
        IReadOnlyCollection<MenuItem> items, string operation, CancellationToken ct)
    {
        if (items.Count == 0
            || _tenantContext.TenantId is not Guid tenantId
            || !await _billing.HasModuleAccessAsync(tenantId, "storefront_channel_sync", ct))
            return;

        var venueIds = items.Select(item => item.VenueId).Distinct().ToList();
        var connections = await _db.StorefrontChannelConnections
            .Where(connection => venueIds.Contains(connection.VenueId) && connection.IsActive)
            .ToListAsync(ct);
        var snapshots = await CreateSnapshotsAsync(items, ct);
        foreach (var item in items)
        {
            foreach (var connection in connections.Where(connection => connection.VenueId == item.VenueId))
                await StageChangeAsync(connection, item, snapshots[item.Id], operation, ct);
        }
    }

    private async Task StageVenueCatalogAsync(StorefrontChannelConnection connection, CancellationToken ct)
    {
        var items = await _db.MenuItems.AsNoTracking()
            .Where(item => item.VenueId == connection.VenueId && item.IsActive)
            .ToListAsync(ct);
        var snapshots = await CreateSnapshotsAsync(items, ct);
        foreach (var item in items)
            await StageChangeAsync(connection, item, snapshots[item.Id], "upsert", ct);
    }

    private async Task StageChangeAsync(
        StorefrontChannelConnection connection,
        MenuItem item,
        StorefrontMenuItemSnapshot snapshot,
        string operation,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var review = await _db.StorefrontChannelChangeReviews.FirstOrDefaultAsync(
            entry => entry.ConnectionId == connection.Id
                && entry.MenuItemId == item.Id
                && entry.Status == "pending_review", ct);
        if (review is null)
        {
            review = new StorefrontChannelChangeReview
            {
                Id = Guid.NewGuid(),
                TenantId = connection.TenantId,
                ConnectionId = connection.Id,
                MenuItemId = item.Id,
                CreatedAt = now
            };
            _db.StorefrontChannelChangeReviews.Add(review);
        }

        review.Operation = operation;
        review.SnapshotJson = JsonSerializer.Serialize(snapshot);
        review.Status = "pending_review";
        review.LastError = null;
        review.UpdatedAt = now;
    }

    private async Task<Dictionary<Guid, StorefrontMenuItemSnapshot>> CreateSnapshotsAsync(
        IReadOnlyCollection<MenuItem> items, CancellationToken ct)
    {
        var categoryIds = items.Where(item => item.MenuCategoryId != null)
            .Select(item => item.MenuCategoryId!.Value)
            .Distinct()
            .ToList();
        var venueIds = items.Select(item => item.VenueId).Distinct().ToList();
        var categoryNames = categoryIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.MenuCategories.AsNoTracking()
                .Where(category => categoryIds.Contains(category.Id))
                .ToDictionaryAsync(category => category.Id, category => category.Name, ct);
        var currencies = venueIds.Count == 0
            ? new Dictionary<Guid, string?>()
            : await _db.Venues.AsNoTracking()
                .Where(venue => venueIds.Contains(venue.Id))
                .ToDictionaryAsync(venue => venue.Id, venue => venue.CurrencyCode, ct);

        return items.ToDictionary(item => item.Id, item => new StorefrontMenuItemSnapshot(
            item.Id,
            item.VenueId,
            item.Name,
            item.Description,
            item.MenuCategoryId is Guid categoryId && categoryNames.TryGetValue(categoryId, out var categoryName)
                ? categoryName
                : item.Category,
            item.Price,
            currencies.GetValueOrDefault(item.VenueId),
            item.IsAvailable,
            item.IsActive,
            item.PhotoUrl,
            item.Sku));
    }

    private async Task<(bool Found, bool Success, string? Error)> RunSyncAsync(
        Guid reviewId, string expectedStatus, CancellationToken ct)
    {
        var tenantId = _tenantContext.TenantId;
        if (tenantId is null)
            return (false, false, "No tenant resolved for this request.");

        var now = DateTimeOffset.UtcNow;
        var claimed = await _db.StorefrontChannelChangeReviews
            .Where(review => review.Id == reviewId
                && (review.Status == expectedStatus || (expectedStatus == "queued" && review.Status == "failed")))
            .ExecuteUpdateAsync(update => update
                .SetProperty(review => review.Status, "syncing")
                .SetProperty(review => review.LastError, (string?)null)
                .SetProperty(review => review.ReviewedAt, now)
                .SetProperty(review => review.UpdatedAt, now), ct);
        if (claimed != 1)
            return (false, false, "This change is no longer available for that action.");

        var review = await _db.StorefrontChannelChangeReviews
            .FirstAsync(item => item.Id == reviewId, ct);
        var connection = await _db.StorefrontChannelConnections
            .FirstOrDefaultAsync(item => item.Id == review.ConnectionId && item.IsActive, ct);
        if (connection is null)
            return await FailAsync(review, "The sales channel connection is no longer active.", ct);

        if (!TryGetProviderOptions(connection.Provider, out var options, out var configError))
            return await FailAsync(review, configError ?? "Provider endpoint settings are not configured.", ct);

        try
        {
            var snapshot = JsonSerializer.Deserialize<StorefrontMenuItemSnapshot>(review.SnapshotJson)
                ?? throw new JsonException("The saved product snapshot is invalid.");
            var mapping = await _db.StorefrontChannelItemMappings.FirstOrDefaultAsync(
                item => item.ConnectionId == connection.Id && item.MenuItemId == review.MenuItemId, ct);

            if (review.Operation == "delete" && mapping is null)
            {
                review.Status = "synced";
                review.SyncedAt = DateTimeOffset.UtcNow;
                review.UpdatedAt = review.SyncedAt.Value;
                await _db.SaveChangesAsync(ct);
                return (true, true, null);
            }

            var accessToken = UnprotectToken(connection.TenantId, connection.Provider, connection.ProtectedAccessToken);
            using var request = BuildRequest(options!, connection, review, snapshot, mapping, accessToken);
            using var response = await _httpClientFactory.CreateClient("storefront-channel-sync")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                var statusError = $"The provider returned HTTP {(int)response.StatusCode} ({response.StatusCode}).";
                return await FailAsync(review, statusError, ct);
            }

            if (review.Operation == "delete")
            {
                if (mapping is not null) _db.StorefrontChannelItemMappings.Remove(mapping);
            }
            else
            {
                var remoteId = mapping?.RemoteProductId
                    ?? await ReadRemoteProductIdAsync(response, options!.RemoteProductIdJsonPath, ct);
                if (string.IsNullOrWhiteSpace(remoteId))
                    return await FailAsync(review, "The provider response did not contain a remote product ID.", ct);

                if (mapping is null)
                {
                    mapping = new StorefrontChannelItemMapping
                    {
                        Id = Guid.NewGuid(),
                        TenantId = connection.TenantId,
                        ConnectionId = connection.Id,
                        MenuItemId = review.MenuItemId,
                        CreatedAt = DateTimeOffset.UtcNow
                    };
                    _db.StorefrontChannelItemMappings.Add(mapping);
                }

                mapping.RemoteProductId = remoteId;
                mapping.UpdatedAt = DateTimeOffset.UtcNow;
            }

            review.Status = "synced";
            review.LastError = null;
            review.SyncedAt = DateTimeOffset.UtcNow;
            review.UpdatedAt = review.SyncedAt.Value;
            await _db.SaveChangesAsync(ct);
            return (true, true, null);
        }
        catch (HttpRequestException)
        {
            return await FailAsync(review, "The provider request failed. Check endpoint and network configuration.", ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return await FailAsync(review, "The provider request timed out.", ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await FailAsync(review, "Sync was interrupted. Retry the update.", CancellationToken.None);
            throw;
        }
        catch (CryptographicException)
        {
            return await FailAsync(review, "Stored credentials cannot be decrypted. Reconnect this channel.", ct);
        }
        catch (JsonException)
        {
            return await FailAsync(review, "The saved product snapshot or provider response is invalid.", ct);
        }
        catch (InvalidOperationException ex)
        {
            return await FailAsync(review, ex.Message, ct);
        }
    }

    private async Task<(bool Found, bool Success, string? Error)> FailAsync(
        StorefrontChannelChangeReview review, string error, CancellationToken ct)
    {
        review.Status = "failed";
        review.LastError = error;
        review.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, false, error);
    }

    private HttpRequestMessage BuildRequest(
        ProviderOptions options,
        StorefrontChannelConnection connection,
        StorefrontChannelChangeReview review,
        StorefrontMenuItemSnapshot snapshot,
        StorefrontChannelItemMapping? mapping,
        string accessToken)
    {
        var isDelete = review.Operation == "delete";
        var isUpdate = mapping is not null && !isDelete;
        var method = isDelete ? options.DeleteMethod : isUpdate ? options.UpdateMethod : options.CreateMethod;
        var path = isDelete ? options.DeletePath : isUpdate ? options.UpdatePath : options.CreatePath;
        if (isDelete && string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("The provider delete endpoint is not configured.");

        path = ReplacePathToken(path, "accountId", connection.ExternalAccountId);
        if (mapping is not null)
            path = ReplacePathToken(path, "remoteProductId", mapping.RemoteProductId);
        if (path.Contains('{'))
            throw new InvalidOperationException("The configured provider path contains an unsupported placeholder.");
        if (!Uri.TryCreate(path, UriKind.Relative, out _))
            throw new InvalidOperationException("Provider endpoint paths must be relative to the configured HTTPS base URL.");

        var baseUri = new Uri(options.BaseUrl, UriKind.Absolute);
        var requestUri = new Uri(baseUri, path);
        if (requestUri.Scheme != Uri.UriSchemeHttps || requestUri.Authority != baseUri.Authority)
            throw new InvalidOperationException("The provider endpoint must remain on its configured HTTPS host.");

        if (!Enum.TryParse<HttpMethodName>(method, true, out var parsedMethod))
            throw new InvalidOperationException("The configured provider HTTP method is not supported.");
        var httpMethod = parsedMethod switch
        {
            HttpMethodName.Post => HttpMethod.Post,
            HttpMethodName.Put => HttpMethod.Put,
            HttpMethodName.Patch => HttpMethod.Patch,
            HttpMethodName.Delete => HttpMethod.Delete,
            _ => throw new InvalidOperationException("The configured provider HTTP method is not supported.")
        };

        var request = new HttpRequestMessage(httpMethod, requestUri);
        if (!isDelete)
            request.Content = JsonContent.Create(CreatePayload(connection, snapshot, options.FieldNames));

        if (!string.IsNullOrWhiteSpace(options.AuthHeaderName))
        {
            var value = string.IsNullOrWhiteSpace(options.AuthScheme)
                ? accessToken
                : $"{options.AuthScheme} {accessToken}";
            if (!request.Headers.TryAddWithoutValidation(options.AuthHeaderName, value))
            {
                request.Dispose();
                throw new InvalidOperationException("The configured provider authentication header is invalid.");
            }
        }

        request.Headers.TryAddWithoutValidation("Idempotency-Key", review.Id.ToString("N"));
        return request;
    }

    private static Dictionary<string, object?> CreatePayload(
        StorefrontChannelConnection connection,
        StorefrontMenuItemSnapshot snapshot,
        IReadOnlyDictionary<string, string> fieldNames)
    {
        var source = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["sourceItemId"] = snapshot.Id,
            ["sku"] = snapshot.Sku,
            ["venueId"] = snapshot.VenueId,
            ["externalAccountId"] = connection.ExternalAccountId,
            ["name"] = snapshot.Name,
            ["description"] = snapshot.Description,
            ["category"] = snapshot.Category,
            ["price"] = snapshot.Price,
            ["currencyCode"] = snapshot.CurrencyCode,
            ["isAvailable"] = snapshot.IsAvailable && snapshot.IsActive,
            ["imageUrl"] = snapshot.ImageUrl
        };

        if (fieldNames.Count == 0) return source;
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in fieldNames)
        {
            if (!source.TryGetValue(field.Value, out var value))
                throw new InvalidOperationException($"Unknown product field mapping '{field.Value}'.");
            result[field.Key] = value;
        }
        return result;
    }

    private async Task<string?> ReadRemoteProductIdAsync(
        HttpResponseMessage response, string jsonPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(jsonPath) || response.Content.Headers.ContentLength == 0)
            return null;
        var content = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(content)) return null;
        using var document = JsonDocument.Parse(content);
        var current = document.RootElement;
        foreach (var segment in jsonPath.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.ValueKind != JsonValueKind.Object
                || !current.TryGetProperty(segment, out var next))
                return null;
            current = next;
        }
        return current.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? current.ToString()
            : null;
    }

    private bool TryGetProviderOptions(string provider, out ProviderOptions? options, out string? error)
    {
        var section = _configuration.GetSection($"StorefrontChannels:Providers:{provider}");
        var enabled = section.GetValue<bool>("Enabled");
        var baseUrl = section["BaseUrl"]?.Trim();
        var createPath = section["CreatePath"]?.Trim();
        var updatePath = section["UpdatePath"]?.Trim();
        if (!enabled || string.IsNullOrWhiteSpace(baseUrl)
            || string.IsNullOrWhiteSpace(createPath) || string.IsNullOrWhiteSpace(updatePath))
        {
            options = null;
            error = $"{GetProviderName(provider)} endpoint settings are not configured.";
            return false;
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri)
            || baseUri.Scheme != Uri.UriSchemeHttps)
        {
            options = null;
            error = $"{GetProviderName(provider)} BaseUrl must be an absolute HTTPS URL.";
            return false;
        }

        var fieldNames = section.GetSection("FieldNames").GetChildren()
            .Where(item => !string.IsNullOrWhiteSpace(item.Value))
            .ToDictionary(item => item.Key, item => item.Value!, StringComparer.Ordinal);
        options = new ProviderOptions(
            baseUri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal)
                ? baseUri.AbsoluteUri
                : baseUri.AbsoluteUri + "/",
            createPath,
            updatePath,
            section["DeletePath"]?.Trim() ?? "",
            section["CreateMethod"] ?? "POST",
            section["UpdateMethod"] ?? "PUT",
            section["DeleteMethod"] ?? "DELETE",
            section["AuthHeaderName"] ?? "Authorization",
            section["AuthScheme"] ?? "Bearer",
            section["RemoteProductIdJsonPath"] ?? "id",
            fieldNames);
        error = null;
        return true;
    }

    private string ProtectToken(Guid tenantId, string provider, string token) =>
        Protector(tenantId, provider).Protect(token);

    private string UnprotectToken(Guid tenantId, string provider, string token) =>
        Protector(tenantId, provider).Unprotect(token);

    private IDataProtector Protector(Guid tenantId, string provider) =>
        _dataProtection.CreateProtector("StorefrontChannelAccessToken", tenantId.ToString("N"), provider);

    private static string ReplacePathToken(string path, string name, string value) =>
        path.Replace($"{{{name}}}", Uri.EscapeDataString(value), StringComparison.Ordinal);

    private static string GetProviderName(string provider) =>
        Providers.FirstOrDefault(item => item.Key == provider).Name ?? provider;

    private static StorefrontChannelConnectionDto ToDto(StorefrontChannelConnection connection, string name) =>
        new(connection.Id, connection.VenueId, connection.Provider, name, connection.ExternalAccountId,
            connection.IsActive, connection.CreatedAt, connection.UpdatedAt);

    private sealed record ProviderOptions(
        string BaseUrl, string CreatePath, string UpdatePath, string DeletePath,
        string CreateMethod, string UpdateMethod, string DeleteMethod,
        string AuthHeaderName, string AuthScheme, string RemoteProductIdJsonPath,
        IReadOnlyDictionary<string, string> FieldNames);

    private enum HttpMethodName { Post, Put, Patch, Delete }
}
