using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Tenancy;

namespace HospitalitySaaS.Api.Storefront;

public sealed class StorefrontChannelOutboxEventSender : IOutboxEventSender
{
    private readonly StorefrontChannelSyncService _syncService;
    private readonly ITenantContext _tenantContext;
    private readonly ILogger<StorefrontChannelOutboxEventSender> _logger;

    public StorefrontChannelOutboxEventSender(
        StorefrontChannelSyncService syncService,
        ITenantContext tenantContext,
        ILogger<StorefrontChannelOutboxEventSender> logger)
    {
        _syncService = syncService;
        _tenantContext = tenantContext;
        _logger = logger;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        if (evt.EventType is not StorefrontChannelSyncService.CatalogApprovedEvent
            and not StorefrontChannelSyncService.InboundOrderReceivedEvent)
            return;

        _tenantContext.Set(evt.TenantId, "storefront-channel-worker");
        var payload = JsonSerializer.Deserialize<IdEnvelope>(evt.Payload)
            ?? throw new JsonException("The storefront channel outbox payload is invalid.");

        if (evt.EventType == StorefrontChannelSyncService.CatalogApprovedEvent)
        {
            var result = await _syncService.ProcessQueuedReviewAsync(payload.ReviewId, ct);
            if (result.Found && !result.Success)
                throw new HttpRequestException(result.Error ?? "The channel update failed.");
            if (!result.Success)
                _logger.LogWarning("Storefront channel review {ReviewId} could not be processed: {Error}",
                    payload.ReviewId, result.Error);
            return;
        }

        await _syncService.ProcessInboundOrderAsync(payload.ReceiptId, ct);
    }

    private sealed record IdEnvelope(Guid ReviewId = default, Guid ReceiptId = default);
}
