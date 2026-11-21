using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// No external calls — used when Twilio isn't configured (this
/// environment, local dev, CI), same fallback pattern as
/// FakePaymentGateway for Stripe. Logs what WOULD have been sent
/// rather than actually sending it, so the notification pipeline
/// (event -> message content -> "send") is still exercisable without
/// real SMS credentials or spending real money on test messages.
/// </summary>
public class LoggingSmsSender : ISmsSender
{
    private readonly ILogger<LoggingSmsSender> _logger;

    public LoggingSmsSender(ILogger<LoggingSmsSender> logger)
    {
        _logger = logger;
    }

    public Task<SmsSendResult> SendAsync(string toPhoneNumber, string message, CancellationToken ct)
    {
        _logger.LogInformation("SMS (not actually sent — no SMS provider configured) to {PhoneNumber}: {Message}", toPhoneNumber, message);
        return Task.FromResult(new SmsSendResult(true, null));
    }
}
