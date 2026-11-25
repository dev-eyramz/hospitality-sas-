namespace HospitalitySaaS.Domain.Entities;

/// <summary>
/// Backs webhook_subscriptions (045_webhook_subscriptions.sql). A
/// tenant's own registration for "notify my endpoint when X happens
/// on my account" — see that migration's doc comment for how this
/// differs from TenantPaymentGatewayConfig.WebhookUrl.
/// </summary>
public class WebhookSubscription : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Url { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty;
    public string EventTypes { get; set; } = string.Empty; // comma-separated, or "*"
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Backs webhook_delivery_attempts — immutable delivery history, see
/// migration doc comment.
/// </summary>
public class WebhookDeliveryAttempt : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid WebhookSubscriptionId { get; set; }
    public Guid OutboxEventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public bool Success { get; set; }
    public int? ResponseStatusCode { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset AttemptedAt { get; set; }
    public string? RequestHeadersJson { get; set; }
    public string? RequestBodySnippet { get; set; }
    public string? ResponseBodySnippet { get; set; }
    public int? DurationMs { get; set; }
}
