using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Storefront;

public sealed record StorefrontChannelWebhookReceiptResult(
    bool Accepted, Guid? ReceiptId, string? Status, string? Error, bool Unauthorized = false);

public sealed class StorefrontChannelWebhookService
{
    private readonly OutboxDbContext _workerDb;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public StorefrontChannelWebhookService(
        OutboxDbContext workerDb,
        AppDbContext db,
        ITenantContext tenantContext)
    {
        _workerDb = workerDb;
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<StorefrontChannelWebhookReceiptResult> ReceiveOrderAsync(
        Guid connectionId,
        string? webhookSecret,
        StorefrontChannelOrderWebhook? order,
        CancellationToken ct)
    {
        var connection = await _workerDb.StorefrontChannelConnections.AsNoTracking()
            .Where(item => item.Id == connectionId && item.IsActive && item.WebhookSecretHash != null)
            .Select(item => new
            {
                item.Id,
                item.TenantId,
                item.Provider,
                item.WebhookSecretHash
            })
            .FirstOrDefaultAsync(ct);

        if (connection is null || !SecretMatches(webhookSecret, connection.WebhookSecretHash))
            return new StorefrontChannelWebhookReceiptResult(false, null, null, "Invalid webhook credentials.", true);

        _tenantContext.Set(connection.TenantId, "storefront-channel-webhook");

        if (!IsValidOrder(order, out var validationError))
            return new StorefrontChannelWebhookReceiptResult(false, null, null, validationError);

        var externalOrderId = order!.ExternalOrderId.Trim();
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var lockKey = $"{connection.TenantId:N}:inbound:{connection.Id:N}:{externalOrderId}";
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);

        var existing = await _db.StorefrontChannelInboundOrders
            .AsNoTracking()
            .Where(item => item.ConnectionId == connection.Id && item.ExternalOrderId == externalOrderId)
            .Select(item => new { item.Id, item.Status })
            .FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            await transaction.CommitAsync(ct);
            return new StorefrontChannelWebhookReceiptResult(true, existing.Id, existing.Status, null);
        }

        var now = DateTimeOffset.UtcNow;
        var receipt = new StorefrontChannelInboundOrder
        {
            Id = Guid.NewGuid(),
            TenantId = connection.TenantId,
            ConnectionId = connection.Id,
            ExternalOrderId = externalOrderId,
            PayloadJson = JsonSerializer.Serialize(order),
            Status = "received",
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.StorefrontChannelInboundOrders.Add(receipt);
        _db.PublishOutboxEvent(connection.TenantId, StorefrontChannelSyncService.InboundOrderReceivedEvent,
            new { ReceiptId = receipt.Id });
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new StorefrontChannelWebhookReceiptResult(true, receipt.Id, receipt.Status, null);
    }

    private static bool IsValidOrder(StorefrontChannelOrderWebhook? order, out string? error)
    {
        error = null;
        if (order is null)
        {
            error = "A normalized order payload is required.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(order.ExternalOrderId) || order.ExternalOrderId.Trim().Length > 200)
        {
            error = "A valid external order ID is required.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(order.CurrencyCode)
            || order.CurrencyCode.Trim().Length != 3
            || !order.CurrencyCode.Trim().All(char.IsAsciiLetter))
        {
            error = "A three-letter currency code is required.";
            return false;
        }
        if (order.Lines is null || order.Lines.Count is 0 or > 100)
        {
            error = "An order must contain between 1 and 100 lines.";
            return false;
        }
        if (!string.Equals(order.FulfillmentType, "delivery", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(order.FulfillmentType, "pickup", StringComparison.OrdinalIgnoreCase))
        {
            error = "Fulfillment type must be delivery or pickup.";
            return false;
        }
        if (order.Lines.Any(line => string.IsNullOrWhiteSpace(line.RemoteProductId)
            || line.RemoteProductId.Length > 200
            || line.Quantity is < 1 or > 1000
            || line.UnitPrice < 0))
        {
            error = "Order lines contain an invalid product ID, quantity, or unit price.";
            return false;
        }
        if (string.Equals(order.FulfillmentType, "delivery", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(order.DeliveryStreet))
        {
            error = "Delivery orders require a delivery street address.";
            return false;
        }

        return true;
    }

    private static bool SecretMatches(string? providedSecret, string? storedHash)
    {
        if (string.IsNullOrWhiteSpace(providedSecret) || string.IsNullOrWhiteSpace(storedHash))
            return false;

        byte[] expected;
        try
        {
            expected = Convert.FromHexString(storedHash);
        }
        catch (FormatException)
        {
            return false;
        }
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(providedSecret));
        return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}
