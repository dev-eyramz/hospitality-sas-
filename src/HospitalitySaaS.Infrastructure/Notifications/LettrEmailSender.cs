using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

public sealed class LettrEmailSender : IEmailSender
{
    private static readonly Uri SendEmailUri = new("https://app.lettr.com/api/emails");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _fromAddress;
    private readonly string? _fromName;
    private readonly ILogger<LettrEmailSender> _logger;

    public LettrEmailSender(
        HttpClient httpClient,
        string apiKey,
        string fromAddress,
        string? fromName,
        ILogger<LettrEmailSender> logger)
    {
        _httpClient = httpClient;
        _apiKey = apiKey;
        _fromAddress = fromAddress;
        _fromName = fromName;
        _logger = logger;
    }

    public async Task<EmailSendResult> SendAsync(string toEmail, string subject, string body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_apiKey) || string.IsNullOrWhiteSpace(_fromAddress))
            return new EmailSendResult(false, "Lettr requires an API key and a verified from address.");

        using var request = new HttpRequestMessage(HttpMethod.Post, SendEmailUri)
        {
            Content = JsonContent.Create(new LettrEmailRequest(
                _fromAddress,
                _fromName,
                [toEmail],
                subject,
                body,
                new LettrEmailOptions(Transactional: true, OpenTracking: false, ClickTracking: false)),
                options: JsonOptions)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        try
        {
            using var response = await _httpClient.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return new EmailSendResult(true, null);

            var message = await ReadErrorMessageAsync(response, ct);
            _logger.LogWarning(
                "Lettr email delivery failed with HTTP {StatusCode}: {Error}",
                (int)response.StatusCode,
                message);
            return new EmailSendResult(false, message);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Could not reach the Lettr email API.");
            return new EmailSendResult(false, "Could not reach the Lettr email API.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "The Lettr email API request timed out.");
            return new EmailSendResult(false, "The Lettr email API request timed out.");
        }
    }

    private static async Task<string> ReadErrorMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<LettrErrorResponse>(cancellationToken: ct);
            if (!string.IsNullOrWhiteSpace(error?.Message))
                return error.Message;
        }
        catch (JsonException)
        {
        }

        return $"Lettr returned HTTP {(int)response.StatusCode}.";
    }

    private sealed record LettrEmailRequest(
        [property: JsonPropertyName("from")] string From,
        [property: JsonPropertyName("from_name")] string? FromName,
        [property: JsonPropertyName("to")] string[] To,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("options")] LettrEmailOptions Options);

    private sealed record LettrEmailOptions(
        [property: JsonPropertyName("transactional")] bool Transactional,
        [property: JsonPropertyName("open_tracking")] bool OpenTracking,
        [property: JsonPropertyName("click_tracking")] bool ClickTracking);

    private sealed record LettrErrorResponse(
        [property: JsonPropertyName("message")] string? Message);
}
