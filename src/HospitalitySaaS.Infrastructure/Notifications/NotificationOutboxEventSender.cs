using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Replaces the old LoggingOutboxEventSender with something that
/// actually decides what's customer-facing and sends it — not every
/// outbox event is a notification (Kitchen.TicketFired isn't meant
/// for a customer), and the ones that are need their payload parsed
/// to find contact info and compose an actual message.
///
/// DELIBERATELY NARROW: only a few event types are handled below —
/// the ones whose payload already carries a phone number (see the
/// PublishOutboxEvent call sites for each). Extending this to more
/// event types means enriching that event's payload with the contact
/// info first (as OrderService.UpdateStatusAsync's "Order.StatusChanged"
/// publish was updated to do in this same round — see that method).
/// Unhandled event types fall through silently rather than erroring —
/// this dispatcher's job is customer notification, not universal
/// outbox processing; other consumers of the same outbox table (an
/// analytics pipeline, e.g.) are free to exist independently.
///
/// Customer-facing notifications are delivered through email. SMS
/// remains supported by the provider/factory layer for future opt-in,
/// but this sender does not require an SMS integration.
/// </summary>
public class NotificationOutboxEventSender : IOutboxEventSender
{
    private readonly IBackgroundEmailSenderResolver _emailResolver;
    private readonly ILogger<NotificationOutboxEventSender> _logger;

    public NotificationOutboxEventSender(
        IBackgroundEmailSenderResolver emailResolver,
        ILogger<NotificationOutboxEventSender> logger)
    {
        _emailResolver = emailResolver;
        _logger = logger;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        using var payload = JsonDocument.Parse(evt.Payload);
        var root = payload.RootElement;

        switch (evt.EventType)
        {
            case "Order.StatusChanged":
                await HandleOrderStatusChangedAsync(evt.TenantId, root, ct);
                break;

            case "Waitlist.Notified":
                await HandleWaitlistNotifiedAsync(evt.TenantId, root, ct);
                break;

            default:
                // Not a customer-notification-worthy event type (or
                // doesn't carry contact info yet) — deliberately a
                // no-op, not a warning. See class doc comment.
                _logger.LogDebug("Outbox event {EventType} has no notification handler — skipped.", evt.EventType);
                break;
        }
    }

    private async Task HandleOrderStatusChangedAsync(Guid tenantId, JsonElement root, CancellationToken ct)
    {
        if (!root.TryGetProperty("CustomerEmail", out var emailProp) || emailProp.ValueKind != JsonValueKind.String)
            return; // no phone on file for this order (common for dine-in/in-person orders) — nothing to send

        var email = emailProp.GetString();
        if (string.IsNullOrWhiteSpace(email))
            return;

        var newStatus = root.TryGetProperty("NewStatus", out var statusProp) ? statusProp.GetString() : null;
        var orderNumber = root.TryGetProperty("OrderNumber", out var numProp) ? numProp.GetRawText() : "?";

        var message = newStatus switch
        {
            "Ready" => $"Your order #{orderNumber} is ready!",
            "OutForDelivery" => $"Your order #{orderNumber} is on its way!",
            "Completed" => $"Thanks for your order #{orderNumber}!",
            _ => null
        };

        if (message is null)
            return;

        var sender = await _emailResolver.GetSenderAsync(tenantId, ct);
        var result = await sender.SendAsync(email, "Order update", message, ct);
        if (!result.Success)
            _logger.LogWarning("Failed to send order-status email: {Error}", result.Error);
    }

    private async Task HandleWaitlistNotifiedAsync(Guid tenantId, JsonElement root, CancellationToken ct)
    {
        if (!root.TryGetProperty("CustomerEmail", out var emailProp) || emailProp.ValueKind != JsonValueKind.String)
            return;

        var email = emailProp.GetString();
        if (string.IsNullOrWhiteSpace(email))
            return;

        var name = root.TryGetProperty("CustomerName", out var nameProp) ? nameProp.GetString() : "there";
        var message = $"Hi {name}, your table is ready! Please head to the host stand.";

        var sender = await _emailResolver.GetSenderAsync(tenantId, ct);
        var result = await sender.SendAsync(email, "Your table is ready", message, ct);
        if (!result.Success)
            _logger.LogWarning("Failed to send waitlist email: {Error}", result.Error);
    }
}
