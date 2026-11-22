using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Api.Realtime;

/// <summary>
/// Third IOutboxEventSender alongside NotificationOutboxEventSender
/// and WebhookOutboxEventSender — see OutboxDispatcherService's
/// "MULTIPLE SENDERS" doc comment for the shared at-least-once
/// semantics. Unlike those two, this one only cares about event types
/// whose payload carries a VenueId (see the enrichments made to
/// Order.Placed/Order.StatusChanged/Kitchen.TicketFired/
/// Kitchen.TicketAmended's publish call sites alongside this class) —
/// everything else is silently ignored, same
/// switch-with-default-no-op posture as NotificationOutboxEventSender.
///
/// Registered as Singleton (see Program.cs) — IHubContext&lt;THub&gt;
/// is itself a SignalR-registered singleton, and this class has no
/// other dependency, so unlike WebhookOutboxEventSender it doesn't need
/// the same per-batch-scope treatment.
/// </summary>
public class RealtimeOutboxEventSender : IOutboxEventSender
{
    private static readonly HashSet<string> VenueScopedEventTypes = new(StringComparer.Ordinal)
    {
        "Order.Placed", "Order.StatusChanged", "Kitchen.TicketFired", "Kitchen.TicketAmended"
    };

    private readonly IHubContext<TenantEventsHub> _hub;
    private readonly ILogger<RealtimeOutboxEventSender> _logger;

    public RealtimeOutboxEventSender(IHubContext<TenantEventsHub> hub, ILogger<RealtimeOutboxEventSender> logger)
    {
        _hub = hub;
        _logger = logger;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        if (!VenueScopedEventTypes.Contains(evt.EventType))
            return;

        try
        {
            // Parsed once, kept alive for the whole method (JsonDocument's
            // RootElement is only valid while the document isn't disposed)
            // — the earlier draft of this method parsed twice and disposed
            // the first JsonDocument before using a second one built for
            // the SendAsync call, which was both wasteful and, had the
            // ordering been slightly different, a use-after-dispose risk.
            using var doc = JsonDocument.Parse(evt.Payload);

            if (!doc.RootElement.TryGetProperty("VenueId", out var venueIdProp) || !venueIdProp.TryGetGuid(out var venueId))
                return; // shouldn't happen for the event types above, but a payload shape drifting shouldn't crash the dispatcher

            // Payload is already valid JSON (see OutboxExtensions —
            // PublishOutboxEvent serializes it going in), so this is sent
            // as-is rather than re-serialized/re-shaped — clients get
            // exactly the same event data every other outbox consumer
            // (webhooks, SMS) would have seen.
            await _hub.Clients.Group(TenantEventsHub.GroupName(evt.TenantId, venueId))
                .SendAsync("outboxEvent", new { evt.Id, evt.EventType, evt.CreatedAt, Data = doc.RootElement }, ct);
        }
        catch (JsonException ex)
        {
            // A malformed payload here is a bug elsewhere (something
            // publishing bad JSON), not a reason to fail this whole
            // outbox event and trigger OutboxDispatcherService's
            // retry-every-sender behavior — log and move on, same
            // "don't compound an unrelated sender's failure" posture
            // as WebhookOutboxEventSender's delivery-failure handling.
            _logger.LogWarning(ex, "Could not parse outbox event {EventId} payload for realtime push", evt.Id);
        }
    }
}
