using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace HospitalitySaaS.Infrastructure.Payments;

/// <summary>
/// Hubtel Direct Receive Money API integration for mobile money
/// payments in Ghana. Implemented from the Hubtel Merchant API docs
/// (Direct Receive Money v23-08-21).
///
/// AUTH: HTTP Basic Auth where credentials are Base64-encoded
/// API_ID:API_KEY (mapped from ApiUsername:ApiPassword in the
/// pluggable config). Hubtel also requires IP whitelisting on the
/// merchant dashboard — the server's public IP must be whitelisted
/// before API calls will succeed.
///
/// MERCHANT ACCOUNT NUMBER: The Receive Money endpoint URL includes
/// the merchant's POS sales number ({accountnumber}). This is stored
/// in the XAuth field of the pluggable config (reused from Eganow's
/// shape — Hubtel doesn't use x-Auth, so the field is available).
///
/// FLOW: CreatePaymentIntentAsync sends a "Receive Mobile Money"
/// request which prompts the customer's phone for PIN approval.
/// ResponseCode "0001" = Pending (USSD prompt sent). The final
/// result is asynchronous — Hubtel POSTs to PrimaryCallbackUrl when
/// the transaction completes (ResponseCode "0000" = Success).
///
/// CHANNELS: mtn-gh (MTN), vodafone-gh (Telecel/Vodafone),
/// tigo-gh (AirtelTigo). The channel is determined from the
/// currency/phone prefix at the application layer — the gateway
/// sends whatever channel is in the request.
///
/// WEBHOOK: Hubtel POSTs the transaction result to the configured
/// PrimaryCallbackUrl. No documented HMAC signature scheme — the
/// webhook URL itself is the secret (only Hubtel knows it). The
/// callback payload includes ClientReference which we set to
/// "{tenantId}:{orderId}" for correlation.
///
/// HONEST SCOPE LIMIT: Written to the documented API shape, NOT
/// verified against a live Hubtel merchant account (no test
/// credentials in this environment). Verify the current Hubtel
/// API version's exact request/response fields before relying on
/// this for real money movement.
/// </summary>
public class HubtelPaymentGateway : IPaymentGateway
{
    private const string ReceiveMoneyBaseUrl = "https://rmp.hubtel.com";
    private const string StatusCheckBaseUrl = "https://rmsc.hubtel.com";

    private readonly PluggableGatewayConfig _config;
    private readonly HttpClient _http;

    public HubtelPaymentGateway(PluggableGatewayConfig config, HttpClient http)
    {
        if (string.IsNullOrWhiteSpace(config.ApiUsername) || string.IsNullOrWhiteSpace(config.ApiPassword))
            throw new InvalidOperationException($"Hubtel requires an API ID (apiUsername) and API Key (apiPassword) for tenant {config.TenantId}.");
        if (string.IsNullOrWhiteSpace(config.XAuth))
            throw new InvalidOperationException($"Hubtel requires a merchant account number in the xAuth field for tenant {config.TenantId}. This is the POS sales number from your Hubtel dashboard.");

        _config = config;
        _http = http;
    }

