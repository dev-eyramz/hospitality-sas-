using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Outbox;

/// <summary>
/// Delivers outbox events to a tenant's own registered webhook
/// endpoints (webhook_subscriptions — see
/// 045_webhook_subscriptions.sql). Runs alongside
/// NotificationOutboxEventSender as a second IOutboxEventSender — see
/// OutboxDispatcherService's "MULTIPLE SENDERS" doc comment for how
/// that's wired and its at-least-once implications.
///
/// UNLIKE NotificationOutboxEventSender, this one handles EVERY event
/// type, not a hardcoded few — which events actually go out is
/// entirely the subscribing tenant's choice (their EventTypes list, or
/// "*" for everything), not something this class decides.
///
/// DELIBERATELY DOES NOT THROW on a failed delivery (a non-2xx
/// response, a timeout, DNS failure, whatever) — it records a failed
/// WebhookDeliveryAttempt and moves on. If it threw, OutboxDispatcherService
/// would retry the WHOLE event, which (per that class's doc comment)
/// means re-running every OTHER sender too — a flaky third-party
/// webhook endpoint would then cause duplicate SMS sends as a side
/// effect. See 045_webhook_subscriptions.sql's "KNOWN GAP" note: this
/// means a failed delivery is NOT automatically retried on its own —
/// only visible in the delivery history for now.
/// </summary>
public class WebhookOutboxEventSender : IOutboxEventSender
{
    private const int MaxResponseSnippetBytes = 4000;
    private readonly OutboxDbContext _db;
    private readonly HttpClient _http;
    private readonly ILogger<WebhookOutboxEventSender> _logger;

    public WebhookOutboxEventSender(OutboxDbContext db, HttpClient http, ILogger<WebhookOutboxEventSender> logger)
    {
        _db = db;
        _http = http;
        _logger = logger;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        var subscriptions = await _db.WebhookSubscriptions.AsNoTracking()
            .Where(s => s.TenantId == evt.TenantId && s.IsActive)
            .ToListAsync(ct);

        foreach (var subscription in subscriptions)
        {
            if (!Matches(subscription.EventTypes, evt.EventType))
                continue;

            await DeliverAsync(subscription, evt, ct);
        }
    }

    private static bool Matches(string eventTypesCsv, string eventType)
    {
        if (eventTypesCsv == "*")
            return true;

        return eventTypesCsv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(t => string.Equals(t, eventType, StringComparison.OrdinalIgnoreCase));
    }

    private async Task DeliverAsync(WebhookSubscription subscription, OutboxEvent evt, CancellationToken ct)
    {
        var body = $$"""
            {"id":"{{evt.Id}}","eventType":"{{evt.EventType}}","tenantId":"{{evt.TenantId}}","occurredAt":"{{evt.CreatedAt:O}}","data":{{evt.Payload}}}
            """;

        var attempt = new WebhookDeliveryAttempt
        {
            Id = Guid.NewGuid(),
            TenantId = subscription.TenantId,
            WebhookSubscriptionId = subscription.Id,
            OutboxEventId = evt.Id,
            EventType = evt.EventType,
            AttemptedAt = DateTimeOffset.UtcNow,
            RequestBodySnippet = Truncate(body, 4000),
        };

        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (!WebhookDestinationPolicy.TryParseHttpsUri(subscription.Url, out var destination))
                throw new HttpRequestException("Webhook destination is not an allowed HTTPS URL.");

            using var request = new HttpRequestMessage(HttpMethod.Post, destination)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };

            var signature = Convert.ToHexString(
                HMACSHA256.HashData(Encoding.UTF8.GetBytes(subscription.Secret), Encoding.UTF8.GetBytes(body)));
            request.Headers.Add("X-Webhook-Signature", signature);
            request.Headers.Add("X-Webhook-Event", evt.EventType);
            request.Headers.Add("X-Webhook-Delivery", evt.Id.ToString());
            attempt.RequestHeadersJson = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["Content-Type"] = "application/json; charset=utf-8",
                ["X-Webhook-Signature"] = "sha256=<redacted>",
                ["X-Webhook-Event"] = evt.EventType,
                ["X-Webhook-Delivery"] = evt.Id.ToString(),
            });

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            stopwatch.Stop();

            attempt.Success = response.IsSuccessStatusCode;
            attempt.ResponseStatusCode = (int)response.StatusCode;
            attempt.DurationMs = (int)Math.Max(0, stopwatch.ElapsedMilliseconds);
            attempt.ResponseBodySnippet = await ReadResponseSnippetAsync(response.Content, cts.Token);
            if (!response.IsSuccessStatusCode)
                attempt.Error = Truncate($"Non-success status code: {(int)response.StatusCode}", 1000);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            stopwatch.Stop();
            attempt.Success = false;
            attempt.DurationMs = (int)Math.Max(0, stopwatch.ElapsedMilliseconds);
            attempt.Error = Truncate(ex.Message, 1000);
            _logger.LogWarning(ex, "Webhook delivery failed for subscription {SubscriptionId}, event {EventId}",
                subscription.Id, evt.Id);
        }

        _db.WebhookDeliveryAttempts.Add(attempt);
        await _db.SaveChangesAsync(ct);
    }

    private static string? Truncate(string? value, int maxChars)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value.Length <= maxChars ? value : value[..maxChars] + "...[truncated]";
    }

    private static async Task<string?> ReadResponseSnippetAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxResponseSnippetBytes + 1];
        var bytesRead = 0;
        while (bytesRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(bytesRead), ct);
            if (read == 0)
                break;
            bytesRead += read;
        }

        var truncated = bytesRead > MaxResponseSnippetBytes;
        var snippet = Encoding.UTF8.GetString(buffer, 0, Math.Min(bytesRead, MaxResponseSnippetBytes));
        return truncated ? snippet + "...[truncated]" : snippet;
    }
}
