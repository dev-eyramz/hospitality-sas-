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
    private const string StatusCheckBaseUrl = "https://api-txnstatus.hubtel.com";
    private const string SendMoneyBaseUrl = "https://smp.hubtel.com";
    private const string PayoutStatusBaseUrl = "https://smrsc.hubtel.com";
    private const string BalanceTransferBaseUrl = "https://trnf.hubtel.com";
    private static readonly PaymentPartner[] MobileMoneyPartners =
    [
        new("mtn-gh", "momo", "MTN"),
        new("vodafone-gh", "momo", "Telecel"),
        new("tigo-gh", "momo", "AirtelTigo")
    ];
    private static readonly string[] GhanaBankCodes =
    [
        "300302", "300303", "300304", "300305", "300306", "300307", "300309", "300310",
        "300311", "300312", "300313", "300316", "300317", "300318", "300319", "300320",
        "300322", "300323", "300324", "300325", "300329", "300331", "300334", "300362"
    ];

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

    public async Task<PaymentIntentResult> CreatePaymentIntentAsync(
        decimal amount, string currency, Guid tenantId, Guid orderId,
        PaymentCollectionDetails? details, CancellationToken ct)
    {
        if (details is null)
            return await CreatePaymentIntentAsync(amount, currency, tenantId, orderId, ct);
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            return new(false, "Payment amount must be positive and no more than two decimal places.", null, null);
        if (string.IsNullOrWhiteSpace(_config.WebhookUrl))
            return new(false, "Hubtel collection callback URL is not configured.", null, null);
        if (!string.Equals(currency, "GHS", StringComparison.OrdinalIgnoreCase))
            return new(false, "Hubtel collections currently require GHS.", null, null);

        var channel = MobileMoneyPartners.FirstOrDefault(item =>
            string.Equals(item.Code, details.PartnerCode, StringComparison.OrdinalIgnoreCase));
        var msisdn = NormalizeGhanaMobileNumber(details.AccountNumber);
        if (channel is null || msisdn is null)
            return new(false, "Select a supported Hubtel mobile-money network and enter a valid Ghanaian number.", null, null);

        try
        {
            var clientReference = !string.IsNullOrWhiteSpace(details.TransactionId)
                && details.TransactionId.Length <= 36
                ? details.TransactionId
                : Guid.NewGuid().ToString("N");
            using var request = CreateAuthorizedRequest(HttpMethod.Post,
                $"{ReceiveMoneyBaseUrl}/merchantaccount/merchants/{Uri.EscapeDataString(_config.XAuth!)}/receive/mobilemoney");
            request.Content = JsonContent.Create(new
            {
                CustomerName = details.AccountName ?? "",
                CustomerMsisdn = msisdn,
                CustomerEmail = details.Email ?? "",
                Channel = channel.Code,
                Amount = amount,
                PrimaryCallbackUrl = _config.WebhookUrl,
                Description = details.Narration ?? $"Payment for order {orderId}",
                ClientReference = clientReference
            });

            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var responseCode = GetString(body, "ResponseCode", "responseCode");
            if (!response.IsSuccessStatusCode)
                return new(false, $"Hubtel Receive Money request failed ({(int)response.StatusCode}).", null, null);
            if (responseCode is "0000" or "0001")
                return new(true, null, clientReference, null, responseCode == "0000" ? "successful" : "pending");
            return new(false, $"Hubtel returned unexpected ResponseCode: {responseCode}", null, null);
        }
        catch (HttpRequestException ex)
        {
            return new(false, ex.Message, null, null);
        }
        catch (JsonException)
        {
            return new(false, "Hubtel returned an invalid Receive Money response.", null, null);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new(false, $"Hubtel Receive Money request timed out: {ex.Message}", null, null);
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

    public Task<IReadOnlyList<PaymentPartner>> GetPartnersAsync(string countryCode, bool forPayout, CancellationToken ct)
    {
        if (!string.Equals(countryCode, "GH0233", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult<IReadOnlyList<PaymentPartner>>([]);

        IReadOnlyList<PaymentPartner> partners = forPayout
            ? MobileMoneyPartners.Concat(GhanaBankCodes.Select(code => new PaymentPartner(code, "bank", $"Bank code {code}"))).ToList()
            : MobileMoneyPartners;
        return Task.FromResult(partners);
    }

    public async Task<GatewayPayoutResult> InitiatePayoutAsync(GatewayPayoutRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount)
            return new(false, "failed", "Payout amount must be positive and no more than two decimal places.", null);
        if (string.IsNullOrWhiteSpace(_config.PayoutXAuth))
            return new(false, "failed", "Hubtel disbursement account number is not configured.", null);
        if (string.IsNullOrWhiteSpace(request.Callback))
            return new(false, "failed", "Hubtel payout callback URL is not configured.", null);
        if (!string.Equals(request.Currency, "GHS", StringComparison.OrdinalIgnoreCase))
            return new(false, "failed", "Hubtel payouts currently require GHS.", null);

        var partner = (await GetPartnersAsync("GH0233", true, ct)).FirstOrDefault(item =>
            string.Equals(item.Code, request.PartnerCode, StringComparison.OrdinalIgnoreCase));
        if (partner is null || !string.Equals(partner.AccountType, request.AccountType, StringComparison.OrdinalIgnoreCase))
            return new(false, "failed", "Selected Hubtel payout destination does not match the account type.", null);
        if (request.TransactionId.Length > 36
            || request.TransactionId.Any(character => !char.IsAsciiLetterOrDigit(character)))
            return new(false, "failed", "Hubtel payout reference must be alphanumeric and no more than 36 characters.", null);
        var recipientMsisdn = partner.AccountType == "momo"
            ? NormalizeGhanaMobileNumber(request.AccountNumber)
            : null;
        if (partner.AccountType == "momo" && recipientMsisdn is null)
            return new(false, "failed", "Enter a valid Ghanaian mobile-money number.", null);

        var endpoint = partner.AccountType == "momo"
            ? $"{SendMoneyBaseUrl}/api/merchants/{Uri.EscapeDataString(_config.PayoutXAuth)}/send/mobilemoney"
            : $"{SendMoneyBaseUrl}/api/merchants/{Uri.EscapeDataString(_config.PayoutXAuth)}/send/bank/gh/{Uri.EscapeDataString(partner.Code)}";
        object payload = partner.AccountType == "momo"
            ? new
            {
                RecipientName = request.AccountName,
                RecipientMsisdn = recipientMsisdn,
                Channel = partner.Code,
                Amount = request.Amount,
                PrimaryCallbackURL = request.Callback,
                Description = request.Narration ?? "Third-party payout",
                ClientReference = request.TransactionId
            }
            : new
            {
                Amount = request.Amount,
                BankName = partner.Name,
                BankBranch = "",
                BankBranchCode = "",
                BankAccountNumber = request.AccountNumber,
                BankAccountName = request.AccountName,
                ClientReference = request.TransactionId,
                PrimaryCallbackUrl = request.Callback,
                Description = request.Narration ?? "Third-party payout",
                RecipientPhoneNumber = ""
            };

        try
        {
            using var message = CreateAuthorizedRequest(HttpMethod.Post, endpoint);
            message.Content = JsonContent.Create(payload);
            using var response = await _http.SendAsync(message, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (!response.IsSuccessStatusCode)
                return new(false, "failed", $"Hubtel payout request failed ({(int)response.StatusCode}).", null);

            var responseCode = GetString(body, "ResponseCode");
            var data = GetObject(body, "Data");
            var providerReference = GetString(data, "TransactionId", "ExternalTransactionId");
            return responseCode switch
            {
                "0000" => new(true, "successful", null, providerReference),
                "0001" => new(true, "pending", null, providerReference),
                _ => new(false, "failed", GetString(data, "Description") ?? GetString(body, "Message")
                    ?? $"Hubtel rejected the payout with response code {responseCode ?? "unknown"}.", providerReference)
            };
        }
        catch (HttpRequestException ex)
        {
            return new(false, "failed", $"Hubtel payout request failed: {ex.Message}", null);
        }
        catch (JsonException)
        {
            return new(false, "failed", "Hubtel returned an invalid payout response.", null);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new(false, "failed", $"Hubtel payout request timed out: {ex.Message}", null);
        }
    }

    public async Task<PaymentStatusCheckResult?> CheckPayoutStatusAsync(string transactionId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_config.PayoutXAuth))
            return null;
        try
        {
            var uri = $"{PayoutStatusBaseUrl}/api/merchants/{Uri.EscapeDataString(_config.PayoutXAuth)}" +
                $"/transactions/status?clientReference={Uri.EscapeDataString(transactionId)}";
            using var request = CreateAuthorizedRequest(HttpMethod.Get, uri);
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return null;
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var data = GetObject(body, "Data");
            var status = GetString(data, "transactionStatus", "TransactionStatus", "Status")?.ToLowerInvariant();
            return status switch
            {
                "success" or "successful" => PaymentStatusCheckResult.Succeeded(),
                "failed" or "failure" or "expired" or "cancelled" =>
                    PaymentStatusCheckResult.Failed(GetString(data, "Description") ?? "Hubtel payout failed."),
                "pending" or "processing" => PaymentStatusCheckResult.Pending(),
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
        if (string.IsNullOrWhiteSpace(_config.XAuth) || string.IsNullOrWhiteSpace(_config.PayoutXAuth))
            return null;
        try
        {
            var collectionBalance = await GetBalanceAsync(
                $"{BalanceTransferBaseUrl}/api/inter-transfers/{Uri.EscapeDataString(_config.XAuth)}", ct);
            var payoutBalance = await GetBalanceAsync(
                $"{BalanceTransferBaseUrl}/api/inter-transfers/prepaid/{Uri.EscapeDataString(_config.PayoutXAuth)}", ct);
            if (collectionBalance is null || payoutBalance is null)
                return null;
            return new AccountBalances(
                _config.XAuth, collectionBalance.Value, "GHS",
                _config.PayoutXAuth, payoutBalance.Value, "GHS",
                collectionBalance, payoutBalance);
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

    public async Task<InternalTransferResult> InternalTransferAsync(
        decimal amount, string fromAccountType, string toAccountType, CancellationToken ct)
    {
        if (amount <= 0 || !string.Equals(fromAccountType, "collection", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(toAccountType, "payout", StringComparison.OrdinalIgnoreCase))
            return InternalTransferResult.Failed("Hubtel transfers must move a positive amount from collection to disbursement.");
        if (string.IsNullOrWhiteSpace(_config.XAuth) || string.IsNullOrWhiteSpace(_config.PayoutXAuth)
            || string.IsNullOrWhiteSpace(_config.WebhookUrl))
            return InternalTransferResult.Failed("Hubtel collection/disbursement accounts and callback URL are required for transfers.");

        try
        {
            using var request = CreateAuthorizedRequest(HttpMethod.Post,
                $"{BalanceTransferBaseUrl}/api/inter-transfers/{Uri.EscapeDataString(_config.XAuth)}");
            request.Content = JsonContent.Create(new
            {
                Description = "Collection to disbursement account transfer",
                Amount = amount,
                ClientReference = Guid.NewGuid().ToString("N"),
                DestinationAccountNumber = _config.PayoutXAuth,
                PrimaryCallbackUrl = _config.WebhookUrl
            });
            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var responseCode = GetString(body, "responseCode", "ResponseCode");
            if (!response.IsSuccessStatusCode || responseCode is not ("0000" or "0001"))
                return InternalTransferResult.Failed(GetString(body, "message", "Message")
                    ?? $"Hubtel internal transfer failed ({(int)response.StatusCode}).");
            return InternalTransferResult.Succeeded(GetString(GetObject(body, "data", "Data"), "clientReference", "ClientReference"));
        }
        catch (HttpRequestException ex)
        {
            return InternalTransferResult.Failed($"Hubtel internal transfer failed: {ex.Message}");
        }
        catch (JsonException)
        {
            return InternalTransferResult.Failed("Hubtel returned an invalid internal-transfer response.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return InternalTransferResult.Failed($"Hubtel internal transfer timed out: {ex.Message}");
        }
    }

    public bool SupportsInternalTransfers => true;

    private HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string uri)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{_config.ApiUsername}:{_config.ApiPassword}")));
        return request;
    }

    private async Task<decimal?> GetBalanceAsync(string uri, CancellationToken ct)
    {
        using var request = CreateAuthorizedRequest(HttpMethod.Get, uri);
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            return null;
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!string.Equals(GetString(body, "responseCode", "ResponseCode"), "0000", StringComparison.OrdinalIgnoreCase))
            return null;
        return GetDecimal(GetObject(body, "data", "Data"), "amount", "Amount");
    }

    private static string? NormalizeGhanaMobileNumber(string value)
    {
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (digits.StartsWith("0", StringComparison.Ordinal) && digits.Length == 10)
            digits = $"233{digits[1..]}";
        else if (digits.StartsWith("233", StringComparison.Ordinal) && digits.Length == 12)
            return digits;
        return digits.Length == 12 && digits.StartsWith("233", StringComparison.Ordinal) ? digits : null;
    }

    private static JsonElement GetObject(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.Object)
                return value;
        }
        return default;
    }

    private static string? GetString(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty(name, out var value))
            {
                if (value.ValueKind == JsonValueKind.String)
                    return value.GetString();
                if (value.ValueKind == JsonValueKind.Number)
                    return value.ToString();
            }
        }
        return null;
    }

    private static decimal? GetDecimal(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty(name, out var value))
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
                    return number;
                if (value.ValueKind == JsonValueKind.String
                    && decimal.TryParse(value.GetString(), System.Globalization.NumberStyles.Number,
                        System.Globalization.CultureInfo.InvariantCulture, out number))
                    return number;
            }
        }
        return null;
    }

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

        var data = GetObject(root, "Data", "data");
        if (data.ValueKind != JsonValueKind.Object)
            data = root;
        var clientReference = GetString(data, "ClientReference", "clientReference")
            ?? GetString(root, "ClientReference", "clientReference");
        if (string.IsNullOrWhiteSpace(clientReference))
            return null;
        var parts = clientReference.Split(':');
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
        var transactionId = hasPaymentContext
            ? GetString(data, "InvoiceNumber", "Reference") ?? GetString(root, "InvoiceNumber", "Reference") ?? clientReference
            : clientReference;

        // Status mapping
        var responseCode = GetString(data, "ResponseCode", "responseCode")
            ?? GetString(root, "ResponseCode", "responseCode");
        var status = GetString(data, "Status", "status", "transactionStatus")
            ?? GetString(root, "Status", "status");

        var type = (responseCode, status) switch
        {
            ("0000", _) or (_, "Success") or (_, "successful") => WebhookEventType.PaymentSucceeded,
            ("2001", _) or (_, "Failed") or (_, "Failure") => WebhookEventType.PaymentFailed,
            _ => WebhookEventType.Unknown
        };

        var failureReason = type == WebhookEventType.PaymentFailed
            ? GetString(data, "ResponseMsg", "Description") ?? GetString(root, "ResponseMsg", "Description") ?? status
            : null;

        return new PaymentWebhookEvent(type, transactionId, tenantId, orderId, failureReason, status ?? responseCode);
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
            var accountNumber = Uri.EscapeDataString(_config.XAuth!);
            using var request = CreateAuthorizedRequest(HttpMethod.Get,
                $"{StatusCheckBaseUrl}/transactions/{accountNumber}/status?clientReference={Uri.EscapeDataString(clientReference)}");

            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

            if (!response.IsSuccessStatusCode)
                return (false, null, null, $"Hubtel status check failed ({(int)response.StatusCode}).");

            var statusCode = GetString(body, "ResponseCode", "responseCode");
            var data = GetObject(body, "Data", "data");
            var statusMsg = GetString(data, "transactionStatus", "Status", "status");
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

        return status?.ToLowerInvariant() switch
        {
            "success" or "successful" => PaymentStatusCheckResult.Succeeded(),
            "pending" or "processing" => PaymentStatusCheckResult.Pending(),
            "failed" or "failure" => PaymentStatusCheckResult.Failed(status ?? error ?? "Transaction failed"),
            _ => responseCode switch
            {
                "0000" => PaymentStatusCheckResult.Succeeded(),
                "0001" => PaymentStatusCheckResult.Pending(),
                "2001" => PaymentStatusCheckResult.Failed(status ?? error ?? "Transaction failed"),
                _ => null
            }
        };
    }
}