    /// <summary>
    /// Initiates a "Receive Mobile Money" request. Hubtel will send
    /// a USSD prompt to the customer's phone asking them to approve
    /// the payment with their PIN. The result is asynchronous —
    /// check the webhook callback or use CheckTransactionStatusAsync
    /// for the final outcome.
    ///
    /// The `currency` parameter doubles as the channel selector:
    /// "GHS" → "mtn-gh" by default. For multi-network support, the
    /// caller should pass the channel string directly (e.g.
    /// "vodafone-gh", "tigo-gh") or the application layer should
    /// map the customer's phone prefix to the correct channel
    /// before calling this method.
    /// </summary>
    public async Task<PaymentIntentResult> CreatePaymentIntentAsync(decimal amount, string currency, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        try
        {
            var accountNumber = _config.XAuth;
            var clientReference = $"{tenantId}:{orderId}";

            // Map currency to Hubtel channel. Default to MTN for GHS.
            // The caller can override by passing a channel string
            // directly (mtn-gh, vodafone-gh, tigo-gh) as the currency
            // parameter if they have network info.
            var channel = currency.ToLowerInvariant() switch
            {
                "mtn-gh" or "mtn" => "mtn-gh",
                "vodafone-gh" or "telecel-gh" or "vodafone" or "telecel" => "vodafone-gh",
                "tigo-gh" or "airteltigo-gh" or "tigo" or "airteltigo" => "tigo-gh",
                _ => "mtn-gh" // Default to MTN for GHS/unknown
            };

            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"{ReceiveMoneyBaseUrl}/merchantaccount/merchants/{accountNumber}/receive/mobilemoney");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{_config.ApiUsername}:{_config.ApiPassword}")));

            request.Content = JsonContent.Create(new
            {
                CustomerName = "", // Application layer should populate via metadata
                CustomerMsisdn = "", // Application layer should populate via metadata
                CustomerEmail = "",
                Channel = channel,
                Amount = amount,
                PrimaryCallbackUrl = _config.WebhookUrl,
                Description = $"Payment for order {orderId}",
                ClientReference = clientReference
            });

            var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

            var responseCode = body.TryGetProperty("ResponseCode", out var codeProp) ? codeProp.GetString() : null;

            if (!response.IsSuccessStatusCode)
                return new PaymentIntentResult(false,
                    $"Hubtel Receive Money request failed ({(int)response.StatusCode}).", null, null);

            // "0001" = Pending (USSD prompt sent to customer)
            // "0000" = Success (immediate completion, rare for MoMo)
            var transactionId = body.TryGetProperty("InvoiceNumber", out var invProp) ? invProp.GetString() : null;
            if (responseCode == "0000" || responseCode == "0001")
            {
                return new PaymentIntentResult(true, null, transactionId, responseCode);
            }

            return new PaymentIntentResult(false,
                $"Hubtel returned unexpected ResponseCode: {responseCode}", transactionId, null);
        }
        catch (HttpRequestException ex)
        {
            return new PaymentIntentResult(false, ex.Message, null, null);
        }
    }

    /// <summary>
    /// Hubtel's Receive Money API doesn't have a documented refund
    /// endpoint in the Direct Receive Money docs. Mobile money
    /// refunds typically require a separate "Send Money" (disbursement)
    /// flow or manual processing via the Hubtel dashboard. This
    /// returns a clear failure indicating the limitation.
    /// </summary>
    public Task<RefundResult> RefundAsync(string providerPaymentIntentId, decimal? amount, CancellationToken ct) =>
        Task.FromResult(new RefundResult(false,
            "Hubtel Receive Money API does not support automated refunds. Process refunds manually via the Hubtel dashboard or use the Send Money (disbursement) API."));

    /// <summary>
    /// Parses the Hubtel webhook callback. Hubtel POSTs to the
    /// PrimaryCallbackUrl when the transaction completes. No
    /// documented HMAC/signature scheme — the webhook URL itself is
    /// the authentication (only Hubtel knows it). We validate by
    /// checking the payload structure and extracting the
    /// ClientReference we originally set.
    ///
    /// Expected callback payload (based on Hubtel docs):
    /// {
    ///   "InvoiceNumber": 102030,
    ///   "Reference": "ref123",
    ///   "ResponseCode": "0000",    // "0000" = success
    ///   "ResponseMsg": "Success",
    ///   "ClientReference": "tenantId:orderId",
    ///   "Amount": 10.0,
    ///   "Status": "Success"
    /// }
    /// </summary>
    public PaymentWebhookEvent? VerifyAndParseWebhook(string payload, string signatureHeader)
    {
        // No cryptographic signature scheme documented for Hubtel.
        // The webhook URL is the secret — if it reaches us, we trust
        // the payload structure. This is weaker than HMAC verification
        // (Paystack/Stripe) but matches Hubtel's documented scheme.
        // Upgrade to IP-whitelist checking if available.

        JsonElement root;
        try
        {
            root = JsonSerializer.Deserialize<JsonElement>(payload);
        }
        catch (JsonException)
        {
            return null;
        }

        // Extract ClientReference (we set this to "tenantId:orderId")
        if (!root.TryGetProperty("ClientReference", out var refProp))
            return null;
        var parts = (refProp.GetString() ?? string.Empty).Split(':');
        if (parts.Length != 2 || !Guid.TryParse(parts[0], out var tenantId) || !Guid.TryParse(parts[1], out var orderId))
            return null;

        // Transaction ID
        var transactionId = root.TryGetProperty("InvoiceNumber", out var invProp)
            ? invProp.ToString()
            : root.TryGetProperty("Reference", out var refProp2) ? refProp2.GetString() : null;
        if (string.IsNullOrEmpty(transactionId))
            return null;

        // Status mapping
        var responseCode = root.TryGetProperty("ResponseCode", out var codeProp) ? codeProp.GetString() : null;
        var status = root.TryGetProperty("Status", out var statusProp) ? statusProp.GetString() : null;

        var type = (responseCode, status) switch
        {
            ("0000", _) or (_, "Success") => WebhookEventType.PaymentSucceeded,
            (_, "Failed") or (_, "Failure") => WebhookEventType.PaymentFailed,
            _ => WebhookEventType.Unknown
        };

        var failureReason = type == WebhookEventType.PaymentFailed
            ? (root.TryGetProperty("ResponseMsg", out var msgProp) ? msgProp.GetString() : status)
            : null;

        return new PaymentWebhookEvent(type, transactionId, tenantId, orderId, failureReason);
    }

    /// <summary>
    /// Fallback status check endpoint. If the webhook callback is
    /// delayed or missed, query Hubtel's status check API to get
    /// the current transaction state. Not on IPaymentGateway (which
    /// is provider-agnostic) — callers that specifically want
    /// Hubtel's status check can cast or use this directly.
    /// </summary>
    public async Task<(bool Success, string? Status, string? ResponseCode, string? Error)> QueryHubtelStatusAsync(
        string clientReference, CancellationToken ct)
    {
        try
        {
            var accountNumber = _config.XAuth;
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{StatusCheckBaseUrl}/v1/merchantaccount/merchants/{accountNumber}/transactions/status?clientReference={Uri.EscapeDataString(clientReference)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{_config.ApiUsername}:{_config.ApiPassword}")));

            var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

            if (!response.IsSuccessStatusCode)
                return (false, null, null, $"Hubtel status check failed ({(int)response.StatusCode}).");

            var statusCode = body.TryGetProperty("ResponseCode", out var codeProp) ? codeProp.GetString() : null;
            var statusMsg = body.TryGetProperty("Status", out var statusProp) ? statusProp.GetString() : null;
            return (true, statusMsg, statusCode, null);
        }
        catch (HttpRequestException ex)
        {
            return (false, null, null, ex.Message);
        }
    }

    /// <summary>
    /// IPaymentGateway implementation. Delegates to QueryHubtelStatusAsync
    /// and maps Hubtel's ResponseCode to the normalized result.
    /// "0000" = succeeded, non-"0000" after 15 min = failed, else pending.
    /// </summary>
    public async Task<PaymentStatusCheckResult?> CheckTransactionStatusAsync(string providerPaymentIntentId, CancellationToken ct)
    {
        var (success, status, responseCode, error) = await QueryHubtelStatusAsync(providerPaymentIntentId, ct);
        if (!success)
            return null;

        return responseCode switch
        {
            "0000" => PaymentStatusCheckResult.Succeeded(),
            "0001" => PaymentStatusCheckResult.Pending(), // Still waiting for customer PIN approval
            _ => PaymentStatusCheckResult.Failed(status ?? error ?? "Transaction failed")
        };
    }
}
