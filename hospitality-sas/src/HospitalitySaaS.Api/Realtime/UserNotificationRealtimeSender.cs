using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Api.Realtime;

/// <summary>
/// Fifth IOutboxEventSender (see OutboxDispatcherService's "MULTIPLE
/// SENDERS" doc comment). Only cares about "InAppNotification.Created"
/// — the event UnifiedNotificationDispatcher chains after writing an
/// InAppNotification row (see that class's TryDeliverInAppAsync).
/// Delivers to the per-user SignalR group TenantEventsHub sets up
/// automatically in OnConnectedAsync — a connected client's
/// notification bell updates the instant this fires; a disconnected
/// user still sees the notification next time they open
/// NotificationsController's inbox (the DB row is the system of
/// record, this is purely a live nudge — see the class doc comment on
/// UnifiedNotificationDispatcher for the same point).
///
/// Registered Singleton, same reasoning as RealtimeOutboxEventSender:
/// IHubContext&lt;THub&gt; is itself a singleton-scoped facade over
/// SignalR's connection registry, so this class needs no per-batch
/// scope.
/// </summary>
public class UserNotificationRealtimeSender : IOutboxEventSender
{
    private readonly IHubContext<TenantEventsHub> _hub;
    private readonly ILogger<UserNotificationRealtimeSender> _logger;

    public UserNotificationRealtimeSender(IHubContext<TenantEventsHub> hub, ILogger<UserNotificationRealtimeSender> logger)
    {
        _hub = hub;
        _logger = logger;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        if (evt.EventType != "InAppNotification.Created")
            return;

        try
        {
            using var doc = JsonDocument.Parse(evt.Payload);
            var root = doc.RootElement;

            if (!root.TryGetProperty("UserAccountId", out var userIdProp) || !userIdProp.TryGetGuid(out var userId))
                return;

            var group = TenantEventsHub.UserGroupName(evt.TenantId, userId);

            await _hub.Clients.Group(group).SendAsync("notification:new", new
            {
                id = root.GetProperty("InAppNotificationId").GetGuid(),
                category = root.GetProperty("Category").GetString(),
                title = root.GetProperty("Title").GetString(),
                body = root.GetProperty("Body").GetString(),
                createdAt = root.GetProperty("CreatedAt").GetDateTimeOffset()
            }, ct);
        }
        catch (JsonException ex)
        {
            // Malformed payload shouldn't crash the dispatcher for
            // every other sender/event in the batch — log and move on,
            // same posture as RealtimeOutboxEventSender's catch block.
            _logger.LogWarning(ex, "Could not parse InAppNotification.Created payload for event {EventId}", evt.Id);
        }
    }
}
