using System.Net;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Infrastructure.Payments;
using Xunit;

namespace HospitalitySaaS.Tests;

public class PaystackPaymentGatewayTests
{
    [Fact]
    public async Task HostedCardCheckoutRejectsUntrustedAuthorizationUrl()
    {
        using var http = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"status":true,"data":{"reference":"card-reference","authorization_url":"https://attacker.example/checkout"}}""",
                    Encoding.UTF8,
                    "application/json")
            }));
        var gateway = new PaystackPaymentGateway(
            new PluggableGatewayConfig(Guid.NewGuid(), null, "secret-key", null, "https://example.test/webhook"),
            http);

        var result = await gateway.CreatePaymentIntentAsync(
            25m,
            "GHS",
            Guid.NewGuid(),
            Guid.NewGuid(),
            new PaymentCollectionDetails(
                string.Empty,
                string.Empty,
                Email: "payer@example.test",
                TransactionId: "card-reference",
                Channel: "card"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("valid hosted checkout URL", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.ClientSecret);
    }

    [Fact]
    public async Task HostedCardCheckoutUsesCardChannelWithoutSendingCardDetails()
    {
        string? requestBody = null;
        using var http = new HttpClient(new StubHttpMessageHandler(request =>
        {
            requestBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"status":true,"data":{"reference":"card-reference","authorization_url":"https://checkout.paystack.com/session"}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        }));
        var gateway = new PaystackPaymentGateway(
            new PluggableGatewayConfig(Guid.NewGuid(), null, "secret-key", null, "https://example.test/webhook"),
            http);

        var result = await gateway.CreatePaymentIntentAsync(
            25m,
            "GHS",
            Guid.NewGuid(),
            Guid.NewGuid(),
            new PaymentCollectionDetails(
                string.Empty,
                string.Empty,
                Email: "payer@example.test",
                TransactionId: "card-reference",
                Channel: "card",
                CallbackUrl: "https://app.example.test/settings/billing"),
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("card-reference", result.ProviderPaymentIntentId);
        Assert.Equal("https://checkout.paystack.com/session", result.ClientSecret);
        using var payload = JsonDocument.Parse(requestBody!);
        Assert.Equal("card", payload.RootElement.GetProperty("channels")[0].GetString());
        Assert.Equal("https://app.example.test/settings/billing", payload.RootElement.GetProperty("callback_url").GetString());
        Assert.False(payload.RootElement.TryGetProperty("mobile_money", out _));
        Assert.False(payload.RootElement.TryGetProperty("card_number", out _));
        Assert.False(payload.RootElement.TryGetProperty("cvv", out _));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request));
    }
}
