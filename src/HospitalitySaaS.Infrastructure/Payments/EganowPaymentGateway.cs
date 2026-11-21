using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace HospitalitySaaS.Infrastructure.Payments;

/// <summary>
/// Eganow Payment Gateway API 2.0 integration
/// (developer.sandbox.egacoreapi.com), built from the Eganow
/// Developer API docs supplied for this integration.
///
/// AUTH MODEL (confirmed from docs):
///   1. API username (Secret Username) + API password (Secret Password)
///      → bearer token via HTTP Basic Auth (POST /api/auth/login).
///   2. All subsequent API calls require BOTH:
///      - Authorization: Bearer {token}
///      - x-Auth: {x-Auth value from credentials}
///   3. Credentials are PER-SERVICE — a merchant account can have
///      multiple services (e.g. "CEDI 3DS", "USD 2DS", "USD 3DS"),
///      each with its own username/password/x-Auth triple. The
///      service_label field in tenant_payment_gateway_configs
///      disambiguates these (see migration 033).
///
/// CONFIRMED ENDPOINTS:
///   - POST /api/vas/kyc — beneficiary name enquiry (VerifyBeneficiaryAsync)
///     Requires: Bearer token + x-Auth
///     Body: { paypartnerCode, accountNoOrCardNoOrMSISDN, languageId, countryCode }
///     Paypartner codes: MTNGH (MTN), TCELGH (Telecel), ATGH (AirtelTigo),
///     CARDGATEWAY (Mastercard/Visa), plus many bank codes.
///
/// ASSUMED ENDPOINTS (not in supplied docs excerpt — only KYC was provided):
///   - POST /api/vas/collections — initiate payment collection
///   - POST /api/vas/collections/{id}/refund — refund
///   These follow the same auth pattern (Bearer + x-Auth). The collection
///   endpoint likely accepts amount, currency, reference, callbackUrl.
///
/// STATUS VALUES (from docs):
///   SUCCESSFUL, FAILED, PENDING, AUTHENTICATION_IN_PROGRESS (3DS card),
///   EXPIRED (card), CANCELLED (card)
///
/// HONEST SCOPE: VerifyBeneficiaryAsync is implemented against the
/// confirmed KYC endpoint. CreatePaymentIntentAsync, RefundAsync, and
/// VerifyAndParseWebhook are written against the most defensible reading
/// of the auth model and status vocabulary — but the exact collection
/// endpoint path is an ASSUMPTION. Get the full collections/payments doc
/// section from Eganow before relying on this for real money movement.
/// </summary>
public class EganowPaymentGateway : IPaymentGateway
{
    private const string BaseUrl = "https://developer.sandbox.egacoreapi.com";

