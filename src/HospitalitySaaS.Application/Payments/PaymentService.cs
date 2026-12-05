using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Application.MealBooking;
using HospitalitySaaS.Application.Reservations;
using HospitalitySaaS.Infrastructure.Observability;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Application.Payments;

public record InitiatePaymentResult(
    bool Success, string? Error, string? ClientSecret, Guid? PaymentId = null,
    string? Status = null, string? RedirectHtml = null);
public record WebhookProcessResult(bool Success, string? Error);
public record RefundOperationResult(bool Success, string? Error, bool AccountingPending = false);
public record PaymentListFilter(Guid? OrderId, PaymentRecordStatus? Status, DateTimeOffset? From, DateTimeOffset? To);
public record CustomerPaymentStatusDto(string Status, DateTimeOffset CreatedAt, DateTimeOffset? SucceededAt);
public record PaymentCollectionOptions(
    string Provider,
    IReadOnlyList<PaymentPartner> Partners,
    bool SupportsHostedCardCheckout);
public record ManualOrderPaymentResult(
    bool Success, string? Error, Guid? PaymentId = null, bool AccountingPending = false);

public class PaymentService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IPaymentGatewayFactory _gatewayFactory;
    private readonly BusinessMetrics _metrics;
    private readonly TenantPaymentAccountsService _accountsService;
    private readonly PaymentAccountingService? _accountingService;
    private readonly PlatformSubscriptionService? _platformSubscriptionService;
    private readonly ILogger<PaymentService>? _logger;
    private readonly EntityCreditTopUpService? _entityCreditTopUpService;
    private readonly BookingPaymentService? _bookingPaymentService;

    public PaymentService(
        AppDbContext db,
        ITenantContext tenantContext,
        IPaymentGatewayFactory gatewayFactory,
        BusinessMetrics metrics,
        TenantPaymentAccountsService accountsService,
        PaymentAccountingService? accountingService = null,
        PlatformSubscriptionService? platformSubscriptionService = null,
        ILogger<PaymentService>? logger = null,
        EntityCreditTopUpService? entityCreditTopUpService = null,
        BookingPaymentService? bookingPaymentService = null)
    {
        _db = db;
        _tenantContext = tenantContext;
        _gatewayFactory = gatewayFactory;
        _metrics = metrics;
        _accountsService = accountsService;
        _accountingService = accountingService;
        _platformSubscriptionService = platformSubscriptionService;
        _logger = logger;
        _entityCreditTopUpService = entityCreditTopUpService;
        _bookingPaymentService = bookingPaymentService;
    }

    public async Task<(bool Success, string? Error, CustomerPaymentStatusDto? Status)> RefreshPaymentStatusAsync(
        Guid paymentId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return (false, "No tenant resolved for this request.", null);

        var payment = await _db.Payments.FirstOrDefaultAsync(
            item => item.Id == paymentId && item.TenantId == tenantId, ct);
        if (payment is null)
            return (false, "Payment not found.", null);
        var timedOut = payment.Status == PaymentRecordStatus.Failed
            && PaymentReconciliationPolicy.IsTimedOut(payment.FailureReason);
        if (payment.Status != PaymentRecordStatus.Pending && !timedOut)
            return (true, null, new CustomerPaymentStatusDto(payment.Status.ToString(), payment.CreatedAt, payment.SucceededAt));
        if (string.IsNullOrWhiteSpace(payment.ProviderPaymentIntentId))
            return (false, "Payment has no provider transaction reference.", null);

        var gateway = Enum.TryParse<PaymentGatewayProvider>(payment.Provider, true, out var paymentProvider)
            ? await _gatewayFactory.GetPluggableGatewayAsync(tenantId, paymentProvider, ct)
                ?? new UnconfiguredPaymentGateway()
            : await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var providerStatus = await gateway.CheckTransactionStatusAsync(payment.ProviderPaymentIntentId, ct);
        if (providerStatus is null)
            return (false, "The provider could not determine the payment status. Try again later.", null);
        if (providerStatus.Status != PaymentCheckStatus.Pending)
        {
            var webhookResult = await ApplyWebhookEventAsync(new PaymentWebhookEvent(
                providerStatus.Status == PaymentCheckStatus.Succeeded
                    ? WebhookEventType.PaymentSucceeded
                    : WebhookEventType.PaymentFailed,
                payment.ProviderPaymentIntentId,
                tenantId,
                payment.OrderId,
                providerStatus.FailureReason,
                providerStatus.Status == PaymentCheckStatus.Succeeded ? "successful" : "failed"), ct);
            if (!webhookResult.Success)
                return (false, webhookResult.Error, null);
            if (providerStatus.Status == PaymentCheckStatus.Succeeded)
                await _accountsService.SyncBalancesAsync(tenantId, ct);
        }

        var current = await _db.Payments.AsNoTracking()
            .Where(item => item.Id == paymentId)
            .Select(item => new CustomerPaymentStatusDto(item.Status.ToString(), item.CreatedAt, item.SucceededAt))
            .FirstAsync(ct);
        return (true, null, current);
    }

    public async Task<WebhookProcessResult> FailExpiredPaymentAsync(
        Guid paymentId,
        string reason,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new WebhookProcessResult(false, "No tenant resolved for this request.");
        var payment = await _db.Payments.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == paymentId && item.Status == PaymentRecordStatus.Pending, ct);
        if (payment is null || string.IsNullOrWhiteSpace(payment.ProviderPaymentIntentId))
            return new WebhookProcessResult(true, null);
        return await ApplyWebhookEventAsync(new PaymentWebhookEvent(
            WebhookEventType.PaymentFailed,
            payment.ProviderPaymentIntentId,
            tenantId,
            payment.OrderId,
            reason,
            "expired"), ct);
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
    /// Collection requests use only the tenant's active collection
    /// provider (Eganow/Hubtel/Paystack); an unconfigured tenant fails
    /// closed. Platform subscription credentials are never a fallback.
    ///
    /// orderSplitId is optional: when supplied, this charges that
    /// split's Total instead of the whole order's, and the resulting
    /// Payment is tied to the split (see ApplyWebhookEventAsync for how
    /// success then flows back to both the split and, once every split
    /// is paid, the order).
    /// </summary>
    public Task<PaymentCollectionOptions?> GetCollectionOptionsAsync(CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return Task.FromResult<PaymentCollectionOptions?>(null);

        return GetCollectionOptionsAsync(tenantId, ct);
    }

    private async Task<PaymentCollectionOptions?> GetCollectionOptionsAsync(Guid tenantId, CancellationToken ct)
    {
        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var partners = (await gateway.GetPartnersAsync("GH0233", forPayout: false, ct))
            .Where(item => item.AccountType.Equals("momo", StringComparison.OrdinalIgnoreCase)
                || item.AccountType.Equals("card", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new PaymentCollectionOptions(
            gateway.GetType().Name.Replace("PaymentGateway", string.Empty),
            partners,
            gateway is PaystackPaymentGateway);
    }

    public Task<InitiatePaymentResult> InitiatePaymentAsync(Guid orderId, Guid? orderSplitId, CancellationToken ct) =>
        InitiatePaymentAsync(orderId, orderSplitId, (PaymentCollectionDetails?)null, null, ct);

    public Task<InitiatePaymentResult> InitiatePaymentAsync(
        Guid orderId, Guid? orderSplitId, EganowCollectionDetails? collectionDetails,
        Guid? customerAccountId, CancellationToken ct) =>
        InitiatePaymentAsync(
            orderId,
            orderSplitId,
            collectionDetails is null
                ? null
                : new PaymentCollectionDetails(
                    collectionDetails.PaypartnerCode,
                    collectionDetails.AccountNoOrCardNoOrMSISDN,
                    collectionDetails.AccountName,
                    collectionDetails.Email,
                    collectionDetails.Narration,
                    collectionDetails.ExpiryDateMonth,
                    collectionDetails.ExpiryDateYear,
                    collectionDetails.Cvv,
                    collectionDetails.TransactionId),
            customerAccountId,
            ct);

    public async Task<InitiatePaymentResult> InitiatePaymentAsync(
        Guid orderId, Guid? orderSplitId, PaymentCollectionDetails? collectionDetails,
        Guid? customerAccountId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new InitiatePaymentResult(false, "No tenant resolved for this request.", null);

        var tenantId = _tenantContext.TenantId.Value;

        var order = await _db.Set<Order>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return new InitiatePaymentResult(false, "Order not found.", null);
        if (customerAccountId.HasValue && order.CustomerAccountId != customerAccountId.Value)
            return new InitiatePaymentResult(false, "Order not found.", null);
        if (customerAccountId.HasValue && collectionDetails is not null)
        {
            var customerEmail = await _db.CustomerAccounts.AsNoTracking()
                .Where(item => item.Id == customerAccountId.Value && item.TenantId == tenantId)
                .Select(item => item.Email)
                .FirstOrDefaultAsync(ct);
            collectionDetails = collectionDetails with { Email = customerEmail };
        }

        if (order.PaymentStatus == PaymentStatus.Paid)
            return new InitiatePaymentResult(false, "Order is already paid.", null);

        var amount = order.Total;
        var venue = await _db.Set<Venue>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == order.VenueId, ct);
        var tenant = await _db.Set<Tenant>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        var configuredCurrency = !string.IsNullOrWhiteSpace(venue?.CurrencyCode)
            ? venue.CurrencyCode
            : tenant?.CurrencyCode;
        if (string.IsNullOrWhiteSpace(configuredCurrency))
            return new InitiatePaymentResult(false, "A currency must be configured for this tenant or venue.", null);

        var currency = configuredCurrency.Trim().ToUpperInvariant();
        if (!await _db.IsoCurrencies.AsNoTracking().AnyAsync(item => item.Code == currency, ct))
            return new InitiatePaymentResult(false, $"Currency '{currency}' is not a supported ISO currency.", null);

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
        if (collectionDetails is not null)
        {
            var channel = collectionDetails.Channel?.Trim().ToLowerInvariant();
            if (channel is not null
                && channel is not ("mobile_money" or "card"))
                return new InitiatePaymentResult(false, "Payment channel must be mobile_money or card.", null);
            if (channel is not null
                && !string.Equals(order.PaymentMethod, channel, StringComparison.OrdinalIgnoreCase))
                return new InitiatePaymentResult(false, "Collection channel must match the order's payment method.", null);

            var partners = await gateway.GetPartnersAsync("GH0233", forPayout: false, ct);
            var selectedPartner = partners.FirstOrDefault(item =>
                string.Equals(item.Code, collectionDetails.PartnerCode, StringComparison.OrdinalIgnoreCase));
            var isHostedCardCheckout = string.Equals(channel, "card", StringComparison.OrdinalIgnoreCase)
                && gateway is PaystackPaymentGateway
                && string.IsNullOrWhiteSpace(collectionDetails.PartnerCode);

            if (!isHostedCardCheckout)
            {
                if (selectedPartner is null
                    || (channel is not null
                        && !string.Equals(
                            selectedPartner.AccountType,
                            string.Equals(channel, "card", StringComparison.OrdinalIgnoreCase) ? "card" : "momo",
                            StringComparison.OrdinalIgnoreCase))
                    || (!selectedPartner.AccountType.Equals("card", StringComparison.OrdinalIgnoreCase)
                        && !selectedPartner.AccountType.Equals("momo", StringComparison.OrdinalIgnoreCase)))
                    return new InitiatePaymentResult(false, "Choose an active provider that matches the selected payment method.", null);
                if (string.IsNullOrWhiteSpace(collectionDetails.AccountNumber))
                    return new InitiatePaymentResult(false, "Enter the customer's payment account number.", null);
            }
            else if (string.IsNullOrWhiteSpace(collectionDetails.Email))
            {
                return new InitiatePaymentResult(false, "Enter the customer's email for secure card checkout.", null);
            }
        }

        if (gateway is EganowPaymentGateway && collectionDetails is not null)
        {
            if (venue is null || tenant is null)
                return new InitiatePaymentResult(false, "Tenant and venue details are required to create the Eganow transaction ID.", null);

            var transactionId = EganowTransactionIdGenerator.ForTenant(
                tenant.Name, venue.Name, EganowTransactionDirection.Collection, DateTimeOffset.UtcNow);
            while (await _db.Set<Payment>().AnyAsync(item => item.ProviderPaymentIntentId == transactionId, ct))
            {
                transactionId = EganowTransactionIdGenerator.ForTenant(
                    tenant.Name, venue.Name, EganowTransactionDirection.Collection, DateTimeOffset.UtcNow);
            }
            collectionDetails = collectionDetails with { TransactionId = transactionId };
        }
        else if (collectionDetails is not null && string.IsNullOrWhiteSpace(collectionDetails.TransactionId))
        {
            collectionDetails = collectionDetails with { TransactionId = Guid.NewGuid().ToString("N") };
        }
        var intentResult = await gateway.CreatePaymentIntentAsync(
            amount, currency, tenantId, orderId, collectionDetails, ct);
        if (!intentResult.Success)
            return new InitiatePaymentResult(false, intentResult.Error, null);
        if (string.IsNullOrWhiteSpace(intentResult.ProviderPaymentIntentId))
            return new InitiatePaymentResult(false, "Payment provider did not return a transaction reference.", null);

        var isImmediatelySuccessful = string.Equals(intentResult.Status, "successful", StringComparison.OrdinalIgnoreCase);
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
            PaymentMethod = order.PaymentMethod,
            Status = isImmediatelySuccessful ? PaymentRecordStatus.Succeeded : PaymentRecordStatus.Pending,
            CreatedAt = DateTimeOffset.UtcNow,
            SucceededAt = isImmediatelySuccessful ? DateTimeOffset.UtcNow : null
        };

        _db.Set<Payment>().Add(payment);
        await _db.SaveChangesAsync(ct);

        if (isImmediatelySuccessful)
            await ApplyWebhookEventAsync(new PaymentWebhookEvent(
                WebhookEventType.PaymentSucceeded, intentResult.ProviderPaymentIntentId!, tenantId, orderId, null, "successful"), ct);

        return new InitiatePaymentResult(
            true, null, intentResult.ClientSecret, payment.Id, intentResult.Status ?? "pending", intentResult.RedirectHtml);
    }

    public async Task<ManualOrderPaymentResult> RecordManualOrderPaymentAsync(
        Guid orderId,
        Guid? orderSplitId,
        Guid idempotencyKey,
        decimal amount,
        string paymentMethod,
        string? reference,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new ManualOrderPaymentResult(false, "No tenant resolved for this request.");
        if (idempotencyKey == Guid.Empty)
            return new ManualOrderPaymentResult(false, "A non-empty idempotency key is required.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            return new ManualOrderPaymentResult(false, "Payment amount must be positive and use no more than two decimal places.");

        var method = paymentMethod.Trim().ToLowerInvariant();
        if (method is not ("cash" or "bank_transfer"))
            return new ManualOrderPaymentResult(false, "Only received cash or a verified bank transfer can be recorded manually.");
        if (method == "bank_transfer" && string.IsNullOrWhiteSpace(reference))
            return new ManualOrderPaymentResult(false, "A bank reference is required to record a verified bank transfer.");
        if (reference?.Trim().Length > 120)
            return new ManualOrderPaymentResult(false, "Payment reference must be at most 120 characters.");

        Guid paymentId;
        await using (var transaction = await _db.Database.BeginTransactionAsync(ct))
        {
            var order = await _db.Orders
                .FromSqlInterpolated($"SELECT * FROM orders WHERE tenant_id = {tenantId} AND id = {orderId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            if (order is null)
                return new ManualOrderPaymentResult(false, "Order not found.");
            if (order.Status == OrderStatus.Cancelled)
                return new ManualOrderPaymentResult(false, "Cannot collect payment for a cancelled order.");

            var transactionReference = idempotencyKey.ToString("N");
            var existing = await _db.Payments.FirstOrDefaultAsync(payment =>
                payment.Provider == "manual" && payment.ProviderPaymentIntentId == transactionReference, ct);
            if (existing is not null)
            {
                if (existing.OrderId != orderId || existing.OrderSplitId != orderSplitId ||
                    existing.Amount != amount || !string.Equals(existing.PaymentMethod, method, StringComparison.Ordinal))
                    return new ManualOrderPaymentResult(false, "This idempotency key was already used for a different payment.");
                await transaction.CommitAsync(ct);
                return new ManualOrderPaymentResult(true, null, existing.Id);
            }

            decimal expectedAmount = order.Total;
            OrderSplit? split = null;
            if (orderSplitId is Guid splitId)
            {
                split = await _db.OrderSplits
                    .FirstOrDefaultAsync(item => item.Id == splitId && item.OrderId == order.Id, ct);
                if (split is null)
                    return new ManualOrderPaymentResult(false, "Payment split not found on this order.");
                if (split.PaymentStatus != SplitPaymentStatus.Unpaid)
                    return new ManualOrderPaymentResult(false, $"Payment split is already {split.PaymentStatus}.");
                expectedAmount = split.Total;
            }
            else if (order.PaymentStatus == PaymentStatus.Paid)
            {
                return new ManualOrderPaymentResult(false, "Order is already paid.");
            }

            if (decimal.Round(expectedAmount, 2) != amount)
                return new ManualOrderPaymentResult(false, "Recorded payment must match the full order or split balance.");

            if (await _db.Payments.AnyAsync(payment => payment.OrderId == orderId
                    && payment.OrderSplitId == orderSplitId
                    && (payment.Status == PaymentRecordStatus.Pending
                        || payment.Status == PaymentRecordStatus.Succeeded), ct))
                return new ManualOrderPaymentResult(false, "An active payment already exists for this order or split.");

            var venue = await _db.Venues.AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == order.VenueId, ct);
            var tenant = await _db.Set<Tenant>().AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == tenantId, ct);
            var currency = (venue?.CurrencyCode ?? tenant?.CurrencyCode)?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(currency)
                || !await _db.IsoCurrencies.AnyAsync(item => item.Code == currency, ct))
                return new ManualOrderPaymentResult(false, "A supported tenant or venue currency must be configured.");

            var payment = new Payment
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                OrderId = orderId,
                OrderSplitId = orderSplitId,
                Provider = "manual",
                ProviderPaymentIntentId = transactionReference,
                Amount = amount,
                Currency = currency,
                PaymentMethod = method,
                VerificationReference = reference?.Trim(),
                Status = PaymentRecordStatus.Succeeded,
                CreatedAt = DateTimeOffset.UtcNow,
                SucceededAt = DateTimeOffset.UtcNow
            };
            _db.Payments.Add(payment);
            paymentId = payment.Id;
            order.PaymentMethod = method;
            if (split is not null)
            {
                split.PaymentStatus = SplitPaymentStatus.Paid;
                var allSplitsPaid = await _db.OrderSplits.AsNoTracking()
                    .Where(item => item.OrderId == orderId)
                    .AllAsync(item => item.Id == split.Id || item.PaymentStatus == SplitPaymentStatus.Paid, ct);
                if (allSplitsPaid)
                    order.PaymentStatus = PaymentStatus.Paid;
            }
            else
            {
                order.PaymentStatus = PaymentStatus.Paid;
            }

            _db.PublishOutboxEvent(tenantId, "Payment.Succeeded", new { payment.Id, payment.OrderId, payment.OrderSplitId });
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        _metrics.PaymentSucceeded(tenantId);
        if (_accountingService is null)
            return new ManualOrderPaymentResult(true, null, paymentId, AccountingPending: true);

        var storedPayment = await _db.Payments.FirstAsync(item => item.Id == paymentId, ct);
        var journal = await _accountingService.CreateOrderPaymentJournalAsync(storedPayment, ct);
        if (!journal.Success)
        {
            _logger?.LogError("Manual payment {PaymentId} was received, but its Finance journal failed: {Error}", paymentId, journal.Error);
            return new ManualOrderPaymentResult(true, journal.Error, paymentId, AccountingPending: true);
        }

        return new ManualOrderPaymentResult(true, null, paymentId);
    }

    public async Task<(bool Success, string? Error, IReadOnlyList<EganowPartner> Partners)> GetCollectionPartnersAsync(
        Guid orderId, Guid customerAccountId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return (false, "No tenant resolved for this request.", Array.Empty<EganowPartner>());

        var order = await _db.Set<Order>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == orderId && item.CustomerAccountId == customerAccountId, ct);
        if (order is null)
            return (false, "Order not found.", Array.Empty<EganowPartner>());
        if (order.PaymentStatus == PaymentStatus.Paid)
            return (false, "Order is already paid.", Array.Empty<EganowPartner>());

        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
        return (true, null, partners
            .Where(item => item.AccountType is "card" or "momo")
            .Select(item => new EganowPartner(item.Code,
                item.AccountType.Equals("momo", StringComparison.OrdinalIgnoreCase) ? "MOMO" : "CARD",
                item.Name))
            .ToList());
    }

    public async Task<(bool Success, string? Error, IReadOnlyList<EganowPartner> Partners)> GetCollectionPartnersAsync(
        Guid orderId,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return (false, "No tenant resolved for this request.", Array.Empty<EganowPartner>());
        var orderExists = await _db.Set<Order>().AsNoTracking()
            .AnyAsync(item => item.Id == orderId && item.TenantId == tenantId
                && item.PaymentStatus != PaymentStatus.Paid, ct);
        if (!orderExists)
            return (false, "Unpaid order not found.", Array.Empty<EganowPartner>());

        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
        return (true, null, partners
            .Where(item => string.Equals(item.AccountType, "momo", StringComparison.OrdinalIgnoreCase))
            .Select(item => new EganowPartner(item.Code, "MOMO", item.Name))
            .ToList());
    }

    public async Task<CustomerPaymentStatusDto?> GetCustomerPaymentStatusAsync(
        Guid orderId, Guid customerAccountId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return null;

        var ownsOrder = await _db.Set<Order>().AsNoTracking()
            .AnyAsync(item => item.Id == orderId && item.CustomerAccountId == customerAccountId && item.TenantId == tenantId, ct);
        if (!ownsOrder)
            return null;

        return await _db.Set<Payment>().AsNoTracking()
            .Where(item => item.OrderId == orderId)
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => new CustomerPaymentStatusDto(item.Status.ToString(), item.CreatedAt, item.SucceededAt))
            .FirstOrDefaultAsync(ct);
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

        if (_entityCreditTopUpService is not null
            && await _entityCreditTopUpService.HandleWebhookAsync(webhookEvent, ct))
            return new WebhookProcessResult(true, null);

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
        var gateways = await _gatewayFactory.GetPluggableGatewaysAsync(tenantId, provider, ct);
        if (gateways.Count == 0)
            return new WebhookProcessResult(false, $"No {provider} configuration found for this tenant.");

        var verifiedGateways = new List<TenantPluggableGateway>();
        PaymentWebhookEvent? webhookEvent = null;
        foreach (var configuredGateway in gateways)
        {
            var candidate = configuredGateway.Gateway.VerifyAndParseWebhook(payload, signatureHeader);
            if (candidate is null)
                continue;
            verifiedGateways.Add(configuredGateway);
            webhookEvent ??= candidate;
        }
        if (verifiedGateways.Count == 0 || webhookEvent is null)
            return new WebhookProcessResult(false, "Invalid webhook signature or payload.");

        if (webhookEvent.TenantId != Guid.Empty && webhookEvent.TenantId != tenantId)
            return new WebhookProcessResult(false, "Webhook tenant does not match callback URL tenant.");

        ((TenantContext)_tenantContext).Set(tenantId, "payment-webhook");

        var providerName = provider.ToString().ToLowerInvariant();
        var payout = await _db.Set<TenantPaymentPayout>()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId
                && item.Provider == providerName
                && (item.TransactionId == webhookEvent.ProviderPaymentIntentId
                    || item.ProviderReference == webhookEvent.ProviderPaymentIntentId), ct);
        if (payout is not null)
        {
            var verifiedGateway = payout.GatewayConfigId.HasValue
                ? verifiedGateways.FirstOrDefault(item => item.ConfigId == payout.GatewayConfigId.Value)
                : verifiedGateways.FirstOrDefault(item => item.Purpose == "collection");
            if (verifiedGateway is null)
                return new WebhookProcessResult(false, "Payout webhook was signed with an unrelated gateway configuration.");
            if (webhookEvent.Type == WebhookEventType.Unknown)
                return new WebhookProcessResult(true, null);
            var timedOut = payout.Status == "failed"
                && PaymentReconciliationPolicy.IsTimedOut(payout.FailureReason);
            if (payout.Status != "pending" && !timedOut)
                return new WebhookProcessResult(true, null);

            var verifiedStatus = await verifiedGateway.Gateway.CheckPayoutStatusAsync(payout.TransactionId, ct);
            if (verifiedStatus is null || verifiedStatus.Status == PaymentCheckStatus.Pending)
                return new WebhookProcessResult(true, null);
            payout.Status = verifiedStatus.Status == PaymentCheckStatus.Succeeded ? "successful" : "failed";
            payout.FailureReason = payout.Status == "successful"
                ? null
                : verifiedStatus.FailureReason ?? webhookEvent.FailureReason;
            payout.CompletedAt = DateTimeOffset.UtcNow;
            payout.UpdatedAt = payout.CompletedAt.Value;
            await _db.SaveChangesAsync(ct);
            await _accountsService.UpdateSettlementStatusForPayoutAsync(
                payout.Id, payout.Status, payout.FailureReason, ct);
            var isSalaryPayout = payout.BeneficiaryId.HasValue
                && await _db.TenantPaymentBeneficiaries.AsNoTracking().AnyAsync(
                    item => item.TenantId == tenantId && item.Id == payout.BeneficiaryId.Value
                        && item.Category == "salary", ct);
            if (payout.Status == "successful" && !isSalaryPayout && _accountingService is not null)
            {
                var draft = await _accountingService.CreatePayoutDraftAsync(payout.Id, ct);
                if (!draft.Success)
                    _logger?.LogError("Could not create payout draft journal for {PayoutId}: {Error}", payout.Id, draft.Error);
            }
            return new WebhookProcessResult(true, null);
        }

        var subscriptionInvoice = await _db.PlatformSubscriptionInvoices
            .FirstOrDefaultAsync(item => item.TenantId == tenantId
                && item.Provider == providerName
                && item.PaymentReference == webhookEvent.ProviderPaymentIntentId
                && item.GatewayConfigId != null, ct);
        if (subscriptionInvoice is not null)
        {
            var verifiedGateway = subscriptionInvoice.GatewayConfigId is Guid gatewayConfigId
                ? verifiedGateways.FirstOrDefault(item =>
                    item.ConfigId == gatewayConfigId && item.Purpose == "third_party")
                : null;
            if (verifiedGateway is null)
                return new WebhookProcessResult(false, "Subscription payout webhook was signed with an unrelated gateway configuration.");
            if (_platformSubscriptionService is null)
                return new WebhookProcessResult(false, "Subscription payment reconciliation is unavailable.");
            if (webhookEvent.Type == WebhookEventType.Unknown)
                return new WebhookProcessResult(true, null);

            var payoutStatus = await verifiedGateway.Gateway.CheckPayoutStatusAsync(
                subscriptionInvoice.PaymentReference!, ct);
            if (payoutStatus is null || payoutStatus.Status == PaymentCheckStatus.Pending)
                return new WebhookProcessResult(true, null);

            ((TenantContext)_tenantContext).Set(tenantId, "subscription-payment-webhook");
            var handled = await _platformSubscriptionService.HandlePaymentWebhookAsync(
                subscriptionInvoice.PaymentReference!,
                subscriptionInvoice.Amount,
                payoutStatus.Status == PaymentCheckStatus.Succeeded ? "successful" : "failed",
                payoutStatus.FailureReason ?? webhookEvent.FailureReason,
                ct,
                subscriptionInvoice.GatewayConfigId);
            return new WebhookProcessResult(handled.Success, handled.Error);
        }

        var verifiedCollectionGateway = verifiedGateways.FirstOrDefault(item => item.Purpose == "collection");
        if (verifiedCollectionGateway is not null
            && _entityCreditTopUpService is not null
            && await _entityCreditTopUpService.TryHandlePluggableWebhookAsync(
                tenantId, provider, verifiedCollectionGateway.Gateway, webhookEvent, ct))
            return new WebhookProcessResult(true, null);

        var bookingAttempt = await _db.BookingPaymentAttempts
            .FirstOrDefaultAsync(item => item.TenantId == tenantId
                && item.Provider == providerName
                && item.ProviderPaymentIntentId == webhookEvent.ProviderPaymentIntentId, ct);
        if (bookingAttempt is not null)
        {
            if (verifiedCollectionGateway is null)
                return new WebhookProcessResult(false, "Collection credentials cannot authenticate booking webhooks.");
            if (_bookingPaymentService is null)
                return new WebhookProcessResult(false, "Booking payment reconciliation is unavailable.");
            if (webhookEvent.Type == WebhookEventType.Unknown)
                return new WebhookProcessResult(true, null);

            var bookingPaymentStatus = await verifiedCollectionGateway.Gateway.CheckTransactionStatusAsync(
                bookingAttempt.ProviderPaymentIntentId!, ct);
            if (bookingPaymentStatus is null || bookingPaymentStatus.Status == PaymentCheckStatus.Pending)
                return new WebhookProcessResult(true, null);
            var bookingResult = await _bookingPaymentService.HandlePaymentEventAsync(webhookEvent with
            {
                TenantId = tenantId,
                OrderId = bookingAttempt.Id,
                Type = bookingPaymentStatus.Status == PaymentCheckStatus.Succeeded
                    ? WebhookEventType.PaymentSucceeded
                    : WebhookEventType.PaymentFailed,
                FailureReason = bookingPaymentStatus.FailureReason ?? webhookEvent.FailureReason
            }, ct);
            return new WebhookProcessResult(bookingResult.Success, bookingResult.Error);
        }

        var payment = await _db.Set<Payment>()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId
                && item.Provider == provider.ToString()
                && item.ProviderPaymentIntentId == webhookEvent.ProviderPaymentIntentId, ct);
        if (payment is null)
            return new WebhookProcessResult(false, "No matching payment or payout record for this transaction.");
        if (verifiedCollectionGateway is null)
            return new WebhookProcessResult(false, "Third-party payment credentials cannot authenticate collection webhooks.");
        if (webhookEvent.Type == WebhookEventType.Unknown)
            return new WebhookProcessResult(true, null);

        var paymentStatus = await verifiedCollectionGateway.Gateway.CheckTransactionStatusAsync(payment.ProviderPaymentIntentId!, ct);
        if (paymentStatus is null || paymentStatus.Status == PaymentCheckStatus.Pending)
            return new WebhookProcessResult(true, null);
        webhookEvent = webhookEvent with
        {
            TenantId = tenantId,
            OrderId = payment.OrderId,
            Type = paymentStatus.Status == PaymentCheckStatus.Succeeded
                ? WebhookEventType.PaymentSucceeded
                : WebhookEventType.PaymentFailed,
            FailureReason = paymentStatus.FailureReason ?? webhookEvent.FailureReason
        };

        return await ApplyWebhookEventAsync(webhookEvent, ct);
    }

    private async Task<WebhookProcessResult> ApplyWebhookEventAsync(PaymentWebhookEvent webhookEvent, CancellationToken ct)
    {
        var bookingAttempt = await _db.BookingPaymentAttempts
            .FirstOrDefaultAsync(item => item.TenantId == webhookEvent.TenantId
                && item.ProviderPaymentIntentId == webhookEvent.ProviderPaymentIntentId, ct);
        if (bookingAttempt is not null)
        {
            if (_bookingPaymentService is null)
                return new WebhookProcessResult(false, "Booking payment reconciliation is unavailable.");
            var bookingResult = await _bookingPaymentService.HandlePaymentEventAsync(webhookEvent, ct);
            return new WebhookProcessResult(bookingResult.Success, bookingResult.Error);
        }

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
                payment.FailureReason = null;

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
        if (webhookEvent.Type == WebhookEventType.PaymentSucceeded && _accountingService is not null)
        {
            var journal = await _accountingService.CreateOrderPaymentJournalAsync(payment, ct);
            if (!journal.Success)
                _logger?.LogError("Could not account for successful order payment {PaymentId}: {Error}", payment.Id, journal.Error);
        }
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
        if (_tenantContext.TenantId is not Guid tenantId)
            return new RefundOperationResult(false, "No tenant resolved for this request.");

        var order = await _db.Orders
            .FirstOrDefaultAsync(item => item.Id == orderId && item.TenantId == tenantId, ct);
        if (order is null)
            return new RefundOperationResult(false, "Order not found.");
        if (await _db.OrderSplits.AnyAsync(item => item.OrderId == orderId && item.TenantId == tenantId, ct))
            return new RefundOperationResult(false, "This order has payment splits. Refund each paid split separately.");

        var succeededPayments = await _db.Set<Payment>()
            .Where(payment => payment.TenantId == tenantId
                && payment.OrderId == orderId
                && payment.OrderSplitId == null
                && payment.Status == PaymentRecordStatus.Succeeded)
            .ToListAsync(ct);
        if (succeededPayments.Count > 1)
            return new RefundOperationResult(false, "Multiple successful payments were found. Refund each payment separately.");
        var payment = succeededPayments.SingleOrDefault();

        if (payment is null || payment.ProviderPaymentIntentId is null)
            return new RefundOperationResult(false, "No succeeded payment found for this order.");
        if (string.Equals(payment.Provider, "manual", StringComparison.OrdinalIgnoreCase))
            return new RefundOperationResult(false, "This is a manually recorded payment. Record its refund manually.");

        // Check payout balance before processing refund (Eganow requirement)
        var balanceError = await _accountsService.ValidatePayoutBalanceAsync(tenantId, payment.Amount, ct);
        if (balanceError is not null)
            return new RefundOperationResult(false, balanceError);

        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var result = await gateway.RefundAsync(payment.ProviderPaymentIntentId, null, ct);
        if (!result.Success)
            return new RefundOperationResult(false, result.Error);

        payment.Status = PaymentRecordStatus.Refunded;
        payment.RefundedAt = DateTimeOffset.UtcNow;
        payment.RefundPaymentMethod = "provider";
        payment.RefundReference = payment.ProviderPaymentIntentId;

        order.PaymentStatus = PaymentStatus.Refunded;

        // Deduct from payout balance after successful refund
        var account = await _db.TenantPaymentAccounts.FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);
        if (account is not null)
        {
            account.PayoutBalance -= payment.Amount;
            if (account.PayoutAvailableBalance.HasValue)
                account.PayoutAvailableBalance -= payment.Amount;
            account.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        if (_accountingService is null)
            return new RefundOperationResult(true, "Refund completed; Finance journal requires reconciliation.", true);
        var draft = await _accountingService.CreateRefundDraftAsync(payment, order?.VenueId, ct);
        if (!draft.Success)
            _logger?.LogError("Could not create refund draft journal for payment {PaymentId}: {Error}", payment.Id, draft.Error);
        return new RefundOperationResult(true, draft.Error, !draft.Success);
    }

    /// <summary>
    /// Refunds one split's payment without touching sibling splits —
    /// the whole-order RefundAsync above assumes a single payment
    /// covers the entire order and would be the wrong tool once an
    /// order has been split into independently-paid checks.
    /// </summary>
    public async Task<RefundOperationResult> RefundSplitAsync(Guid orderSplitId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new RefundOperationResult(false, "No tenant resolved for this request.");

        var split = await _db.OrderSplits
            .FirstOrDefaultAsync(item => item.Id == orderSplitId && item.TenantId == tenantId, ct);
        if (split is null)
            return new RefundOperationResult(false, "Payment split not found.");
        var succeededPayments = await _db.Set<Payment>()
            .Where(item => item.TenantId == tenantId
                && item.OrderSplitId == orderSplitId
                && item.Status == PaymentRecordStatus.Succeeded)
            .ToListAsync(ct);
        if (succeededPayments.Count > 1)
            return new RefundOperationResult(false, "Multiple successful payments were found for this split. Refund each payment separately.");
        var payment = succeededPayments.SingleOrDefault();

        if (payment is null || payment.ProviderPaymentIntentId is null || payment.OrderId != split.OrderId)
            return new RefundOperationResult(false, "No succeeded payment found for this split.");
        if (string.Equals(payment.Provider, "manual", StringComparison.OrdinalIgnoreCase))
            return new RefundOperationResult(false, "This is a manually recorded payment. Record its refund manually.");

        var gateway = await _gatewayFactory.GetGatewayAsync(tenantId, ct);
        var result = await gateway.RefundAsync(payment.ProviderPaymentIntentId, null, ct);
        if (!result.Success)
            return new RefundOperationResult(false, result.Error);

        payment.Status = PaymentRecordStatus.Refunded;
        payment.RefundedAt = DateTimeOffset.UtcNow;
        payment.RefundPaymentMethod = "provider";
        payment.RefundReference = payment.ProviderPaymentIntentId;

        Order? refundOrder = null;
        split.PaymentStatus = SplitPaymentStatus.Refunded;

        // If the order itself had been marked Paid (every split
        // was Paid), one split refunding pulls it back to
        // Unpaid — "fully paid" is no longer a true statement
        // about the order once any part of that payment reverses.
        refundOrder = await _db.Set<Order>()
            .FirstOrDefaultAsync(item => item.Id == split.OrderId && item.TenantId == tenantId, ct);
        if (refundOrder?.PaymentStatus == PaymentStatus.Paid)
            refundOrder.PaymentStatus = PaymentStatus.Unpaid;

        await _db.SaveChangesAsync(ct);
        if (_accountingService is null)
            return new RefundOperationResult(true, "Refund completed; Finance journal requires reconciliation.", true);
        var draft = await _accountingService.CreateRefundDraftAsync(payment, refundOrder?.VenueId, ct);
        if (!draft.Success)
            _logger?.LogError("Could not create split refund draft journal for payment {PaymentId}: {Error}", payment.Id, draft.Error);
        return new RefundOperationResult(true, draft.Error, !draft.Success);
    }

    public async Task<RefundOperationResult> RecordManualRefundAsync(
        Guid paymentId,
        string refundMethod,
        string reference,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new RefundOperationResult(false, "No tenant resolved for this request.");
        var method = refundMethod?.Trim().ToLowerInvariant() ?? string.Empty;
        if (method is not ("cash" or "bank" or "bank_transfer"))
            return new RefundOperationResult(false, "Refund method must be cash or bank transfer.");
        var normalizedReference = reference?.Trim() ?? string.Empty;
        if (normalizedReference.Length is < 1 or > 120)
            return new RefundOperationResult(false, "Refund reference must contain 1 to 120 characters.");

        var payment = await _db.Payments.FirstOrDefaultAsync(item =>
            item.TenantId == tenantId && item.Id == paymentId, ct);
        if (payment is null)
            return new RefundOperationResult(false, "Payment not found.");
        if (payment.Status == PaymentRecordStatus.Refunded)
        {
            if (!string.Equals(payment.RefundPaymentMethod, method, StringComparison.Ordinal)
                || !string.Equals(payment.RefundReference, normalizedReference, StringComparison.Ordinal))
                return new RefundOperationResult(false, "This payment was already refunded with a different method or reference.");
        }
        else
        {
            if (payment.Status != PaymentRecordStatus.Succeeded)
                return new RefundOperationResult(false, $"Only succeeded payments can be refunded; this payment is {payment.Status}.");
            payment.Status = PaymentRecordStatus.Refunded;
            payment.RefundedAt = DateTimeOffset.UtcNow;
            payment.RefundPaymentMethod = method;
            payment.RefundReference = normalizedReference;

            var order = await _db.Orders.FirstOrDefaultAsync(item =>
                item.Id == payment.OrderId && item.TenantId == tenantId, ct);
            if (payment.OrderSplitId is Guid splitId)
            {
                var split = await _db.OrderSplits.FirstOrDefaultAsync(item =>
                    item.Id == splitId && item.TenantId == tenantId && item.OrderId == payment.OrderId, ct);
                if (split is null)
                    return new RefundOperationResult(false, "The paid order split was not found.");
                split.PaymentStatus = SplitPaymentStatus.Refunded;
                if (order?.PaymentStatus == PaymentStatus.Paid)
                    order.PaymentStatus = PaymentStatus.Unpaid;
            }
            else if (order is not null)
            {
                order.PaymentStatus = PaymentStatus.Refunded;
            }
            await _db.SaveChangesAsync(ct);
        }

        if (_accountingService is null)
            return new RefundOperationResult(true, "Manual refund recorded; Finance journal requires reconciliation.", true);
        var refundVenueId = await _db.Orders.AsNoTracking()
            .Where(item => item.Id == payment.OrderId && item.TenantId == tenantId)
            .Select(item => (Guid?)item.VenueId)
            .FirstOrDefaultAsync(ct);
        var journal = await _accountingService.CreateRefundDraftAsync(payment, refundVenueId, ct);
        if (!journal.Success)
            _logger?.LogError("Manual refund for payment {PaymentId} was recorded, but its Finance journal failed: {Error}", payment.Id, journal.Error);
        return new RefundOperationResult(true, journal.Error, !journal.Success);
    }
}
