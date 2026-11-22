using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Replaces the old LoggingOutboxEventSender stub with something that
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
/// EMAIL: not implemented. SMS covers the two highest-value customer
/// touchpoints this system currently has payloads for (order ready,
/// table ready). A SendGrid-based IEmailSender would follow the exact
/// same pattern as ISmsSender/TwilioSmsSender — real implementation +
/// logging fallback — when there's an actual need for it (e.g. a
/// receipt emailed after payment).
/// </summary>
public class NotificationOutboxEventSender : IOutboxEventSender
{
    private readonly ISmsSender _sms;
    private readonly ILogger<NotificationOutboxEventSender> _logger;

    public NotificationOutboxEventSender(ISmsSender sms, ILogger<NotificationOutboxEventSender> logger)
    {
        _sms = sms;
        _logger = logger;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        using var payload = JsonDocument.Parse(evt.Payload);
        var root = payload.RootElement;

        switch (evt.EventType)
        {
            case "Order.StatusChanged":
                await HandleOrderStatusChangedAsync(root, ct);
                break;

            case "Waitlist.Notified":
                await HandleWaitlistNotifiedAsync(root, ct);
                break;

            default:
                // Not a customer-notification-worthy event type (or
                // doesn't carry contact info yet) — deliberately a
                // no-op, not a warning. See class doc comment.
                _logger.LogDebug("Outbox event {EventType} has no notification handler — skipped.", evt.EventType);
                break;
        }
    }

    private async Task HandleOrderStatusChangedAsync(JsonElement root, CancellationToken ct)
    {
        if (!root.TryGetProperty("CustomerPhone", out var phoneProp) || phoneProp.ValueKind != JsonValueKind.String)
            return; // no phone on file for this order (common for dine-in/in-person orders) — nothing to send

        var phone = phoneProp.GetString();
        if (string.IsNullOrWhiteSpace(phone))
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
            return; // status change not one we text customers about (e.g. internal Confirmed/Preparing transitions)

        var result = await _sms.SendAsync(phone, message, ct);
        if (!result.Success)
            _logger.LogWarning("Failed to send order-status SMS: {Error}", result.Error);
    }

    private async Task HandleWaitlistNotifiedAsync(JsonElement root, CancellationToken ct)
    {
        if (!root.TryGetProperty("CustomerPhone", out var phoneProp) || phoneProp.ValueKind != JsonValueKind.String)
            return;

        var phone = phoneProp.GetString();
        if (string.IsNullOrWhiteSpace(phone))
            return;

        var name = root.TryGetProperty("CustomerName", out var nameProp) ? nameProp.GetString() : "there";
        var message = $"Hi {name}, your table is ready! Please head to the host stand.";

        var result = await _sms.SendAsync(phone, message, ct);
        if (!result.Success)
            _logger.LogWarning("Failed to send waitlist SMS: {Error}", result.Error);
    }
}
