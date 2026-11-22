using Microsoft.Extensions.Configuration;
using Stripe;

namespace HospitalitySaaS.Infrastructure.Payments;

/// <summary>
/// Real Stripe.net SDK integration — NOT a stub. Uses documented,
/// long-stable Stripe.net API surface (PaymentIntentService,
/// RefundService, EventUtility.ConstructEvent for webhook signature
/// verification).
///
/// HONESTLY STATED LIMITATION: this has NOT been run against a live
/// Stripe account or a real webhook delivery — there is no network
/// access and no Stripe test credentials in this environment. The
/// code is written to the documented API shape with reasonable
/// confidence, the same category of confidence as everything else in
/// this codebase that's never been compiled here (see README's
/// "verification approach" notes from earlier rounds). Before relying
/// on this: verify the installed Stripe.net package version's exact
/// method signatures match what's called here (Stripe.net's API is
/// stable but does evolve), and test end-to-end against a real Stripe
/// test-mode account and the Stripe CLI's webhook forwarding
/// (`stripe listen --forward-to ...`) before any production use.
/// </summary>
public class StripePaymentGateway : IPaymentGateway
{
    private readonly string _webhookSecret;

    public StripePaymentGateway(IConfiguration config)
    {
        var secretKey = config["Stripe:SecretKey"]
            ?? throw new InvalidOperationException("Stripe:SecretKey is not configured.");
        _webhookSecret = config["Stripe:WebhookSecret"]
            ?? throw new InvalidOperationException("Stripe:WebhookSecret is not configured.");

        // Stripe.net's client configuration is process-global by
        // design (this is how the SDK is documented to be used) — if
        // this process ever needs to talk to more than one Stripe
        // account, this static assignment would need to become a
        // per-request StripeClient instance instead.
        StripeConfiguration.ApiKey = secretKey;
    }

    public async Task<PaymentIntentResult> CreatePaymentIntentAsync(decimal amount, string currency, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        try
        {
            var service = new PaymentIntentService();
            var options = new PaymentIntentCreateOptions
            {
                Amount = ToSmallestCurrencyUnit(amount),
                Currency = currency,
                AutomaticPaymentMethods = new PaymentIntentAutomaticPaymentMethodsOptions { Enabled = true },
                // Metadata is how the webhook handler (which never goes
                // through TenantResolutionMiddleware — Stripe calls it
                // directly, not via a tenant subdomain) establishes
                // which tenant and order this payment belongs to. See
                // IPaymentGateway's doc comment.
                Metadata = new Dictionary<string, string>
                {
                    ["tenant_id"] = tenantId.ToString(),
                    ["order_id"] = orderId.ToString()
                }
            };

            var intent = await service.CreateAsync(options, cancellationToken: ct);
            return new PaymentIntentResult(true, null, intent.Id, intent.ClientSecret);
        }
        catch (StripeException ex)
        {
            return new PaymentIntentResult(false, ex.Message, null, null);
        }
    }

    public async Task<RefundResult> RefundAsync(string providerPaymentIntentId, decimal? amount, CancellationToken ct)
    {
        try
        {
            var service = new RefundService();
            var options = new RefundCreateOptions { PaymentIntent = providerPaymentIntentId };
            if (amount is not null)
                options.Amount = ToSmallestCurrencyUnit(amount.Value);

            await service.CreateAsync(options, cancellationToken: ct);
            return new RefundResult(true, null);
        }
        catch (StripeException ex)
        {
            return new RefundResult(false, ex.Message);
        }
    }

    public PaymentWebhookEvent? VerifyAndParseWebhook(string payload, string signatureHeader)
    {
        Event stripeEvent;
        try
        {
            // Throws on signature mismatch — this IS the security
            // boundary that makes it safe to trust the payload's
            // metadata (tenant_id/order_id) afterward. Never parse the
            // payload as JSON and trust it before this call succeeds.
            stripeEvent = EventUtility.ConstructEvent(payload, signatureHeader, _webhookSecret);
        }
        catch (StripeException)
        {
            return null;
        }

        if (stripeEvent.Data.Object is not PaymentIntent intent)
            return null;

        if (!intent.Metadata.TryGetValue("tenant_id", out var tenantIdStr) || !Guid.TryParse(tenantIdStr, out var tenantId))
            return null;
        if (!intent.Metadata.TryGetValue("order_id", out var orderIdStr) || !Guid.TryParse(orderIdStr, out var orderId))
            return null;

        var type = stripeEvent.Type switch
        {
            "payment_intent.succeeded" => WebhookEventType.PaymentSucceeded,
            "payment_intent.payment_failed" => WebhookEventType.PaymentFailed,
            _ => WebhookEventType.Unknown
        };

        var failureReason = type == WebhookEventType.PaymentFailed
            ? intent.LastPaymentError?.Message
            : null;

        return new PaymentWebhookEvent(type, intent.Id, tenantId, orderId, failureReason);
    }

    private static long ToSmallestCurrencyUnit(decimal amount) =>
        (long)Math.Round(amount * 100, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Queries Stripe for the current PaymentIntent status. Maps
    /// Stripe's status vocabulary to the normalized PaymentCheckStatus.
    /// </summary>
    public async Task<PaymentStatusCheckResult?> CheckTransactionStatusAsync(string providerPaymentIntentId, CancellationToken ct)
    {
        try
        {
            var service = new PaymentIntentService();
            var intent = await service.GetAsync(providerPaymentIntentId, cancellationToken: ct);

            return intent.Status switch
            {
                "succeeded" => PaymentStatusCheckResult.Succeeded(),
                "canceled" => PaymentStatusCheckResult.Failed("Payment cancelled"),
                // "requires_payment_method", "requires_confirmation",
                // "requires_action", "processing" are all still pending
                _ => PaymentStatusCheckResult.Pending()
            };
        }
        catch (StripeException)
        {
            return null; // Provider couldn't find or check the transaction
        }
    }
}
