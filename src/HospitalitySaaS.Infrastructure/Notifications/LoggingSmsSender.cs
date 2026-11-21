using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

public class UnconfiguredSmsSender : ISmsSender
{
    public Task<SmsSendResult> SendAsync(string toPhoneNumber, string message, CancellationToken ct) =>
        Task.FromResult(new SmsSendResult(false, "SMS delivery is not configured."));
}
