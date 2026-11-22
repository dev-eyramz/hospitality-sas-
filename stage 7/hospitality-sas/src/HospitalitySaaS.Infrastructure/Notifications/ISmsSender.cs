namespace HospitalitySaaS.Infrastructure.Notifications;

public record SmsSendResult(bool Success, string? Error);

public interface ISmsSender
{
    Task<SmsSendResult> SendAsync(string toPhoneNumber, string message, CancellationToken ct);
}
