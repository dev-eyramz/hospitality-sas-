using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Payments;

public sealed class EganowPaymentGateway : IPaymentGateway
{
    private static readonly ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAt)> TokenCache = new();
    private static readonly TimeSpan TokenCacheTtl = TimeSpan.FromMinutes(50);

    private readonly PluggableGatewayConfig _config;
    private readonly HttpClient _http;
    private readonly Uri _baseUri;
    private readonly ILogger<EganowPaymentGateway>? _logger;

    private sealed record Credentials(string? Username, string? Password, string? XAuth);

    // The Eganow reference publishes Ghana partner codes as a fixed list, not a search endpoint.
    private static readonly IReadOnlyList<EganowPartner> GhanaPartners = Array.AsReadOnly(new EganowPartner[]
    {
        new("MTNGH", "MOMO", "MTN Ghana"),
        new("TCELGH", "MOMO", "Telecel Ghana"),
        new("ATGH", "MOMO", "Airtel Tigo Ghana"),
        new("CARDGATEWAY", "CARD", "Mastercard/Visa"),
        new("GCBGH", "BANK", "GCB Bank Limited"),
        new("SOCIETE", "BANK", "Societe Generale Ghana"),
        new("ARBAPEX", "BANK", "ARB Apex Bank Limited"),
        new("OMNIBSIC", "BANK", "Omnibsic Bank"),
        new("FIRSTATGH", "BANK", "First Atlantic Bank"),
        new("FBNGH", "BANK", "First Bank of Nigeria"),
        new("BANKOFAFRICA", "BANK", "Bank of Africa"),
        new("FIDELITY", "BANK", "Fidelity Bank Limited"),
        new("FNBGH", "BANK", "First National Bank"),
        new("CBG", "BANK", "Consolidated Bank Ghana"),
        new("ACCESSGH", "BANK", "Access Bank Ltd"),
        new("UNAFBKGH", "BANK", "United Bank of Africa"),
        new("GTBANKGH", "BANK", "Guaranty Trust Bank"),
        new("PBL", "BANK", "Prudential Bank Ltd"),
        new("CAL", "BANK", "Cal Bank Limited"),
        new("ECOBANKGH", "BANK", "Ecobank Ghana Limited"),
        new("ZENITHGH", "BANK", "Zenith Bank Ghana Ltd"),
        new("REPUBLIC", "BANK", "Republic Bank Limited"),
        new("UMB", "BANK", "Universal Merchant Bank"),
        new("ADB", "BANK", "Agricultural Development Bank"),
        new("NIB", "BANK", "National Investment Bank"),
        new("ABSA", "BANK", "Absa Bank Ghana Limited"),
        new("STANCHART", "BANK", "Standard Chartered Bank"),
        new("STANBICGH", "BANK", "Stanbic Bank")
    });

    public EganowPaymentGateway(
        PluggableGatewayConfig config,
        HttpClient http,
        ILogger<EganowPaymentGateway>? logger = null)
    {
        if (string.IsNullOrWhiteSpace(config.ApiUsername)
            || string.IsNullOrWhiteSpace(config.ApiPassword)
            || string.IsNullOrWhiteSpace(config.XAuth))
            throw new InvalidOperationException("Eganow API username, password, and x-Auth are required.");

        if (!Uri.TryCreate(config.ApiBaseUrl, UriKind.Absolute, out var baseUri)
            || baseUri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(baseUri.UserInfo)
            || !string.IsNullOrEmpty(baseUri.Query)
            || !string.IsNullOrEmpty(baseUri.Fragment)
            || baseUri.AbsolutePath != "/"
            || baseUri.Host.Contains("sandbox", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Eganow requires an explicitly configured production HTTPS API base URL.");

        _config = config;
        _http = http;
        _logger = logger;
        _baseUri = baseUri;
    }

    public Task<PaymentIntentResult> CreatePaymentIntentAsync(
        decimal amount, string currency, Guid tenantId, Guid orderId, CancellationToken ct) =>
        Task.FromResult(new PaymentIntentResult(false,
            "Eganow collection requires a card or mobile-money payment method and payer details.", null, null));

    public Task<PaymentIntentResult> CreatePaymentIntentAsync(
        decimal amount, string currency, Guid tenantId, Guid orderId,
        PaymentCollectionDetails? details, CancellationToken ct)
    {
        if (details is null)
            return CreatePaymentIntentAsync(amount, currency, tenantId, orderId, ct);

        return CreatePaymentIntentAsync(
            amount,
            currency,
            tenantId,
            orderId,
            new EganowCollectionDetails(
                details.PartnerCode,
                details.AccountNumber,
                details.AccountName,
                details.Narration,
                details.ExpiryDateMonth,
                details.ExpiryDateYear,
                details.Cvv,
                details.TransactionId,
                Email: details.Email),
            ct);
    }

    public async Task<PaymentIntentResult> CreatePaymentIntentAsync(
        decimal amount, string currency, Guid tenantId, Guid orderId,
        EganowCollectionDetails? details, CancellationToken ct)
    {
        if (amount <= 0)
            return new(false, "Payment amount must be greater than zero.", null, null);
        if (details is null)
            return new(false, "Select a card or mobile-money collection method.", null, null);
        if (string.IsNullOrWhiteSpace(details.TransactionId))
            return new(false, "An application-generated transaction ID is required for Eganow collections.", null, null);
        if (string.IsNullOrWhiteSpace(_config.WebhookUrl))
            return new(false, "Eganow collection callback URL is not configured.", null, null);

        var transactionId = details.TransactionId.Trim();
        var collectionRequestStarted = false;
        try
        {
            var partners = await SearchEganowPartnersAsync("GH0233", false, ct);
            var partner = partners.FirstOrDefault(item =>
                string.Equals(item.PaypartnerCode, details.PaypartnerCode, StringComparison.OrdinalIgnoreCase));
            if (partner is null || partner.TransType is not ("CARD" or "MOMO"))
                return new(false, "Eganow collections support card or mobile-money partners only.", null, null);

            var methodError = ValidateCollectionDetails(details, partner.TransType);
            if (methodError is not null)
                return new(false, methodError, null, null);

            var accountNumber = details.AccountNoOrCardNoOrMSISDN.Trim();
            if (partner.TransType == "MOMO")
            {
                var normalizedPhone = NormalizeGhanaMobileNumber(accountNumber);
                if (normalizedPhone is null)
                    return new(false,
                        "Enter a valid Ghana mobile number using 0XXXXXXXXX or +233XXXXXXXXX format.", null, null);
                accountNumber = normalizedPhone;
            }

            var accountName = details.AccountName?.Trim();
            if (partner.TransType == "MOMO" && details.PerformKycBeforeCollection)
            {
                var verifiedAccountName = await TryEnquireMobileMoneyAccountNameAsync(
                    details.PaypartnerCode.Trim().ToUpperInvariant(), accountNumber,
                    new Credentials(_config.ApiUsername, _config.ApiPassword, _config.XAuth), ct);
                if (verifiedAccountName is not null)
                    accountName = verifiedAccountName;
            }

            collectionRequestStarted = true;
            using var response = await SendAuthenticatedAsync(
                HttpMethod.Post,
                "api/transactions/collection",
                new Credentials(_config.ApiUsername, _config.ApiPassword, _config.XAuth),
                new
                {
                    paypartnerCode = details.PaypartnerCode.Trim().ToUpperInvariant(),
                    amount,
                    accountNoOrCardNoOrMSISDN = accountNumber,
                    accountName,
                    transactionId,
                    narration = details.Narration,
                    transCurrencyIso = currency.Trim().ToUpperInvariant(),
                    expiryDateMonth = details.ExpiryDateMonth,
                    expiryDateYear = details.ExpiryDateYear,
                    cvv = details.Cvv ?? string.Empty,
                    languageId = "en",
                    callback = _config.WebhookUrl
                },
                ct);

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (!response.IsSuccessStatusCode)
            {
                var error = ProviderError("Eganow collection failed", response, body);
                return (int)response.StatusCode >= 500
                    ? new(true, error, GetString(body, "transactionId") ?? transactionId, null, "pending")
                    : new(false, error, null, null);
            }
            if (GetBoolean(body, "isSuccess") == false)
                return new(false, GetString(body, "message") ?? "Eganow rejected the collection request.", null, null);

            var status = GetStatusString(body, "transactionStatus", "transactionstatus", "status")?.ToUpperInvariant();
            var providerReference = GetString(body, "transactionId") ?? transactionId;
            var redirectHtml = GetString(body, "redirectHtml");
            if (status is null)
            {
                _logger?.LogWarning(
                    "Eganow collection response for transaction {TransactionId} did not include a transaction status; awaiting confirmation.",
                    transactionId);
                return new(true, null, providerReference, redirectHtml, "pending");
            }
            if (status is "FAILED" or "EXPIRED" or "CANCELLED")
                return new(false, GetString(body, "message") ?? $"Eganow reported {status}.", null, null);
            if (status is not ("PENDING" or "SUCCESSFUL" or "AUTHENTICATION_IN_PROGRESS"))
            {
                _logger?.LogWarning(
                    "Eganow returned transaction status {ProviderStatus} for collection {TransactionId}; awaiting confirmation.",
                    status, transactionId);
                return new(true, null, providerReference, redirectHtml, "pending");
            }

            return new(true, null, providerReference, null, status.ToLowerInvariant(), redirectHtml);
        }
        catch (HttpRequestException ex)
        {
            return collectionRequestStarted
                ? new(true, $"Eganow collection status is being confirmed: {ex.Message}", transactionId, null, "pending")
                : new(false, $"Eganow collection request failed: {ex.Message}", null, null);
        }
        catch (JsonException)
        {
            return collectionRequestStarted
                ? new(true, "Eganow returned an invalid collection response; confirmation is pending.", transactionId, null, "pending")
                : new(false, "Eganow returned an invalid collection response.", null, null);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return collectionRequestStarted
                ? new(true, $"Eganow collection status is being confirmed: {ex.Message}", transactionId, null, "pending")
                : new(false, "Eganow collection request timed out before submission.", null, null);
        }
    }

    public async Task<EganowPayoutResult> InitiatePayoutAsync(EganowPayoutRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0)
            return new(false, "failed", "Payout amount must be greater than zero.", null);
        if (string.IsNullOrWhiteSpace(request.TransactionId)
            || string.IsNullOrWhiteSpace(request.AccountNoOrCardNoOrMSISDN)
            || string.IsNullOrWhiteSpace(request.AccountName)
            || string.IsNullOrWhiteSpace(request.Callback))
            return new(false, "failed", "Payout reference, beneficiary, account, and callback are required.", null);

        var credentials = SharedCredentials();
        var partners = await SearchEganowPartnersAsync("GH0233", true, ct);
        var partner = partners.FirstOrDefault(p =>
            string.Equals(p.PaypartnerCode, request.PaypartnerCode, StringComparison.OrdinalIgnoreCase));
        if (partner is null || partner.TransType is not ("BANK" or "MOMO"))
            return new(false, "failed", "Eganow payouts support bank or mobile-money partners only.", null);

        try
        {
            _ = await GetBearerTokenAsync(credentials, ct);
        }
        catch (HttpRequestException ex)
        {
            return new(false, "failed", $"Eganow payout authentication failed: {ex.Message}", null);
        }
        catch (JsonException)
        {
            return new(false, "failed", "Eganow returned an invalid payout authentication response.", null);
        }
        catch (InvalidOperationException ex)
        {
            return new(false, "failed", ex.Message, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(false, "failed", "Eganow payout authentication timed out.", null);
        }

        var accountNumber = request.AccountNoOrCardNoOrMSISDN.Trim();
        var accountName = request.AccountName.Trim();
        if (partner.TransType == "MOMO")
        {
            var normalizedPhone = NormalizeGhanaMobileNumber(accountNumber);
            if (normalizedPhone is null)
                return new(false, "failed",
                    "Enter a valid Ghana mobile number using 0XXXXXXXXX or +233XXXXXXXXX format.", null);

            accountNumber = normalizedPhone;
            var verifiedAccountName = await TryEnquireMobileMoneyAccountNameAsync(
                request.PaypartnerCode.Trim().ToUpperInvariant(), accountNumber, credentials, ct);
            if (verifiedAccountName is not null)
                accountName = verifiedAccountName;
        }

        try
        {
            using var response = await SendAuthenticatedAsync(
                HttpMethod.Post,
                "api/transactions/payout",
                credentials,
                new
                {
                    paypartnerCode = request.PaypartnerCode.Trim().ToUpperInvariant(),
                    amount = request.Amount,
                    accountNoOrCardNoOrMSISDN = accountNumber,
                    accountName,
                    transactionId = request.TransactionId,
                    narration = request.Narration,
                    transCurrencyIso = request.Currency.Trim().ToUpperInvariant(),
                    expiryDateMonth = 0,
                    expiryDateYear = 0,
                    cvv = string.Empty,
                    languageId = "en",
                    callback = request.Callback
                },
                ct);

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode >= 500 ? "pending" : "failed";
                return new(status == "pending", status, ProviderError("Eganow payout failed", response, body),
                    GetString(body, "eganowReferenceNo"));
            }

            var transactionStatus = GetStatusString(body, "transactionStatus", "transactionstatus", "status")?.ToLowerInvariant();
            if (GetBoolean(body, "isSuccess") == false)
                return new(false, "failed", GetString(body, "message") ?? "Eganow rejected the payout request.",
                    GetString(body, "eganowReferenceNo"));
            if (transactionStatus is null)
            {
                _logger?.LogWarning(
                    "Eganow payout response for transaction {TransactionId} did not include a transaction status; awaiting confirmation.",
                    request.TransactionId);
                return new(true, "pending", null, GetString(body, "eganowReferenceNo", "referenceNo"));
            }
            if (transactionStatus is not ("successful" or "failed" or "pending" or "expired" or "cancelled"))
            {
                _logger?.LogWarning(
                    "Eganow returned transaction status {ProviderStatus} for payout {TransactionId}; awaiting confirmation.",
                    transactionStatus, request.TransactionId);
                return new(true, "pending", null, GetString(body, "eganowReferenceNo", "referenceNo"));
            }

            return new(true, transactionStatus, null, GetString(body, "eganowReferenceNo", "referenceNo"));
        }
        catch (HttpRequestException ex)
        {
            return new(true, "pending", $"Payout status is being confirmed: {ex.Message}", null);
        }
        catch (JsonException)
        {
            return new(true, "pending", "Payout status is being confirmed because Eganow returned an invalid response.", null);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new(true, "pending", $"Payout status is being confirmed: {ex.Message}", null);
        }
    }

    public async Task<GatewayPayoutResult> InitiatePayoutAsync(GatewayPayoutRequest request, CancellationToken ct)
    {
        var result = await InitiatePayoutAsync(new EganowPayoutRequest(
            request.TransactionId,
            request.PartnerCode,
            request.AccountNumber,
            request.AccountName,
            request.Amount,
            request.Currency,
            request.Narration,
            request.Callback), ct);
        return new GatewayPayoutResult(result.Success, result.Status, result.Error, result.EganowReferenceNo);
    }

    public Task<IReadOnlyList<EganowPartner>> SearchEganowPartnersAsync(
        string countryCode, bool forPayout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(countryCode, "GH0233", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult<IReadOnlyList<EganowPartner>>([]);

        IReadOnlyList<EganowPartner> partners = GhanaPartners
            .Where(item => forPayout
                ? item.TransType is "BANK" or "MOMO"
                : item.TransType is "CARD" or "MOMO")
            .ToList();
        return Task.FromResult(partners);
    }

    public Task<RefundResult> RefundAsync(string providerPaymentIntentId, decimal? amount, CancellationToken ct) =>
        Task.FromResult(new RefundResult(false, "The supplied Eganow API documentation does not define a refund endpoint."));

    public PaymentWebhookEvent? VerifyAndParseWebhook(string payload, string signatureHeader)
    {
        if (string.IsNullOrEmpty(signatureHeader))
            return null;

        if (!FixedTimeEquals(signatureHeader, _config.XAuth)
            && !FixedTimeEquals(signatureHeader, _config.PayoutXAuth))
            return null;

        JsonElement body;
        try
        {
            body = JsonSerializer.Deserialize<JsonElement>(payload);
        }
        catch (JsonException)
        {
            return null;
        }

        var transactionId = GetString(body, "transactionId");
        var status = GetStatusString(body, "transactionStatus", "transactionstatus", "status")?.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(transactionId) || string.IsNullOrWhiteSpace(status))
            return null;

        var type = status switch
        {
            "SUCCESSFUL" => WebhookEventType.PaymentSucceeded,
            "FAILED" or "EXPIRED" or "CANCELLED" => WebhookEventType.PaymentFailed,
            _ => WebhookEventType.Unknown
        };
        var failureReason = type == WebhookEventType.PaymentFailed
            ? GetString(body, "failureReason", "message") ?? status
            : null;

        return new PaymentWebhookEvent(type, transactionId, _config.TenantId, Guid.Empty, failureReason, status);
    }

    public Task<PaymentStatusCheckResult?> CheckTransactionStatusAsync(
        string providerPaymentIntentId, CancellationToken ct) =>
        CheckStatusAsync(providerPaymentIntentId,
            new Credentials(_config.ApiUsername, _config.ApiPassword, _config.XAuth), ct);

    public Task<PaymentStatusCheckResult?> CheckPayoutStatusAsync(
        string transactionId, CancellationToken ct) =>
        CheckStatusAsync(transactionId, SharedCredentials(), ct);

    private async Task<PaymentStatusCheckResult?> CheckStatusAsync(
        string transactionId, Credentials credentials, CancellationToken ct)
    {
        try
        {
            using var response = await SendAuthenticatedAsync(
                HttpMethod.Post,
                "api/transactions/status",
                credentials,
                new { transactionId, languageId = "en" },
                ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var status = GetStatusString(body, "transactionstatus", "transactionStatus", "status")?.ToUpperInvariant();
            return status switch
            {
                "SUCCESSFUL" => PaymentStatusCheckResult.Succeeded(),
                "FAILED" or "EXPIRED" or "CANCELLED" =>
                    PaymentStatusCheckResult.Failed(GetString(body, "failureReason", "message") ?? status),
                "PENDING" or "AUTHENTICATION_IN_PROGRESS" => PaymentStatusCheckResult.Pending(),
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
            using var response = await SendAuthenticatedAsync(
                HttpMethod.Get,
                "api/transactions/get-balances",
                new Credentials(_config.ApiUsername, _config.ApiPassword, _config.XAuth),
                null,
                ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (GetBoolean(body, "isSuccess") == false)
                return null;
            var collection = GetObject(body, "collection");
            var payout = GetObject(body, "payout");
            var collectionBalance = GetDecimal(body, "collectionCurrentBalance", "currentCollectionBalance", "collectionBalance")
                ?? GetDecimal(collection, "currentBalance", "balance")
                ?? 0m;
            var payoutBalance = GetDecimal(body, "payoutCurrentBalance", "currentPayoutBalance", "payoutBalance")
                ?? GetDecimal(payout, "currentBalance", "balance")
                ?? 0m;
            return new AccountBalances(
                GetString(collection, "accountId", "accountNo"),
                collectionBalance,
                GetString(body, "collectionCurrency") ?? GetString(collection, "currency") ?? "GHS",
                GetString(payout, "accountId", "accountNo"),
                payoutBalance,
                GetString(body, "payoutCurrency") ?? GetString(payout, "currency") ?? "GHS",
                GetDecimal(body, "collectionAvailableBalance", "availableCollectionBalance")
                    ?? GetDecimal(collection, "availableBalance"),
                GetDecimal(body, "payoutAvailableBalance", "availablePayoutBalance")
                    ?? GetDecimal(payout, "availableBalance"));
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<InternalTransferResult> InternalTransferAsync(
        decimal amount, string fromAccountType, string toAccountType, CancellationToken ct)
    {
        if (amount <= 0 || !string.Equals(fromAccountType, "collection", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(toAccountType, "payout", StringComparison.OrdinalIgnoreCase))
            return InternalTransferResult.Failed("Eganow internal transfers must move a positive amount from collection to payout.");

        try
        {
            using var response = await SendAuthenticatedAsync(
                HttpMethod.Post,
                "api/transactions/collection-to-payout",
                new Credentials(_config.ApiUsername, _config.ApiPassword, _config.XAuth),
                new { narration = "Collection to payout account transfer", TransactionAmount = amount, countryCode = "GH0233", languageId = "en" },
                ct);
            if (!response.IsSuccessStatusCode)
            {
                var responseBody = await response.Content.ReadAsStringAsync(ct);
                return InternalTransferResult.Failed($"Eganow internal transfer failed ({(int)response.StatusCode}): {responseBody}");
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (GetBoolean(body, "isSuccess") == false)
                return InternalTransferResult.Failed(GetString(body, "message") ?? "Eganow rejected the internal transfer.");
            return InternalTransferResult.Succeeded(GetString(body, "eganowReferenceNo", "transactionId", "reference"));
        }
        catch (HttpRequestException ex)
        {
            return InternalTransferResult.Failed($"Eganow internal transfer failed: {ex.Message}");
        }
        catch (JsonException)
        {
            return InternalTransferResult.Failed("Eganow returned an invalid internal-transfer response.");
        }
    }

    private async Task<string?> TryEnquireMobileMoneyAccountNameAsync(
        string partnerCode, string accountNumber, Credentials credentials, CancellationToken ct)
    {
        try
        {
            var result = await EnquireMobileMoneyAccountAsync(partnerCode, accountNumber, credentials, ct);
            if (result.Success)
                return result.AccountName;

            _logger?.LogWarning(
                "Eganow KYC did not succeed for partner {PartnerCode}; proceeding with the supplied account name.",
                partnerCode);
        }
        catch (HttpRequestException ex)
        {
            _logger?.LogWarning(ex,
                "Eganow KYC request failed for partner {PartnerCode}; proceeding with the supplied account name.",
                partnerCode);
        }
        catch (JsonException ex)
        {
            _logger?.LogWarning(ex,
                "Eganow returned an invalid KYC response for partner {PartnerCode}; proceeding with the supplied account name.",
                partnerCode);
        }
        catch (InvalidOperationException ex)
        {
            _logger?.LogWarning(ex,
                "Eganow KYC failed for partner {PartnerCode}; proceeding with the supplied account name.",
                partnerCode);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger?.LogWarning(ex,
                "Eganow KYC timed out for partner {PartnerCode}; proceeding with the supplied account name.",
                partnerCode);
        }

        return null;
    }

    private async Task<(bool Success, string? AccountName, string? Error)> EnquireMobileMoneyAccountAsync(
        string partnerCode, string accountNumber, Credentials credentials, CancellationToken ct)
    {
        using var response = await SendAuthenticatedAsync(
            HttpMethod.Post,
            "api/vas/kyc",
            credentials,
            new
            {
                paypartnerCode = partnerCode,
                accountNoOrCardNoOrMSISDN = accountNumber,
                languageId = "en",
                countryCode = "GH0233"
            },
            ct);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!response.IsSuccessStatusCode)
            return (false, null, ProviderError("Eganow mobile-money KYC failed", response, body));
        if (GetBoolean(body, "isSuccess") == false)
            return (false, null, GetString(body, "message", "error") ?? "Eganow rejected the mobile-money KYC enquiry.");

        var accountName = FindAccountName(body);
        return string.IsNullOrWhiteSpace(accountName)
            ? (false, null, "Eganow KYC did not return an account name.")
            : (true, accountName.Trim(), null);
    }

    private async Task<HttpResponseMessage> SendAuthenticatedAsync(
        HttpMethod method, string path, Credentials credentials, object? body, CancellationToken ct)
    {
        var token = await GetBearerTokenAsync(credentials, ct);
        var request = new HttpRequestMessage(method, new Uri(_baseUri, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("x-Auth", credentials.XAuth);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
            request.Content = JsonContent.Create(body);

        try
        {
            return await _http.SendAsync(request, ct);
        }
        finally
        {
            request.Dispose();
        }
    }

    private async Task<string> GetBearerTokenAsync(Credentials credentials, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(credentials.Username)
            || string.IsNullOrWhiteSpace(credentials.Password)
            || string.IsNullOrWhiteSpace(credentials.XAuth))
            throw new InvalidOperationException("Eganow credentials are incomplete for this transaction type.");

        var rawCacheKey = $"{_baseUri}\0{_config.TenantId}\0{credentials.Username}\0{credentials.Password}\0{credentials.XAuth}";
        var cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawCacheKey)));
        if (TokenCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
            return cached.Token;

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri, "api/auth/token"));
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.Username}:{credentials.Password}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        request.Headers.TryAddWithoutValidation("x-Auth", credentials.XAuth);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Eganow token request failed ({(int)response.StatusCode}).");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var token = GetString(body, "developerJwtToken");
        if (string.IsNullOrWhiteSpace(token) || GetBoolean(body, "isSuccess") == false)
            throw new InvalidOperationException("Eganow token response did not contain a valid developerJwtToken.");

        TokenCache[cacheKey] = (token, DateTimeOffset.UtcNow + TokenCacheTtl);
        return token;
    }

    private Credentials SharedCredentials() => new(
        _config.ApiUsername,
        _config.ApiPassword,
        _config.XAuth);

    private static string? ValidateCollectionDetails(EganowCollectionDetails details, string transType)
    {
        if (string.IsNullOrWhiteSpace(details.AccountNoOrCardNoOrMSISDN))
            return "Card number or mobile-money number is required.";
        if (transType == "CARD")
        {
            if (string.IsNullOrWhiteSpace(details.AccountName)
                || details.ExpiryDateMonth is < 1 or > 12
                || details.ExpiryDateYear is < 0 or > 99
                || string.IsNullOrWhiteSpace(details.Cvv)
                || details.Cvv.Length is not (3 or 4)
                || !details.Cvv.All(char.IsDigit))
                return "Cardholder name, valid expiry, and 3- or 4-digit CVV are required.";
        }
        return null;
    }

    private static string? NormalizeGhanaMobileNumber(string phone)
    {
        var digits = new string(phone.Where(character => character is >= '0' and <= '9').ToArray());
        if (digits.StartsWith("00", StringComparison.Ordinal))
            digits = digits[2..];
        if (digits.Length == 10 && digits[0] == '0')
            return $"233{digits[1..]}";
        if (digits.Length == 9)
            return $"233{digits}";
        if (digits.Length == 12 && digits.StartsWith("233", StringComparison.Ordinal))
            return digits;
        return null;
    }

    private static string ProviderError(string prefix, HttpResponseMessage response, JsonElement body)
    {
        var message = GetString(body, "message", "error");
        return string.IsNullOrWhiteSpace(message)
            ? $"{prefix} ({(int)response.StatusCode})."
            : $"{prefix} ({(int)response.StatusCode}): {message}";
    }

    private static JsonElement GetObject(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object)
                return property.Value;
        return default;
    }

    private static string? GetString(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
            if (names.Any(name => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                    return property.Value.GetString();
                if (property.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    return property.Value.ToString();
            }
        return null;
    }

    private static string? GetStatusString(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
            if (names.Any(name => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        return null;
    }

    private static string? FindAccountName(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var accountName = GetString(element, "accountName", "accountHolderName", "customerName", "fullName", "name");
            if (!string.IsNullOrWhiteSpace(accountName))
                return accountName;

            var nameParts = new[]
            {
                GetString(element, "firstName"),
                GetString(element, "middleName"),
                GetString(element, "lastName", "surname")
            }.Where(part => !string.IsNullOrWhiteSpace(part));
            var composedName = string.Join(" ", nameParts);
            if (!string.IsNullOrWhiteSpace(composedName))
                return composedName;

            foreach (var property in element.EnumerateObject())
            {
                var nestedName = FindAccountName(property.Value);
                if (!string.IsNullOrWhiteSpace(nestedName))
                    return nestedName;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nestedName = FindAccountName(item);
                if (!string.IsNullOrWhiteSpace(nestedName))
                    return nestedName;
            }
        }

        return null;
    }

    private static decimal? GetDecimal(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
            if (names.Any(name => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDecimal(out var number))
                    return number;
                if (property.Value.ValueKind == JsonValueKind.String && decimal.TryParse(property.Value.GetString(), out number))
                    return number;
            }
        return null;
    }

    private static bool? GetBoolean(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                if (property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    return property.Value.GetBoolean();
            }
        return null;
    }

    private static bool FixedTimeEquals(string supplied, string? expected)
    {
        if (string.IsNullOrEmpty(expected))
            return false;
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        return suppliedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes);
    }
}
