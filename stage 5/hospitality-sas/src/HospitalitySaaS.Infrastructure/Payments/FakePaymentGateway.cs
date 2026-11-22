namespace HospitalitySaaS.Infrastructure.Payments;

/// <summary>
/// No external calls at all — used when Stripe:SecretKey isn't
/// configured (this environment, local dev without Stripe test keys,
/// CI). "Succeeds" every payment immediately rather than requiring an
/// actual card and webhook round-trip, so the rest of the ordering
/// flow (order → payment → kitchen tickets) stays exercisable without
/// real payment credentials. NEVER wire this in when
/// Stripe:SecretKey IS configured — see Program.cs's registration
/// logic, which picks the gateway based on whether that config value
/// is present.
/// </summary>
public class FakePaymentGateway : IPaymentGateway
{
    public Task<PaymentIntentResult> CreatePaymentIntentAsync(decimal amount, string currency, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        var fakeId = $"fake_pi_{Guid.NewGuid():N}";
        return Task.FromResult(new PaymentIntentResult(true, null, fakeId, "fake_client_secret"));
    }

    public Task<RefundResult> RefundAsync(string providerPaymentIntentId, decimal? amount, CancellationToken ct) =>
        Task.FromResult(new RefundResult(true, null));

    public PaymentWebhookEvent? VerifyAndParseWebhook(string payload, string signatureHeader) =>
        null; // fake gateway never receives real webhooks — nothing to parse

    /// <summary>
    /// Fake gateway always reports succeeded — consistent with the
    /// immediate-succeed behavior of CreatePaymentIntentAsync.
    /// </summary>
    public Task<PaymentStatusCheckResult?> CheckTransactionStatusAsync(string providerPaymentIntentId, CancellationToken ct) =>
        Task.FromResult<PaymentStatusCheckResult?>(PaymentStatusCheckResult.Succeeded());
}
