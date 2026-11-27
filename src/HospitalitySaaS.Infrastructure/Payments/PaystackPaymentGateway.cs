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
            return new PaymentIntentResult(true, null, reference, authorizationUrl, "pending");
        }
        catch (HttpRequestException ex)
        {
            return new PaymentIntentResult(false, ex.Message, null, null);
        }
    }

    public async Task<PaymentIntentResult> CreatePaymentIntentAsync(
        decimal amount, string currency, Guid tenantId, Guid orderId,
        PaymentCollectionDetails? details, CancellationToken ct)
    {
        if (details is null)
            return await CreatePaymentIntentAsync(amount, currency, tenantId, orderId, ct);
        var channel = string.Equals(details.Channel, "card", StringComparison.OrdinalIgnoreCase)
            ? "card"
            : "mobile_money";
        if (!string.Equals(currency, "GHS", StringComparison.OrdinalIgnoreCase))
            return new(false, $"Paystack {channel} checkout currently requires GHS.", null, null);
        if (string.IsNullOrWhiteSpace(details.Email))
            return new(false, $"An email address is required for Paystack {channel} checkout.", null, null);
        if (channel == "mobile_money"
            && (string.IsNullOrWhiteSpace(details.AccountNumber) || string.IsNullOrWhiteSpace(details.PartnerCode)))
            return new(false, "Select a mobile-money partner and enter the payer's phone number.", null, null);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/transaction/initialize");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secretKey);
            var callbackUrl = details.CallbackUrl ?? _callbackUrl;
            object payload = channel == "card"
                ? new
                {
                    amount = (long)Math.Round(amount * 100, MidpointRounding.AwayFromZero),
                    currency = currency.ToUpperInvariant(),
                    email = details.Email,
                    reference = string.IsNullOrWhiteSpace(details.TransactionId)
                        ? $"{tenantId:N}:{orderId:N}:{Guid.NewGuid():N}"
                        : details.TransactionId,
                    callback_url = callbackUrl,
                    channels = new[] { "card" },
                    metadata = new { tenant_id = tenantId, order_id = orderId }
                }
                : new
                {
                    amount = (long)Math.Round(amount * 100, MidpointRounding.AwayFromZero),
                    currency = currency.ToUpperInvariant(),
                    email = details.Email,
                    reference = string.IsNullOrWhiteSpace(details.TransactionId)
                        ? $"{tenantId:N}:{orderId:N}:{Guid.NewGuid():N}"
                        : details.TransactionId,
                    callback_url = callbackUrl,
                    channels = new[] { "mobile_money" },
                    mobile_money = new
                    {
                        phone = details.AccountNumber,
                        provider = details.PartnerCode
                    },
                    metadata = new { tenant_id = tenantId, order_id = orderId }
                };
            request.Content = JsonContent.Create(payload);

            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (!response.IsSuccessStatusCode || !GetBoolean(body, "status"))
                return new(false, GetString(body, "message") ?? $"Paystack initialize failed ({(int)response.StatusCode}).", null, null);
            var data = GetObject(body, "data");
            var authorizationUrl = GetString(data, "authorization_url");
            if ((authorizationUrl is not null && !IsTrustedCheckoutUrl(authorizationUrl))
                || (channel == "card" && authorizationUrl is null))
                return new(false, "Paystack did not return a valid hosted checkout URL.", null, null);
            return new(true, null, GetString(data, "reference"), authorizationUrl, "pending");
        }
        catch (HttpRequestException ex)
        {
            return new(false, ex.Message, null, null);
        }
        catch (JsonException)
        {
            return new(false, "Paystack returned an invalid transaction initialization response.", null, null);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new(false, $"Paystack transaction initialization timed out: {ex.Message}", null, null);
        }
    }

    public async Task<IReadOnlyList<PaymentPartner>> GetPartnersAsync(string countryCode, bool forPayout, CancellationToken ct)
    {
        if (!string.Equals(countryCode, "GH0233", StringComparison.OrdinalIgnoreCase))
            return [];

        var partners = new List<PaymentPartner>();
        await AddPartnersAsync(partners, "ghipss", "bank", ct);
        await AddPartnersAsync(partners, "mobile_money", "momo", ct);
        return partners;
    }

    private async Task AddPartnersAsync(List<PaymentPartner> partners, string type, string accountType, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{BaseUrl}/bank?currency=GHS&type={Uri.EscapeDataString(type)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secretKey);
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Paystack bank directory request failed ({(int)response.StatusCode}).");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var data = GetArray(body, "data");
        if (data.ValueKind != JsonValueKind.Array)
            return;
        foreach (var item in data.EnumerateArray())
        {
            var code = GetString(item, "code");
            if (!string.IsNullOrWhiteSpace(code))
                partners.Add(new PaymentPartner(code, accountType, GetString(item, "name")));
        }
    }

    public async Task<GatewayPayoutResult> InitiatePayoutAsync(GatewayPayoutRequest payout, CancellationToken ct)
    {
        if (payout.Amount <= 0 || decimal.Round(payout.Amount, 2) != payout.Amount)
            return new(false, "failed", "Payout amount must be positive and no more than two decimal places.", null);
        if (!string.Equals(payout.Currency, "GHS", StringComparison.OrdinalIgnoreCase))
            return new(false, "failed", "Paystack transfers currently require GHS.", null);
        if (string.IsNullOrWhiteSpace(payout.TransactionId) || string.IsNullOrWhiteSpace(payout.AccountNumber))
            return new(false, "failed", "A payout reference and beneficiary account are required.", null);
        var recipientType = payout.AccountType.ToLowerInvariant() switch
        {
            "bank" => "ghipss",
            "momo" => "mobile_money",
            _ => null
        };
        if (recipientType is null)
            return new(false, "failed", "Paystack payouts support bank and mobile-money beneficiaries.", null);

        var transferSubmitted = false;
        try
        {
            using var recipientRequest = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/transferrecipient");
            recipientRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secretKey);
            recipientRequest.Content = JsonContent.Create(new
            {
                type = recipientType,
                name = payout.AccountName,
                account_number = payout.AccountNumber,
                bank_code = payout.PartnerCode,
                currency = payout.Currency.ToUpperInvariant()
            });
            using var recipientResponse = await _http.SendAsync(recipientRequest, ct);
            var recipientBody = await recipientResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (!recipientResponse.IsSuccessStatusCode || !GetBoolean(recipientBody, "status"))
                return new(false, "failed", GetString(recipientBody, "message")
                    ?? $"Paystack recipient creation failed ({(int)recipientResponse.StatusCode}).", null);

            var recipientCode = GetString(GetObject(recipientBody, "data"), "recipient_code");
            if (string.IsNullOrWhiteSpace(recipientCode))
                return new(false, "failed", "Paystack did not return a transfer recipient code.", null);

            using var transferRequest = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/transfer");
            transferRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secretKey);
            transferRequest.Content = JsonContent.Create(new
            {
                source = "balance",
                amount = (long)Math.Round(payout.Amount * 100, MidpointRounding.AwayFromZero),
                recipient = recipientCode,
                reference = payout.TransactionId,
                reason = payout.Narration
            });
            transferSubmitted = true;
            using var transferResponse = await _http.SendAsync(transferRequest, ct);
            var transferBody = await transferResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (!transferResponse.IsSuccessStatusCode || !GetBoolean(transferBody, "status"))
                return new(false, "failed", GetString(transferBody, "message")
                    ?? $"Paystack transfer failed ({(int)transferResponse.StatusCode}).", payout.TransactionId);

            var transferData = GetObject(transferBody, "data");
            var status = GetString(transferData, "status")?.ToLowerInvariant();
            return status switch
            {
                "success" or "successful" => new(true, "successful", null, GetString(transferData, "reference") ?? payout.TransactionId),
                "failed" or "reversed" => new(false, "failed", GetString(transferData, "reason") ?? "Paystack transfer failed.", GetString(transferData, "reference") ?? payout.TransactionId),
                _ => new(true, "pending", null, GetString(transferData, "reference") ?? payout.TransactionId)
            };
        }
        catch (HttpRequestException ex)
        {
            return new(transferSubmitted, transferSubmitted ? "pending" : "failed",
                $"Paystack transfer request failed: {ex.Message}", payout.TransactionId);
        }
        catch (JsonException)
        {
            return new(false, "failed", "Paystack returned an invalid transfer response.", payout.TransactionId);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new(transferSubmitted, transferSubmitted ? "pending" : "failed",
                $"Paystack transfer status is being confirmed: {ex.Message}", payout.TransactionId);
        }
    }

    public async Task<PaymentStatusCheckResult?> CheckPayoutStatusAsync(string transactionId, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{BaseUrl}/transfer/verify/{Uri.EscapeDataString(transactionId)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secretKey);
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return null;
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var data = GetObject(body, "data");
            return GetString(data, "status")?.ToLowerInvariant() switch
            {
                "success" or "successful" => PaymentStatusCheckResult.Succeeded(),
                "failed" or "reversed" => PaymentStatusCheckResult.Failed(GetString(data, "reason") ?? "Paystack transfer failed."),
                "pending" or "otp" or "queued" or "processing" => PaymentStatusCheckResult.Pending(),
                _ => null
            };
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<AccountBalances?> GetAccountBalancesAsync(CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/balance?currency=GHS");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secretKey);
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return null;
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var entries = GetArray(body, "data");
            if (entries.ValueKind != JsonValueKind.Array)
                return null;
            var balanceInKobo = entries.EnumerateArray()
                .FirstOrDefault(item => string.Equals(GetString(item, "currency"), "GHS", StringComparison.OrdinalIgnoreCase));
            var balance = GetDecimal(balanceInKobo, "balance");
            if (balance is null)
                return null;
            var amount = balance.Value / 100m;
            return new AccountBalances("paystack-balance", amount, "GHS", "paystack-balance", amount, "GHS", amount, amount);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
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
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;

        var reference = GetString(data, "reference") ?? GetString(data, "transfer_code");
        if (string.IsNullOrWhiteSpace(reference))
            return null;
        var parts = (reference ?? string.Empty).Split(':');
        var tenantId = Guid.Empty;
        var orderId = Guid.Empty;
        var hasPaymentContext = parts.Length >= 2
            && Guid.TryParse(parts[0], out tenantId)
            && Guid.TryParse(parts[1], out orderId);
        if (!hasPaymentContext)
        {
            tenantId = Guid.Empty;
            orderId = Guid.Empty;
        }

        var type = eventName switch
        {
            "charge.success" or "transfer.success" => WebhookEventType.PaymentSucceeded,
            "charge.failed" or "transfer.failed" or "transfer.reversed" => WebhookEventType.PaymentFailed,
            _ => WebhookEventType.Unknown
        };

        var failureReason = type == WebhookEventType.PaymentFailed
            ? GetString(data, "gateway_response") ?? GetString(data, "reason")
            : null;

        return new PaymentWebhookEvent(type, reference!, tenantId, orderId, failureReason, GetString(data, "status"));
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
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static JsonElement GetObject(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Object
            ? value
            : default;
    }

    private static JsonElement GetArray(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Array
            ? value
            : default;
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static bool IsTrustedCheckoutUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Port == 443
        && string.Equals(uri.Host, "checkout.paystack.com", StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(uri.UserInfo);

    private static decimal? GetDecimal(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
            return number;
        if (value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out number))
            return number;
        return null;
    }

    private static bool GetBoolean(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.True;
}
