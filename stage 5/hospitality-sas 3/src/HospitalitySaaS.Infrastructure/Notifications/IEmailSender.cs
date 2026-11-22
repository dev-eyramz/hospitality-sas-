namespace HospitalitySaaS.Infrastructure.Notifications;

public record EmailSendResult(bool Success, string? Error);

public interface IEmailSender
{
    Task<EmailSendResult> SendAsync(string toEmail, string subject, string body, CancellationToken ct);
}
