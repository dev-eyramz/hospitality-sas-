using System.Net;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Infrastructure.Notifications;
using Microsoft.Extensions.Logging;
using Xunit;

namespace HospitalitySaaS.Tests;

public class LettrEmailSenderTests
{
    [Fact]
    public async Task SendAsyncUsesLettrApiRequestAndBearerAuthentication()
    {
        string? requestBody = null;
        Uri? requestUri = null;
        string? authorization = null;
        var handler = new StubHandler(async (request, ct) =>
        {
            requestUri = request.RequestUri;
            authorization = request.Headers.Authorization?.ToString();
            requestBody = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var httpClient = new HttpClient(handler);
        using var loggerFactory = LoggerFactory.Create(_ => { });
        var sender = new LettrEmailSender(
            httpClient,
            "lttr_test_key",
            "no-reply@example.com",
            "HospitalityOS",
            loggerFactory.CreateLogger<LettrEmailSender>());

        var result = await sender.SendAsync("staff@example.com", "Reset your password", "Use this link.", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("https://app.lettr.com/api/emails", requestUri?.ToString());
        Assert.Equal("Bearer lttr_test_key", authorization);
        using var payload = JsonDocument.Parse(requestBody!);
        var root = payload.RootElement;
        Assert.Equal("no-reply@example.com", root.GetProperty("from").GetString());
        Assert.Equal("HospitalityOS", root.GetProperty("from_name").GetString());
        Assert.Equal("staff@example.com", root.GetProperty("to")[0].GetString());
        Assert.Equal("Reset your password", root.GetProperty("subject").GetString());
        Assert.Equal("Use this link.", root.GetProperty("text").GetString());
        Assert.True(root.GetProperty("options").GetProperty("transactional").GetBoolean());
        Assert.False(root.GetProperty("options").GetProperty("open_tracking").GetBoolean());
        Assert.False(root.GetProperty("options").GetProperty("click_tracking").GetBoolean());
    }

    [Fact]
    public async Task SendAsyncReturnsLettrErrorMessageWhenRequestIsRejected()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(
                """{"message":"The sender domain is not configured or approved for sending."}""",
                Encoding.UTF8,
                "application/json")
        }));
        using var httpClient = new HttpClient(handler);
        using var loggerFactory = LoggerFactory.Create(_ => { });
        var sender = new LettrEmailSender(
            httpClient,
            "lttr_test_key",
            "no-reply@example.com",
            null,
            loggerFactory.CreateLogger<LettrEmailSender>());

        var result = await sender.SendAsync("staff@example.com", "Reset", "Use this link.", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("The sender domain is not configured or approved for sending.", result.Error);
    }

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