    /// <summary>
    /// Bearer tokens expire every 50 minutes on Eganow. We cache them
    /// for 40 minutes (10-minute safety margin) to avoid a login call
    /// on every API request. Keyed by tenant ID so each tenant's
    /// credential set gets its own cached token. Static because
    /// gateway instances are built fresh per call by
    /// PaymentGatewayFactory — instance-level caching would be useless.
    /// </summary>
    private static readonly ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAt)> TokenCache = new();

    /// <summary>
    /// Cache TTL: 40 minutes. Eganow tokens expire at 50, so this
    /// gives a 10-minute safety margin against clock skew or slow
    /// requests pushing us past the real expiry.
    /// </summary>
    private static readonly TimeSpan TokenCacheTtl = TimeSpan.FromMinutes(40);

    private readonly PluggableGatewayConfig _config;
    private readonly HttpClient _http;

    public EganowPaymentGateway(PluggableGatewayConfig config, HttpClient http)
    {
        if (string.IsNullOrWhiteSpace(config.ApiUsername) || string.IsNullOrWhiteSpace(config.ApiPassword))
            throw new InvalidOperationException($"Eganow requires an API username and password for tenant {config.TenantId}.");
        if (string.IsNullOrWhiteSpace(config.XAuth))
            throw new InvalidOperationException($"Eganow requires an x-Auth value for tenant {config.TenantId}.");

        _config = config;
        _http = http;
    }

    /// <summary>
    /// The one endpoint the supplied docs actually specify. Confirms
    /// a beneficiary account (e.g. a mobile money wallet) resolves to
    /// a real identity before a payout/collection is attempted against
    /// it — exposed here (not on IPaymentGateway, which is
    /// provider-agnostic and doesn't have a KYC step) for callers that
    /// specifically want Eganow's name-enquiry check.
    /// </summary>
    public async Task<(bool Success, string? AccountName, string? Error)> VerifyBeneficiaryAsync(
        string paypartnerCode, string mobileNumber, string countryCode, CancellationToken ct)
    {
        var bearer = await GetBearerTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/vas/kyc");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        request.Headers.Add("x-Auth", _config.XAuth);
        request.Content = JsonContent.Create(new
        {
            paypartnerCode,
            accountNoOrCardNoOrMSISDN = mobileNumber,
            languageId = "en",
            countryCode
        });

        try
        {
            var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

            if (!response.IsSuccessStatusCode)
                return (false, null, $"Eganow KYC lookup failed ({(int)response.StatusCode}).");

            var accountName = body.TryGetProperty("accountName", out var nameProp) ? nameProp.GetString() : null;
            return (true, accountName, null);
        }
        catch (HttpRequestException ex)
        {
            return (false, null, ex.Message);
        }
    }

    public async Task<PaymentIntentResult> CreatePaymentIntentAsync(decimal amount, string currency, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        try
        {
            var bearer = await GetBearerTokenAsync(ct);

            // ASSUMED endpoint/shape — see class doc comment. The
            // reference field is how tenant/order gets tied back to
            // this payment on the webhook side, mirroring the role
            // Stripe's PaymentIntent metadata plays in
            // StripePaymentGateway — Eganow's docs don't confirm a
            // reference field is honored this way.
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/vas/collections");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("x-Auth", _config.XAuth);
            request.Content = JsonContent.Create(new
            {
                amount,
                currency,
                reference = $"{tenantId}:{orderId}",
                callbackUrl = _config.WebhookUrl
            });

            var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

            if (!response.IsSuccessStatusCode)
                return new PaymentIntentResult(false, $"Eganow collection request failed ({(int)response.StatusCode}).", null, null);

            var transactionId = body.TryGetProperty("transactionId", out var idProp) ? idProp.GetString() : null;
            var redirectHtml = body.TryGetProperty("redirectHtml", out var htmlProp) ? htmlProp.GetString() : null;
            return new PaymentIntentResult(true, null, transactionId, redirectHtml);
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
            var bearer = await GetBearerTokenAsync(ct);

            // ASSUMED endpoint — see class doc comment.
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/vas/collections/{providerPaymentIntentId}/refund");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("x-Auth", _config.XAuth);
            if (amount is not null)
                request.Content = JsonContent.Create(new { amount = amount.Value });

            var response = await _http.SendAsync(request, ct);
            return response.IsSuccessStatusCode
                ? new RefundResult(true, null)
                : new RefundResult(false, $"Eganow refund failed ({(int)response.StatusCode}).");
        }
        catch (HttpRequestException ex)
        {
            return new RefundResult(false, ex.Message);
        }
    }

    /// <summary>
    /// No HMAC/signature scheme is documented for Eganow callbacks in
    /// the supplied docs (unlike Stripe's EventUtility.ConstructEvent).
    /// The only shared secret Eganow's docs give us per tenant is
    /// x-Auth, so — pending confirmation from Eganow's real webhook
    /// doc section — this treats the callback's x-Auth header as a
    /// shared-secret check: it must match the tenant's configured
    /// x-Auth exactly, constant-time compared. This is weaker than a
    /// per-payload HMAC (it doesn't bind the signature to the specific
    /// payload) and should be upgraded the moment Eganow's actual
    /// webhook signing scheme is available.
    /// </summary>
    public PaymentWebhookEvent? VerifyAndParseWebhook(string payload, string signatureHeader)
    {
        if (string.IsNullOrEmpty(signatureHeader) || string.IsNullOrEmpty(_config.XAuth))
            return null;
        if (!CryptographicOperations_FixedTimeEquals(signatureHeader, _config.XAuth))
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

        if (!root.TryGetProperty("transactionId", out var txnProp))
            return null;
        var transactionId = txnProp.GetString();
        if (string.IsNullOrEmpty(transactionId))
            return null;

        if (!root.TryGetProperty("reference", out var refProp))
            return null;
        var parts = (refProp.GetString() ?? string.Empty).Split(':');
        if (parts.Length != 2 || !Guid.TryParse(parts[0], out var tenantId) || !Guid.TryParse(parts[1], out var orderId))
            return null;

        var status = root.TryGetProperty("status", out var statusProp) ? statusProp.GetString() : null;
        var type = status switch
        {
            "SUCCESSFUL" => WebhookEventType.PaymentSucceeded,
            "FAILED" or "EXPIRED" or "CANCELLED" => WebhookEventType.PaymentFailed,
            _ => WebhookEventType.Unknown
        };

        var failureReason = type == WebhookEventType.PaymentFailed
            ? (root.TryGetProperty("failureReason", out var reasonProp) ? reasonProp.GetString() : status)
            : null;

        return new PaymentWebhookEvent(type, transactionId, tenantId, orderId, failureReason);
    }

    private static bool CryptographicOperations_FixedTimeEquals(string a, string b)
    {
        var ba = System.Text.Encoding.UTF8.GetBytes(a);
        var bb = System.Text.Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    /// <summary>
    /// "API username + API password = bearer token" per the supplied
    /// integration notes. Tokens expire every 50 minutes — see the
    /// TokenCache field and TokenCacheTtl. We cache for 40 minutes
    /// to avoid a login round-trip on every API call, especially
    /// important when the PaymentStatusPoller is checking many
    /// transactions in rapid succession.
    /// </summary>
    private async Task<string> GetBearerTokenAsync(CancellationToken ct)
    {
        var cacheKey = _config.TenantId.ToString();

        // Return cached token if still valid
        if (TokenCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
            return cached.Token;

        // Fetch fresh token
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/auth/login");
        var basic = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{_config.ApiUsername}:{_config.ApiPassword}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);

        var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

        var token = body.TryGetProperty("token", out var tokenProp) && tokenProp.GetString() is { } t
            ? t
            : throw new InvalidOperationException("Eganow login response did not contain a token.");

        // Cache with 40-minute TTL
        TokenCache[cacheKey] = (token, DateTimeOffset.UtcNow + TokenCacheTtl);
        return token;
    }

    /// <summary>
    /// Queries Eganow for the current transaction status. Uses the
    /// assumed status check endpoint (ASSUMED — same caveat as the
    /// collection endpoint). Maps Eganow's status vocabulary
    /// (SUCCESSFUL, FAILED, PENDING, AUTHENTICATION_IN_PROGRESS,
    /// EXPIRED, CANCELLED) to the normalized PaymentCheckStatus.
    /// </summary>
    public async Task<PaymentStatusCheckResult?> CheckTransactionStatusAsync(string providerPaymentIntentId, CancellationToken ct)
    {
        try
        {
            var bearer = await GetBearerTokenAsync(ct);

            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{BaseUrl}/api/vas/collections/{providerPaymentIntentId}/status");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("x-Auth", _config.XAuth);

            var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var status = body.TryGetProperty("status", out var s) ? s.GetString() : null;

            return status?.ToUpperInvariant() switch
            {
                "SUCCESSFUL" => PaymentStatusCheckResult.Succeeded(),
                "FAILED" or "EXPIRED" or "CANCELLED" =>
                    PaymentStatusCheckResult.Failed(body.TryGetProperty("failureReason", out var r) ? r.GetString() ?? status ?? "Payment failed" : status ?? "Payment failed"),
                "PENDING" or "AUTHENTICATION_IN_PROGRESS" => PaymentStatusCheckResult.Pending(),
                _ => null // Unknown status — let the caller decide
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Queries Eganow for the tenant's account balances. Eganow uses
    /// two accounts: Collection (credits) and Payout (debits). Uses
    /// the ASSUMED endpoint GET /api/account/balances — verify against
    /// Eganow's actual API docs before relying on this.
    /// </summary>
    public async Task<AccountBalances?> GetAccountBalancesAsync(CancellationToken ct)
    {
        try
        {
            var bearer = await GetBearerTokenAsync(ct);

            using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/api/account/balances");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("x-Auth", _config.XAuth);

            var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

            // Expected response shape:
            // { "collection": { "accountId": "...", "balance": 1000.00, "currency": "GHS" },
            //   "payout": { "accountId": "...", "balance": 500.00, "currency": "GHS" } }
            var collection = body.TryGetProperty("collection", out var c) ? c : default;
            var payout = body.TryGetProperty("payout", out var p) ? p : default;

            return new AccountBalances(
                CollectionAccountId: collection.ValueKind == JsonValueKind.Object && collection.TryGetProperty("accountId", out var caId) ? caId.GetString() : null,
                CollectionBalance: collection.ValueKind == JsonValueKind.Object && collection.TryGetProperty("balance", out var cBal) ? cBal.GetDecimal() : 0,
                CollectionCurrency: collection.ValueKind == JsonValueKind.Object && collection.TryGetProperty("currency", out var cCur) ? cCur.GetString() ?? "GHS" : "GHS",
                PayoutAccountId: payout.ValueKind == JsonValueKind.Object && payout.TryGetProperty("accountId", out var paId) ? paId.GetString() : null,
                PayoutBalance: payout.ValueKind == JsonValueKind.Object && payout.TryGetProperty("balance", out var pBal) ? pBal.GetDecimal() : 0,
                PayoutCurrency: payout.ValueKind == JsonValueKind.Object && payout.TryGetProperty("currency", out var pCur) ? pCur.GetString() ?? "GHS" : "GHS"
            );
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Transfers funds internally from Collection to Payout account.
    /// Required before payouts/refunds can succeed. Uses the ASSUMED
    /// endpoint POST /api/account/transfer — verify against Eganow's
    /// actual API docs before relying on this.
    /// </summary>
    public async Task<InternalTransferResult> InternalTransferAsync(decimal amount, string fromAccountType, string toAccountType, CancellationToken ct)
    {
        try
        {
            var bearer = await GetBearerTokenAsync(ct);

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/account/transfer");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("x-Auth", _config.XAuth);

            var payload = new
            {
                fromAccount = fromAccountType.ToLowerInvariant(),
                toAccount = toAccountType.ToLowerInvariant(),
                amount,
                currency = "GHS"
            };
            request.Content = JsonContent.Create(payload);

            var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                return InternalTransferResult.Failed($"Transfer failed: {response.StatusCode} — {errorBody}");
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var reference = body.TryGetProperty("reference", out var r) ? r.GetString() : null;

            return InternalTransferResult.Succeeded(reference);
        }
        catch (Exception ex)
        {
            return InternalTransferResult.Failed($"Transfer failed: {ex.Message}");
        }
    }
}
