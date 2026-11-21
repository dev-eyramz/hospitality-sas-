namespace HospitalitySaaS.Infrastructure.Payments;

public class UnconfiguredPaymentGateway : IPaymentGateway
{
    public Task<PaymentIntentResult> CreatePaymentIntentAsync(decimal amount, string currency, Guid tenantId, Guid orderId, CancellationToken ct) =>
        Task.FromResult(new PaymentIntentResult(false, "Payment gateway is not configured.", null, null));

    public Task<RefundResult> RefundAsync(string providerPaymentIntentId, decimal? amount, CancellationToken ct) =>
        Task.FromResult(new RefundResult(false, "Payment gateway is not configured."));

    public PaymentWebhookEvent? VerifyAndParseWebhook(string payload, string signatureHeader) => null;

    public Task<PaymentStatusCheckResult?> CheckTransactionStatusAsync(string providerPaymentIntentId, CancellationToken ct) =>
        Task.FromResult<PaymentStatusCheckResult?>(null);
}
