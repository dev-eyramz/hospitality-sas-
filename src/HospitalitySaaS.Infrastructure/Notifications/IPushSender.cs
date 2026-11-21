namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Push notification delivery, deliberately parallel to ISmsSender /
/// IEmailSender: same real-implementation-plus-logging-fallback shape,
/// same per-tenant factory pattern (IPushSenderFactory, resolving from
/// tenant_integration_configs with integration_type='Push').
/// </summary>
public interface IPushSender
{
    Task<PushSendResult> SendAsync(string deviceToken, string title, string body, IReadOnlyDictionary<string, string>? data, CancellationToken ct);
}

/// <summary>
/// TokenInvalid distinguishes "this token is dead, stop sending to it"
/// (FCM's UNREGISTERED / APNs' BadDeviceToken / Unregistered reasons)
/// from a transient failure worth retrying — UnifiedNotificationDispatcher
/// uses it to flip PushDeviceToken.IsActive off instead of leaving a
/// permanently-broken token being retried on every future notification.
/// </summary>
public record PushSendResult(bool Success, string? Error, bool TokenInvalid = false);
