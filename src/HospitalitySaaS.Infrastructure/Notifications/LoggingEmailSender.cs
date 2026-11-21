using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

public class UnconfiguredEmailSender : IEmailSender
{
    public Task<EmailSendResult> SendAsync(string toEmail, string subject, string body, CancellationToken ct) =>
        Task.FromResult(new EmailSendResult(false, "Email delivery is not configured."));
}
