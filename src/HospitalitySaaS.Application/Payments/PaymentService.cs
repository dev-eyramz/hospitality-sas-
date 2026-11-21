using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Observability;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Payments;

public record InitiatePaymentResult(bool Success, string? Error, string? ClientSecret, Guid? PaymentId = null);
public record WebhookProcessResult(bool Success, string? Error);
public record RefundOperationResult(bool Success, string? Error);
public record PaymentListFilter(Guid? OrderId, PaymentRecordStatus? Status, DateTimeOffset? From, DateTimeOffset? To);

public class PaymentService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IPaymentGatewayFactory _gatewayFactory;
    private readonly BusinessMetrics _metrics;
    private readonly TenantPaymentAccountsService _accountsService;

    public PaymentService(AppDbContext db, ITenantContext tenantContext, IPaymentGatewayFactory gatewayFactory, BusinessMetrics metrics, TenantPaymentAccountsService accountsService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _gatewayFactory = gatewayFactory;
        _metrics = metrics;
        _accountsService = accountsService;
    }

    /// <summary>
    /// Runs within a normal, tenant-resolved request (the caller is
    /// authenticated, ITenantContext is already set by
    /// TenantResolutionMiddleware). Creates the gateway-side payment
    /// intent AND a local Payment row (Pending) in the same flow — the
    /// local row exists from the moment we ask the gateway for money,
    /// not only once it succeeds, so a payment that's attempted but
    /// never completes is still visible for reconciliation.
    ///
    /// Which gateway "ask" means is resolved per-tenant by
    /// IPaymentGatewayFactory: the tenant's own pluggable provider
    /// (Eganow/Hubtel/Paystack) if the platform admin configured and
    /// activated one, otherwise the platform-wide Stripe gateway or an
    /// unavailable-gateway result
    /// — same as before pluggable gateways existed.
    ///
    /// orderSplitId is optional: when supplied, this charges that
    /// split's Total instead of the whole order's, and the resulting
    /// Payment is tied to the split (see ApplyWebhookEventAsync for how
    /// success then flows back to both the split and, once every split
    /// is paid, the order).
    /// </summary>
    public async Task<InitiatePaymentResult> InitiatePaymentAsync(Guid orderId, Guid? orderSplitId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new InitiatePaymentResult(false, "No tenant resolved for this request.", null);

        var tenantId = _tenantContext.TenantId.Value;

        var order = await _db.Set<Order>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new InitiatePaymentResult(false, "Order not found.", null);

        if (order.PaymentStatus == PaymentStatus.Paid)
            return new InitiatePaymentResult(false, "Order is already paid.", null);

        var amount = order.Total;
        var venue = await _db.Set<Venue>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == order.VenueId, ct);
        var tenant = await _db.Set<Tenant>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        var currency = (venue?.CurrencyCode ?? tenant?.CurrencyCode ?? "USD").ToUpperInvariant();

        if (orderSplitId is not null)
        {
            var split = await _db.Set<OrderSplit>().AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == orderSplitId && s.OrderId == orderId, ct);
            if (split is null)
                return new InitiatePaymentResult(false, "Split not found on this order.", null);
            if (split.PaymentStatus != SplitPaymentStatus.Unpaid)
                return new InitiatePaymentResult(false, $"Split is already {split.PaymentStatus}.", null);

            amount = split.Total;
        }

        var existingPending = await _db.Set<Payment>().AsNoTracking()
            .FirstOrDefaultAsync(p =>
                p.OrderId == orderId
                && p.OrderSplitId == orderSplitId
                && p.Status == PaymentRecordStatus.Pending, ct);
        if (existingPending is not null)
            return new InitiatePaymentResult(false, "A payment is already pending for this order or split.", null, existingPending.Id);

        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var intentResult = await gateway.CreatePaymentIntentAsync(amount, currency, tenantId, orderId, ct);
        if (!intentResult.Success)
            return new InitiatePaymentResult(false, intentResult.Error, null);

        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OrderId = orderId,
            OrderSplitId = orderSplitId,
            Provider = gateway.GetType().Name.Replace("PaymentGateway", string.Empty),
            ProviderPaymentIntentId = intentResult.ProviderPaymentIntentId,
            Amount = amount,
            Currency = currency,
            Status = PaymentRecordStatus.Pending,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<Payment>().Add(payment);
        await _db.SaveChangesAsync(ct);

        return new InitiatePaymentResult(true, null, intentResult.ClientSecret, payment.Id);
    }

    /// <summary>
    /// Runs OUTSIDE the normal tenant-resolved request path — Stripe
    /// calls this endpoint directly, never through a tenant subdomain,
    /// so TenantResolutionMiddleware never populated ITenantContext for
    /// this request (the endpoint is tenant-exempt — see
    /// TenantResolutionMiddleware.IsTenantExemptPath).
    ///
    /// Establishes tenant context MANUALLY, from the webhook payload's
    /// metadata — but only AFTER the gateway has cryptographically
    /// verified the payload's signature. This is a narrower, safer
    /// pattern than OutboxDispatcherService's BYPASSRLS approach: a
    /// webhook is always about exactly ONE tenant (named in verified
    /// metadata), so there's no need for a role that can see every
    /// tenant's data — setting ITenantContext to that one verified
    /// tenant and proceeding through the completely normal
    /// RLS-enforced path is sufficient and strictly less privileged.
    /// NEVER set tenant context from unverified request data — the
    /// signature check is what makes this safe.
    ///
    /// This overload is the platform-wide-gateway path (Stripe's
    /// single webhook endpoint identifies the tenant from its own
    /// verified metadata). Pluggable providers, where the callback URL
    /// itself is tenant-specific, use HandlePluggableWebhookAsync below
    /// instead — see that method's doc comment for why they need a
    /// different shape.
    /// </summary>
    public async Task<WebhookProcessResult> HandleWebhookAsync(IPaymentGateway gateway, string payload, string signatureHeader, CancellationToken ct)
    {
        var webhookEvent = gateway.VerifyAndParseWebhook(payload, signatureHeader);
        if (webhookEvent is null)
            return new WebhookProcessResult(false, "Invalid webhook signature or payload.");

        ((TenantContext)_tenantContext).Set(webhookEvent.TenantId, "payment-webhook");

        return await ApplyWebhookEventAsync(webhookEvent, ct);
    }

    /// <summary>
    /// Webhook path for pluggable providers (Eganow/Hubtel/Paystack).
    /// These don't have one platform-wide account the way Stripe does
    /// — each tenant registers their OWN callback URL with their OWN
    /// merchant credentials (see PluggableGatewayConfig.WebhookUrl),
    /// so the tenant is known from the callback URL's route parameter,
    /// not from verified payload metadata the way Stripe's single
    /// shared endpoint requires. The controller resolves tenantId +
    /// provider from the URL, this method resolves that tenant's exact
    /// gateway instance (with their credentials) to verify the
    /// payload, then proceeds through the same tenant-scoped apply
    /// step as the Stripe path. If no active config exists for that
    /// tenant+provider, or verification fails, this rejects — same
    /// fail-closed posture as the Stripe path.
    /// </summary>
    public async Task<WebhookProcessResult> HandlePluggableWebhookAsync(
        Guid tenantId, PaymentGatewayProvider provider, string payload, string signatureHeader, CancellationToken ct)
    {
        var gateway = await _gatewayFactory.GetPluggableGatewayAsync(tenantId, provider, ct);
        if (gateway is null)
            return new WebhookProcessResult(false, $"No {provider} configuration found for this tenant.");

        var webhookEvent = gateway.VerifyAndParseWebhook(payload, signatureHeader);
        if (webhookEvent is null)
            return new WebhookProcessResult(false, "Invalid webhook signature or payload.");

        if (webhookEvent.TenantId != tenantId)
            return new WebhookProcessResult(false, "Webhook tenant does not match callback URL tenant.");

        ((TenantContext)_tenantContext).Set(tenantId, "payment-webhook");

        return await ApplyWebhookEventAsync(webhookEvent, ct);
    }

    private async Task<WebhookProcessResult> ApplyWebhookEventAsync(PaymentWebhookEvent webhookEvent, CancellationToken ct)
    {
        var payment = await _db.Set<Payment>()
            .FirstOrDefaultAsync(p => p.ProviderPaymentIntentId == webhookEvent.ProviderPaymentIntentId, ct);
        if (payment is null)
            return new WebhookProcessResult(false, "No matching payment record for this payment intent.");

        var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == webhookEvent.OrderId, ct);

        switch (webhookEvent.Type)
        {
            case WebhookEventType.PaymentSucceeded:
                payment.Status = PaymentRecordStatus.Succeeded;
                payment.SucceededAt = DateTimeOffset.UtcNow;

                if (payment.OrderSplitId is not null)
                {
                    // Split payment: mark just that split Paid, then
                    // check whether every split on the order is now
                    // Paid — only THEN does the order itself become
                    // Paid. A 2-of-3-splits-paid order stays Unpaid at
                    // the order level; that's the whole point of a
                    // split — the order isn't fully settled until all
                    // of it is.
                    var split = await _db.Set<OrderSplit>().FirstOrDefaultAsync(s => s.Id == payment.OrderSplitId, ct);
                    if (split is not null)
                        split.PaymentStatus = SplitPaymentStatus.Paid;

                    var allSplitsPaid = await _db.Set<OrderSplit>().AsNoTracking()
                        .Where(s => s.OrderId == webhookEvent.OrderId)
                        .AllAsync(s => s.PaymentStatus == SplitPaymentStatus.Paid, ct);

                    if (allSplitsPaid && order is not null)
                        order.PaymentStatus = PaymentStatus.Paid;
                }
                else if (order is not null)
                {
                    order.PaymentStatus = PaymentStatus.Paid;
                }

                _db.PublishOutboxEvent(webhookEvent.TenantId, "Payment.Succeeded", new { payment.Id, payment.OrderId, payment.OrderSplitId });
                _metrics.PaymentSucceeded(webhookEvent.TenantId);
                break;

            case WebhookEventType.PaymentFailed:
                payment.Status = PaymentRecordStatus.Failed;
                payment.FailureReason = webhookEvent.FailureReason;
                _db.PublishOutboxEvent(webhookEvent.TenantId, "Payment.Failed", new { payment.Id, payment.OrderId, webhookEvent.FailureReason });
                _metrics.PaymentFailed(webhookEvent.TenantId);
                break;

            default:
                // Unrecognized event type — providers send many event
                // types beyond the two handled here; acknowledging
                // with success but doing nothing is the CORRECT
                // response (most providers keep retrying an endpoint
                // that errors on events it doesn't care about).
                return new WebhookProcessResult(true, null);
        }

        await _db.SaveChangesAsync(ct);
        return new WebhookProcessResult(true, null);
    }

    // Tenant scoping for both of these comes for free from the EF
    // global query filter on Payment (IMustHaveTenant) — no explicit
    // tenant_id predicate needed here, same as every other read in
    // this codebase outside the webhook path.
    public IQueryable<Payment> ListQuery(PaymentListFilter filter)
    {
        var query = _db.Set<Payment>().AsNoTracking().AsQueryable();

        if (filter.OrderId is not null)
            query = query.Where(p => p.OrderId == filter.OrderId);
        if (filter.Status is not null)
            query = query.Where(p => p.Status == filter.Status);
        if (filter.From is not null)
            query = query.Where(p => p.CreatedAt >= filter.From);
        if (filter.To is not null)
            query = query.Where(p => p.CreatedAt < filter.To);

        return query.OrderByDescending(p => p.CreatedAt);
    }

    public Task<Payment?> GetAsync(Guid id, CancellationToken ct) =>
        _db.Set<Payment>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);

    /// <summary>
    /// Runs within a normal, tenant-resolved, Owner/Manager-authenticated
    /// request (enforced by the controller's [Authorize], not here).
    /// Before processing the refund, checks that the tenant has sufficient
    /// balance in their Payout account (Eganow requires funds to be
    /// internally transferred from Collection to Payout before refunds).
    /// </summary>
    public async Task<RefundOperationResult> RefundAsync(Guid orderId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new RefundOperationResult(false, "No tenant resolved for this request.");

        var payment = await _db.Set<Payment>()
            .Where(p => p.OrderId == orderId && p.Status == PaymentRecordStatus.Succeeded)
            .FirstOrDefaultAsync(ct);

        if (payment is null || payment.ProviderPaymentIntentId is null)
            return new RefundOperationResult(false, "No succeeded payment found for this order.");

        // Check payout balance before processing refund (Eganow requirement)
        var balanceError = await _accountsService.ValidatePayoutBalanceAsync(_tenantContext.TenantId.Value, payment.Amount, ct);
        if (balanceError is not null)
            return new RefundOperationResult(false, balanceError);

        var gateway = await _gatewayFactory.GetGatewayAsync(_tenantContext.TenantId.Value, ct);
        var result = await gateway.RefundAsync(payment.ProviderPaymentIntentId, null, ct);
        if (!result.Success)
            return new RefundOperationResult(false, result.Error);

        payment.Status = PaymentRecordStatus.Refunded;
        payment.RefundedAt = DateTimeOffset.UtcNow;

        var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is not null)
            order.PaymentStatus = PaymentStatus.Refunded;

        // Deduct from payout balance after successful refund
        var account = await _db.TenantPaymentAccounts.FirstOrDefaultAsync(a => a.TenantId == _tenantContext.TenantId.Value, ct);
        if (account is not null)
        {
            account.PayoutBalance -= payment.Amount;
            account.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        return new RefundOperationResult(true, null);
    }

    /// <summary>
    /// Refunds one split's payment without touching sibling splits —
    /// the whole-order RefundAsync above assumes a single payment
    /// covers the entire order and would be the wrong tool once an
    /// order has been split into independently-paid checks.
    /// </summary>
    public async Task<RefundOperationResult> RefundSplitAsync(Guid orderSplitId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new RefundOperationResult(false, "No tenant resolved for this request.");

        var payment = await _db.Set<Payment>()
            .Where(p => p.OrderSplitId == orderSplitId && p.Status == PaymentRecordStatus.Succeeded)
            .FirstOrDefaultAsync(ct);

        if (payment is null || payment.ProviderPaymentIntentId is null)
            return new RefundOperationResult(false, "No succeeded payment found for this split.");

        var gateway = await _gatewayFactory.GetGatewayAsync(_tenantContext.TenantId.Value, ct);
        var result = await gateway.RefundAsync(payment.ProviderPaymentIntentId, null, ct);
        if (!result.Success)
            return new RefundOperationResult(false, result.Error);

        payment.Status = PaymentRecordStatus.Refunded;
        payment.RefundedAt = DateTimeOffset.UtcNow;

        var split = await _db.Set<OrderSplit>().FirstOrDefaultAsync(s => s.Id == orderSplitId, ct);
        if (split is not null)
        {
            split.PaymentStatus = SplitPaymentStatus.Refunded;

            // If the order itself had been marked Paid (every split
            // was Paid), one split refunding pulls it back to
            // Unpaid — "fully paid" is no longer a true statement
            // about the order once any part of that payment reverses.
            var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == split.OrderId, ct);
            if (order is not null && order.PaymentStatus == PaymentStatus.Paid)
                order.PaymentStatus = PaymentStatus.Unpaid;
        }

        await _db.SaveChangesAsync(ct);
        return new RefundOperationResult(true, null);
    }
}
