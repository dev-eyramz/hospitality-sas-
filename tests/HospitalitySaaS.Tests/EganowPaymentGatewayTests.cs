using System.Net;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Infrastructure.Payments;
using Xunit;

namespace HospitalitySaaS.Tests;

public class EganowPaymentGatewayTests
{
    [Theory]
    [InlineData("CARD", "CARD")]
    [InlineData("MOMO", "MOMO")]
    public async Task CollectionAcceptsCardAndMomoPartners(string partnerType, string partnerCode)
    {
        var requests = new List<(string Path, string Body, string? Authorization, string? XAuth)>();
        var gateway = CreateGateway(request =>
        {
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
            requests.Add((request.RequestUri!.AbsolutePath, body,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("x-Auth", out var values) ? values.Single() : null));
            return request.RequestUri.AbsolutePath switch
            {
                "/api/auth/token" => JsonResponse("""{"developerJwtToken":"test-token","isSuccess":true}"""),
                "/api/partners/search" => JsonResponse($"[{{\"paypartnerCode\":\"{partnerCode}\",\"transType\":\"{partnerType}\"}}]"),
                "/api/transactions/collection" => JsonResponse("""{"transactionStatus":"PENDING","transactionId":"provider-transaction"}"""),
                _ => throw new InvalidOperationException($"Unexpected request path: {request.RequestUri.AbsolutePath}")
            };
        });

        var details = partnerType == "CARD"
            ? new EganowCollectionDetails(partnerCode, "4111111111111111", "Test User", null, 12, 35, "123", "test-transaction")
            : new EganowCollectionDetails(partnerCode, "0240000000", "Test User", null, TransactionId: "test-transaction");

        var result = await gateway.CreatePaymentIntentAsync(
            12.50m, "GHS", Guid.NewGuid(), Guid.NewGuid(), details, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("pending", result.Status);
        Assert.Equal("provider-transaction", result.ProviderPaymentIntentId);
        var tokenRequest = Assert.Single(requests, request => request.Path == "/api/auth/token");
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("collection-user:collection-password")), tokenRequest.Authorization);
        Assert.Equal("collection-secret", tokenRequest.XAuth);
        var collectionRequest = Assert.Single(requests, request => request.Path == "/api/transactions/collection");
        Assert.Contains($"\"paypartnerCode\":\"{partnerCode}\"", collectionRequest.Body);
    }

    [Fact]
    public async Task CollectionRejectsBankPartnerWithoutSubmittingTransaction()
    {
        var submittedCollection = false;
        var gateway = CreateGateway(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/auth/token" => JsonResponse("""{"developerJwtToken":"test-token"}"""),
            "/api/partners/search" => JsonResponse("""[{"paypartnerCode":"BANK-GH","transType":"BANK"}]"""),
            "/api/transactions/collection" => MarkCollectionSubmitted(),
            _ => throw new InvalidOperationException($"Unexpected request path: {request.RequestUri.AbsolutePath}")
        });

        var result = await gateway.CreatePaymentIntentAsync(
            10m, "GHS", Guid.NewGuid(), Guid.NewGuid(),
            new EganowCollectionDetails("BANK-GH", "1234567890", "Test User", null, TransactionId: "test-transaction"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("card or mobile-money", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(submittedCollection);

        HttpResponseMessage MarkCollectionSubmitted()
        {
            submittedCollection = true;
            return JsonResponse("""{"transactionStatus":"PENDING"}""");
        }
    }

    [Fact]
    public async Task CollectionRequiresApplicationGeneratedTransactionId()
    {
        var gateway = CreateGateway(_ => throw new InvalidOperationException("No provider request should be sent."));

        var result = await gateway.CreatePaymentIntentAsync(
            10m, "GHS", Guid.NewGuid(), Guid.NewGuid(),
            new EganowCollectionDetails("MOMO", "0240000000", "Test User", null),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("transaction ID is required", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PayoutRejectsCardPartnerWithoutSubmittingTransaction()
    {
        var submittedPayout = false;
        string? tokenAuthorization = null;
        string? tokenXAuth = null;
        var gateway = CreateGateway(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/auth/token")
            {
                tokenAuthorization = request.Headers.Authorization?.ToString();
                tokenXAuth = request.Headers.TryGetValues("x-Auth", out var values) ? values.Single() : null;
                return JsonResponse("""{"developerJwtToken":"test-token"}""");
            }
            return request.RequestUri.AbsolutePath switch
            {
                "/api/partners/search" => JsonResponse("""[{"paypartnerCode":"CARD","transType":"CARD"}]"""),
                "/api/transactions/payout" => MarkPayoutSubmitted(),
                _ => throw new InvalidOperationException($"Unexpected request path: {request.RequestUri.AbsolutePath}")
            };
        });

        var result = await gateway.InitiatePayoutAsync(new EganowPayoutRequest(
            "transaction-1", "CARD", "4111111111111111", "Test User",
            20m, "GHS", null, "https://callback.example.test/eganow"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("failed", result.Status);
        Assert.Contains("bank or mobile-money", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(submittedPayout);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("payout-user:payout-password")), tokenAuthorization);
        Assert.Equal("payout-secret", tokenXAuth);

        HttpResponseMessage MarkPayoutSubmitted()
        {
            submittedPayout = true;
            return JsonResponse("""{"transactionStatus":"PENDING"}""");
        }
    }

    [Fact]
    public async Task StatusAndInternalTransferUseDocumentedTransactionRoutes()
    {
        string? transferBody = null;
        var gateway = CreateGateway(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/transactions/collection-to-payout")
                transferBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return request.RequestUri.AbsolutePath switch
            {
                "/api/auth/token" => JsonResponse("""{"developerJwtToken":"test-token"}"""),
                "/api/transactions/status" => JsonResponse("""{"transactionStatus":"SUCCESSFUL"}"""),
                "/api/transactions/collection-to-payout" => JsonResponse("""{"isSuccess":true,"eganowReferenceNo":"transfer-ref"}"""),
                _ => throw new InvalidOperationException($"Unexpected request path: {request.RequestUri.AbsolutePath}")
            };
        });

        var status = await gateway.CheckTransactionStatusAsync("transaction-2", CancellationToken.None);
        var transfer = await gateway.InternalTransferAsync(15m, "collection", "payout", CancellationToken.None);

        Assert.Equal(PaymentCheckStatus.Succeeded, status?.Status);
        Assert.True(transfer.Success);
        Assert.Equal("transfer-ref", transfer.ProviderReference);
        using var requestBody = JsonDocument.Parse(transferBody!);
        Assert.Equal(15m, requestBody.RootElement.GetProperty("transactionAmount").GetDecimal());
        Assert.Equal("GH0233", requestBody.RootElement.GetProperty("countryCode").GetString());
    }

    [Fact]
    public async Task InternalTransferReportsProviderLevelFailure()
    {
        var gateway = CreateGateway(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/auth/token" => JsonResponse("""{"developerJwtToken":"test-token"}"""),
            "/api/transactions/collection-to-payout" => JsonResponse("""{"isSuccess":false,"message":"Insufficient collection balance"}"""),
            _ => throw new InvalidOperationException($"Unexpected request path: {request.RequestUri.AbsolutePath}")
        });

        var result = await gateway.InternalTransferAsync(15m, "collection", "payout", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Insufficient collection balance", result.Error);
    }

    [Fact]
    public async Task BalanceParsingKeepsAvailableSeparateAndNullWhenNotProvided()
    {
        var responseBody = """{"collection":{"currentBalance":120.5,"availableBalance":80.25},"payout":{"currentBalance":45.75}}""";
        var gateway = CreateGateway(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/auth/token" => JsonResponse("""{"developerJwtToken":"test-token"}"""),
            "/api/transactions/get-balances" => JsonResponse(responseBody),
            _ => throw new InvalidOperationException($"Unexpected request path: {request.RequestUri.AbsolutePath}")
        });

        var balances = await gateway.GetAccountBalancesAsync(CancellationToken.None);

        Assert.NotNull(balances);
        Assert.Equal(120.5m, balances.CollectionBalance);
        Assert.Equal(80.25m, balances.CollectionAvailableBalance);
        Assert.Equal(45.75m, balances.PayoutBalance);
        Assert.Null(balances.PayoutAvailableBalance);
    }

    private static EganowPaymentGateway CreateGateway(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var config = new PluggableGatewayConfig(
            Guid.NewGuid(),
            "collection-user",
            "collection-password",
            "collection-secret",
            "https://callback.example.test/eganow",
            "payout-user",
            "payout-password",
            "payout-secret",
            "https://api.example.test");
        return new EganowPaymentGateway(config, new HttpClient(new StubHttpMessageHandler(responder)));
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
