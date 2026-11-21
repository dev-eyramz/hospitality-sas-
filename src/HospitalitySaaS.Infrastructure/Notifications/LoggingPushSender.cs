using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

public class UnconfiguredPushSender : IPushSender
{
    public Task<PushSendResult> SendAsync(string deviceToken, string title, string body, IReadOnlyDictionary<string, string>? data, CancellationToken ct) =>
        Task.FromResult(new PushSendResult(false, "Push delivery is not configured."));
}
