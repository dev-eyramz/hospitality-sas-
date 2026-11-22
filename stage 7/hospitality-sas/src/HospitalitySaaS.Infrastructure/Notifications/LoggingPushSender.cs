using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Fallback push sender when neither a platform-wide nor a per-tenant
/// FCM/APNS config is present — same role as LoggingSmsSender /
/// LoggingEmailSender: dev/test environments still get a visible
/// record of what would have been sent, instead of a silent no-op or
/// a startup crash.
/// </summary>
public class LoggingPushSender : IPushSender
{
    private readonly ILogger<LoggingPushSender> _logger;

    public LoggingPushSender(ILogger<LoggingPushSender> logger) => _logger = logger;

    public Task<PushSendResult> SendAsync(string deviceToken, string title, string body, IReadOnlyDictionary<string, string>? data, CancellationToken ct)
    {
        _logger.LogInformation("[PUSH-LOG] to {Token}: {Title} — {Body} (data: {Data})",
            deviceToken, title, body, data is null ? "{}" : string.Join(",", data.Select(kv => $"{kv.Key}={kv.Value}")));
        return Task.FromResult(new PushSendResult(true, null));
    }
}
