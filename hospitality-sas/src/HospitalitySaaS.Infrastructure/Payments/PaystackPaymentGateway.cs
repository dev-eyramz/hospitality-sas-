using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HospitalitySaaS.Infrastructure.Payments;

/// <summary>
/// Paystack integration. Unlike Eganow, Paystack's Transaction API
/// (Initialize/Verify/Refund) and webhook signing scheme
/// (x-paystack-signature = HMAC-SHA512 of the raw request body, keyed
/// with the account's secret key) are stable, public, well-documented
/// API surface — same "written to the documented shape, not run
/// against a live account here (no network access)" confidence level
/// as StripePaymentGateway, not the ASSUMED-endpoint caveat that
/// applies to EganowPaymentGateway's collection/refund/webhook methods.
///
/// Paystack auth is a single secret key (Bearer), not the
/// username+password-to-bearer-token flow Eganow uses — so this reads
/// ApiPassword as "the secret key" from the shared pluggable-config
/// shape rather than needing every field that shape offers. ApiUsername
/// and XAuth are unused for Paystack; PlatformAdminPaymentGatewayService
/// only requires the fields each provider actually needs (see its
/// validation), so leaving them blank for a Paystack config is
/// expected, not a data-entry mistake.
/// </summary>
public class PaystackPaymentGateway : IPaymentGateway
{
    private const string BaseUrl = "https://api.paystack.co";

    private readonly string _secretKey;
    private readonly string? _callbackUrl;
    private readonly HttpClient _http;

    public PaystackPaymentGateway(PluggableGatewayConfig config, HttpClient http)
    {
        _secretKey = config.ApiPassword
            ?? throw new InvalidOperationException($"Paystack requires a secret key (stored as api_password) for tenant {config.TenantId}.");
        _callbackUrl = config.WebhookUrl;
        _http = http;
    }

    public async Task<PaymentIntentResult> CreatePaymentIntentAsync(decimal amount, string currency, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/transaction/initialize");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secretKey);
            request.Content = JsonContent.Create(new
            {
                // Paystack amounts are in the smallest currency unit
                // (kobo/pesewas/cents), same convention as Stripe —
                // see StripePaymentGateway.ToSmallestCurrencyUnit.
                amount = (long)Math.Round(amount * 100, MidpointRounding.AwayFromZero),
                currency = currency.ToUpperInvariant(),
                reference = $"{tenantId}:{orderId}:{Guid.NewGuid():N}",
                callback_url = _callbackUrl
            });

            var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

            var ok = response.IsSuccessStatusCode && body.TryGetProperty("status", out var statusProp) && statusProp.GetBoolean();
            if (!ok)
            {
                var message = body.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : null;
                return new PaymentIntentResult(false, message ?? $"Paystack initialize failed ({(int)response.StatusCode}).", null, null);
            }

            var data = body.GetProperty("data");
            var reference = data.GetProperty("reference").GetString();
            var authorizationUrl = data.TryGetProperty("authorization_url", out var urlProp) ? urlProp.GetString() : null;
            return new PaymentIntentResult(true, null, reference, authorizationUrl);
        }
        catch (HttpRequestException ex)
        {
            return new PaymentIntentResult(false, ex.Message, null, null);
        }
    }

    public async Task<RefundResult> RefundAsync(string providerPaymentIntentId, decimal? amount, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/refund");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secretKey);
            var payload = amount is null
                ? (object)new { transaction = providerPaymentIntentId }
                : new { transaction = providerPaymentIntentId, amount = (long)Math.Round(amount.Value * 100, MidpointRounding.AwayFromZero) };
            request.Content = JsonContent.Create(payload);

            var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return new RefundResult(true, null);

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var message = body.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : null;
            return new RefundResult(false, message ?? $"Paystack refund failed ({(int)response.StatusCode}).");
        }
        catch (HttpRequestException ex)
        {
            return new RefundResult(false, ex.Message);
        }
    }

    /// <summary>
    /// Paystack's documented scheme: HMAC-SHA512 of the raw request
    /// body, keyed with the secret key, hex-encoded, sent as
    /// x-paystack-signature. This IS a genuine cryptographic signature
    /// check (unlike EganowPaymentGateway's shared-secret-header
    /// stand-in) — safe to trust the payload's reference field
    /// afterward, same trust boundary Stripe's EventUtility.ConstructEvent
    /// establishes.
    /// </summary>
    public PaymentWebhookEvent? VerifyAndParseWebhook(string payload, string signatureHeader)
    {
        if (string.IsNullOrEmpty(signatureHeader))
            return null;

        var computed = Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(_secretKey), Encoding.UTF8.GetBytes(payload)));
        if (!string.Equals(computed, signatureHeader, StringComparison.OrdinalIgnoreCase))
            return null;

        JsonElement root;
        try
        {
            root = JsonSerializer.Deserialize<JsonElement>(payload);
        }
        catch (JsonException)
        {
            return null;
        }

        var eventName = root.TryGetProperty("event", out var evProp) ? evProp.GetString() : null;
        if (!root.TryGetProperty("data", out var data))
            return null;

        var reference = data.TryGetProperty("reference", out var refProp) ? refProp.GetString() : null;
        var parts = (reference ?? string.Empty).Split(':');
        if (parts.Length < 2 || !Guid.TryParse(parts[0], out var tenantId) || !Guid.TryParse(parts[1], out var orderId))
            return null;

        var type = eventName switch
        {
            "charge.success" => WebhookEventType.PaymentSucceeded,
            "charge.failed" => WebhookEventType.PaymentFailed,
            _ => WebhookEventType.Unknown
        };

        var failureReason = type == WebhookEventType.PaymentFailed && data.TryGetProperty("gateway_response", out var reasonProp)
            ? reasonProp.GetString()
            : null;

        return new PaymentWebhookEvent(type, reference!, tenantId, orderId, failureReason);
    }

    /// <summary>
    /// Queries Paystack's verify transaction endpoint to check the
    /// current status of a transaction. Paystack's status values:
    /// "success" = succeeded, "failed" = failed, "abandoned" = failed,
    /// anything else = still pending.
    /// </summary>
    public async Task<PaymentStatusCheckResult?> CheckTransactionStatusAsync(string providerPaymentIntentId, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{BaseUrl}/transaction/verify/{Uri.EscapeDataString(providerPaymentIntentId)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secretKey);

            var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (!body.TryGetProperty("data", out var data))
                return null;

            var status = data.TryGetProperty("status", out var s) ? s.GetString() : null;
            var gatewayResponse = data.TryGetProperty("gateway_response", out var gr) ? gr.GetString() : null;

            return status?.ToLowerInvariant() switch
            {
                "success" => PaymentStatusCheckResult.Succeeded(),
                "failed" or "abandoned" => PaymentStatusCheckResult.Failed(gatewayResponse ?? status),
                _ => PaymentStatusCheckResult.Pending()
            };
        }
        catch
        {
            return null;
        }
    }
}
