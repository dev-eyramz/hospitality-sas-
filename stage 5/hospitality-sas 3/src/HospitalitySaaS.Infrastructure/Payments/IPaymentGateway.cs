namespace HospitalitySaaS.Infrastructure.Payments;

public record PaymentIntentResult(bool Success, string? Error, string? ProviderPaymentIntentId, string? ClientSecret);
public record RefundResult(bool Success, string? Error);

public enum WebhookEventType { PaymentSucceeded, PaymentFailed, Unknown }
public record PaymentWebhookEvent(WebhookEventType Type, string ProviderPaymentIntentId, Guid TenantId, Guid OrderId, string? FailureReason);

/// <summary>
/// Provider-agnostic abstraction — StripePaymentGateway is the real
/// implementation, FakePaymentGateway is a no-external-calls stand-in
/// used when no provider API key is configured (this environment,
/// local dev, CI) so the ordering flow stays testable without real
/// payment credentials.
///
/// metadata on the created intent MUST include tenant_id and order_id
/// (see StripePaymentGateway) — that's what lets the webhook handler
/// establish tenant context from a request that never went through
/// TenantResolutionMiddleware (Stripe calls the webhook directly, not
/// through a tenant subdomain). See PaymentService.HandleWebhookAsync
/// for how that context gets set safely, without needing a
/// privilege-widening bypass role the way OutboxDispatcherService
/// does — a webhook is always about exactly ONE tenant, identified
/// from signature-verified metadata, unlike the outbox dispatcher
/// which genuinely needs cross-tenant visibility.
/// </summary>
public interface IPaymentGateway
{
    Task<PaymentIntentResult> CreatePaymentIntentAsync(decimal amount, string currency, Guid tenantId, Guid orderId, CancellationToken ct);
    Task<RefundResult> RefundAsync(string providerPaymentIntentId, decimal? amount, CancellationToken ct);

    /// <summary>
    /// Verifies the webhook's cryptographic signature and parses it.
    /// Returns null if signature verification fails — callers MUST
    /// treat that as "reject the request," never fall back to trusting
    /// the payload unverified.
    /// </summary>
    PaymentWebhookEvent? VerifyAndParseWebhook(string payload, string signatureHeader);

    /// <summary>
    /// Queries the payment provider for the current status of a
    /// transaction. Used by the background status poller to resolve
    /// pending payments that haven't received a webhook callback
    /// within the expiry window (15 minutes). Returns null if the
    /// provider cannot determine the status (caller should leave the
    /// payment pending or mark it failed based on age).
    /// </summary>
    Task<PaymentStatusCheckResult?> CheckTransactionStatusAsync(string providerPaymentIntentId, CancellationToken ct);

    /// <summary>
    /// Queries the provider for the current balance of the tenant's
    /// payment accounts. Eganow uses two accounts: Collection (credits)
    /// and Payout (debits). Returns null if the provider doesn't support
    /// balance queries or the tenant hasn't configured accounts.
    /// </summary>
    Task<AccountBalances?> GetAccountBalancesAsync(CancellationToken ct) => Task.FromResult<AccountBalances?>(null);

    /// <summary>
    /// Transfers funds internally between the tenant's accounts
    /// (e.g., Collection → Payout on Eganow). Required before payouts/
    /// refunds can succeed. Returns a result indicating success/failure
    /// and the provider reference for the transfer.
    /// </summary>
    Task<InternalTransferResult> InternalTransferAsync(decimal amount, string fromAccountType, string toAccountType, CancellationToken ct)
        => Task.FromResult(InternalTransferResult.Failed("This provider does not support internal transfers."));
}

/// <summary>
/// Result of querying a payment provider for transaction status.
/// Status is normalized to Succeeded/Failed/Pending regardless of
/// provider-specific vocabulary.
/// </summary>
public record PaymentStatusCheckResult(PaymentCheckStatus Status, string? FailureReason)
{
    public static PaymentStatusCheckResult Succeeded() => new(PaymentCheckStatus.Succeeded, null);
    public static PaymentStatusCheckResult Failed(string reason) => new(PaymentCheckStatus.Failed, reason);
    public static PaymentStatusCheckResult Pending() => new(PaymentCheckStatus.Pending, null);
}

public enum PaymentCheckStatus { Succeeded, Failed, Pending }

/// <summary>
/// Balances of a tenant's payment accounts. Eganow uses two accounts:
/// Collection (credits: Card + MOMO) and Payout (debits: MOMO + Bank).
/// </summary>
public record AccountBalances(
    string? CollectionAccountId,
    decimal CollectionBalance,
    string CollectionCurrency,
    string? PayoutAccountId,
    decimal PayoutBalance,
    string PayoutCurrency
);

/// <summary>
/// Result of an internal transfer between accounts (e.g., Collection → Payout).
/// </summary>
public record InternalTransferResult(bool Success, string? Error, string? ProviderReference)
{
    public static InternalTransferResult Succeeded(string? reference) => new(true, null, reference);
    public static InternalTransferResult Failed(string error) => new(false, error, null);
}
