using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

public class CustomerTransactionalOutboxEventSender : IOutboxEventSender
{
    private readonly IBackgroundEmailSenderResolver _emailResolver;
    private readonly IBackgroundSmsSenderResolver _smsResolver;
    private readonly ILogger<CustomerTransactionalOutboxEventSender> _logger;

    public CustomerTransactionalOutboxEventSender(
        IBackgroundEmailSenderResolver emailResolver,
        IBackgroundSmsSenderResolver smsResolver,
        ILogger<CustomerTransactionalOutboxEventSender> logger)
    {
        _emailResolver = emailResolver;
        _smsResolver = smsResolver;
        _logger = logger;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(evt.Payload);
        var root = document.RootElement;
        var message = evt.EventType switch
        {
            "Order.Placed" => BuildOrderPlacedMessage(root),
            "Order.StatusChanged" => BuildOrderStatusMessage(root),
            "Order.Cancelled" => BuildOrderStatusMessage(root),
            "MealOrder.Placed" => BuildMealOrderMessage(root, "placed"),
            "MealOrder.StatusChanged" => BuildMealOrderMessage(root, "updated"),
            "Waitlist.Notified" => BuildWaitlistMessage(root),
            _ => null
        };
        if (message is null)
            return;

        var email = GetString(root, "CustomerEmail");
        var phone = GetString(root, "CustomerPhone");
        if (!string.IsNullOrWhiteSpace(email))
        {
            var sender = await _emailResolver.GetSenderAsync(evt.TenantId, ct);
            var result = await sender.SendAsync(email, message.Value.Subject, message.Value.Body, ct);
            if (!result.Success)
                _logger.LogWarning("Customer transactional email failed for outbox event {EventId}: {Error}", evt.Id, result.Error);
        }

        if (!string.IsNullOrWhiteSpace(phone))
        {
            var sender = await _smsResolver.GetSenderAsync(evt.TenantId, ct);
            var result = await sender.SendAsync(phone, message.Value.Body, ct);
            if (!result.Success)
                _logger.LogWarning("Customer transactional SMS failed for outbox event {EventId}: {Error}", evt.Id, result.Error);
        }
    }

    private static (string Subject, string Body)? BuildOrderPlacedMessage(JsonElement root)
    {
        var number = GetString(root, "OrderNumber") ?? "?";
        return ("Order received", $"We received your order #{number}. We'll keep you updated as it progresses.");
    }

    private static (string Subject, string Body)? BuildOrderStatusMessage(JsonElement root)
    {
        var status = GetString(root, "NewStatus") ?? "Cancelled";
        var number = GetString(root, "OrderNumber") ?? "?";
        var message = status switch
        {
            "Confirmed" => $"Your order #{number} has been confirmed.",
            "Ready" => $"Your order #{number} is ready!",
            "OutForDelivery" => $"Your order #{number} is on its way!",
            "Completed" => $"Thanks for your order #{number}!",
            "Cancelled" => $"Your order #{number} has been cancelled.",
            _ => null
        };
        return message is null ? null : ("Order update", message);
    }

    private static (string Subject, string Body)? BuildMealOrderMessage(JsonElement root, string action)
    {
        var status = GetString(root, "Status") ?? (action == "placed" ? "PENDING" : "updated");
        var name = GetString(root, "MemberName") ?? "there";
        var item = GetString(root, "MenuItemName") ?? "meal";
        var date = GetString(root, "MealDate") ?? "";
        var body = $"Hi {name}, your {item} meal order for {date} is {status.ToLowerInvariant()}.";
        return ("Meal order update", body);
    }

    private static (string Subject, string Body)? BuildWaitlistMessage(JsonElement root)
    {
        var name = GetString(root, "CustomerName") ?? "there";
        return ("Your table is ready", $"Hi {name}, your table is ready! Please head to the host stand.");
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
    }
}
