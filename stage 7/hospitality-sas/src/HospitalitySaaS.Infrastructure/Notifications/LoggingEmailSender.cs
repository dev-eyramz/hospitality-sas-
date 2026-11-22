using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// No external calls — used when SMTP isn't configured (this
/// environment, local dev, CI), same fallback pattern as
/// LoggingSmsSender for Twilio / FakePaymentGateway for Stripe. Logs
/// what WOULD have been sent (including the full body — a password
/// reset link's token is IN that body, so this is genuinely how you
/// complete a reset flow in an environment with no real email
/// provider: read it out of the log) rather than actually sending it.
/// </summary>
public class LoggingEmailSender : IEmailSender
{
    private readonly ILogger<LoggingEmailSender> _logger;

    public LoggingEmailSender(ILogger<LoggingEmailSender> logger)
    {
        _logger = logger;
    }

    public Task<EmailSendResult> SendAsync(string toEmail, string subject, string body, CancellationToken ct)
    {
        _logger.LogInformation(
            "Email (not actually sent — no SMTP provider configured) to {Email}, subject {Subject}:\n{Body}",
            toEmail, subject, body);
        return Task.FromResult(new EmailSendResult(true, null));
    }
}
