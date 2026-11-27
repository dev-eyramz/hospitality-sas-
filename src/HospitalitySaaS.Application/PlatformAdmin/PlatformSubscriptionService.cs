using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace HospitalitySaaS.Application.PlatformAdmin;

// DTOs
public record SubscriptionPlanDto(
    Guid Id, string PlanKey, string DisplayName, string? Description,
    decimal MonthlyPrice, decimal? AnnualPrice, string Currency,
    int? MaxVenues, int? MaxStaff, IReadOnlyList<string>? ModuleKeys = null);

public record TenantSubscriptionDto(
    Guid Id, Guid TenantId, string TenantName, string Subdomain,
    string PlanKey, string PlanName, string Status, string BillingCycle,
    decimal Amount, string Currency,
    DateTimeOffset CurrentPeriodStart, DateTimeOffset CurrentPeriodEnd,
    DateTimeOffset? CancelledAt, DateTimeOffset? LastPaymentAt,
    string? TenantPaymentMethod, string? TenantPaymentPhone,
    DateTimeOffset CreatedAt);

public record SubscriptionInvoiceDto(
    Guid Id, Guid SubscriptionId, Guid TenantId,
    decimal Amount, string Currency, string Status,
    string? PaymentReference, string? PaymentMethod,
    string? FailureReason, DateTimeOffset DueDate,
    string Purpose, string PlanKey,
    DateTimeOffset? PaidAt, DateTimeOffset CreatedAt, string Provider = "eganow");

public record PlatformBillingConfigDto(
    Guid Id, string Provider, string? ApiBaseUrl, string ApiUsername, bool HasApiPassword, string MerchantCode,
    string? WebhookUrl, bool IsActive,
    bool StrictModuleEntitlementEnforcement, string EntitlementUiMode, string UsageBillingMode, bool PublicStorefrontBypass,
    DateTimeOffset UpdatedAt, bool HasPayoutApiPassword, bool HasPayoutXAuth,
    string? PayoutPartnerCode, string? PayoutAccountType, string? PayoutAccountName,
    string? PayoutAccountNumberMasked, string SettlementMode);

public record PlatformPayoutDto(
    Guid Id, Guid? SourceInvoiceId, string TransactionId, string Provider,
    string? ProviderReference, string? EganowReferenceNo, string PaypartnerCode,
    string AccountType, string AccountName, string AccountNumberMasked, decimal Amount,
    string Currency, string? Narration, string Status, string? FailureReason,
    string InitiatedBy, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

public record PlatformTransferDto(
    Guid Id, decimal Amount, string Currency, string? ProviderReference,
    string Status, string? FailureReason, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

public record PlatformManualPayoutRequest(Guid IdempotencyKey, decimal Amount, string? Narration, Guid SourceInvoiceId);
public record PlatformManualTransferRequest(decimal Amount);

public record CreateSubscriptionResult(
    bool Success, string? Error, Guid? SubscriptionId, string? Status, bool Conflict);

// Requests
public record CreateSubscriptionRequest(
    Guid TenantId, Guid PlanId, string BillingCycle,
    string PaymentMethod, string? PaymentPhone, string? PaymentNetwork);

public record UpdatePlatformBillingConfigRequest(
    string ApiBaseUrl, string ApiUsername, string? ApiPassword, string MerchantCode, string? WebhookUrl,
    bool? StrictModuleEntitlementEnforcement = null, string? EntitlementUiMode = null, string? UsageBillingMode = null, bool? PublicStorefrontBypass = null,
    string? PayoutApiUsername = null, string? PayoutApiPassword = null, string? PayoutXAuth = null,
    string? PayoutPartnerCode = null, string? PayoutAccountType = null, string? PayoutAccountName = null,
    string? PayoutAccountNumber = null, string? SettlementMode = null, string Provider = "eganow");

public record CreateSubscriptionPlanRequest(
    string PlanKey,
    string DisplayName,
    string? Description,
    decimal MonthlyPrice,
    decimal? AnnualPrice,
    string? Currency,
    int? MaxVenues,
    int? MaxStaff,
    int? SortOrder);

/// <summary>
/// Service for managing platform subscription billing. Handles plan
/// listing, tenant subscription creation/management, and the platform's
/// Eganow config for collecting subscription payments.
/// </summary>
public class PlatformSubscriptionService
{
    private const string CurrentSubscriptionIndexName = "uq_tenant_subscriptions_current";
    private const string UnrecognizedPayoutStatusFailureReason = "Eganow returned an unrecognized payout status.";
    private const string PendingPayoutStatusMessage = "Eganow returned an unrecognized payout status; confirmation is pending.";

    private enum ChargeStatus { Succeeded, Pending, Failed }

    private sealed record ChargeResult(ChargeStatus Status, string? Reference, string? Error);

    private readonly AppDbContext _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PlatformSubscriptionService> _logger;
    private readonly PlatformModuleBillingService? _moduleBillingService;
    private readonly IDataProtector _payoutAccountProtector;
    private readonly ITenantContext _tenantContext;
    private readonly IPaymentGatewayFactory? _paymentGatewayFactory;

    public PlatformSubscriptionService(
        AppDbContext db,
        IHttpClientFactory httpClientFactory,
        ILogger<PlatformSubscriptionService> logger,
        IDataProtectionProvider dataProtectionProvider,
        ITenantContext tenantContext,
        PlatformModuleBillingService? moduleBillingService = null,
        IPaymentGatewayFactory? paymentGatewayFactory = null)
    {
        _db = db;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _moduleBillingService = moduleBillingService;
        _payoutAccountProtector = dataProtectionProvider.CreateProtector("HospitalitySaaS.PlatformBilling.PayoutAccountNumber.v1");
        _tenantContext = tenantContext;
        _paymentGatewayFactory = paymentGatewayFactory;
    }

    // ── Plans ──────────────────────────────────────────────────────

    public async Task<List<SubscriptionPlanDto>> ListPlansAsync(CancellationToken ct)
    {
        var plans = await _db.PlatformSubscriptionPlans
            .Where(p => p.IsActive)
            .OrderBy(p => p.SortOrder)
            .ToListAsync(ct);
        var planIds = plans.Select(p => p.Id).ToList();
        var entitlements = await _db.PlatformPlanModuleEntitlements
            .Where(e => planIds.Contains(e.PlanId))
            .Join(_db.PlatformModules, e => e.ModuleId, m => m.Id, (e, m) => new { e.PlanId, m.ModuleKey })
            .ToListAsync(ct);
        var keysByPlan = entitlements.GroupBy(e => e.PlanId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.ModuleKey).Distinct().OrderBy(x => x).ToList());
        return plans.Select(p => new SubscriptionPlanDto(
            p.Id, p.PlanKey, p.DisplayName, p.Description,
            p.MonthlyPrice, p.AnnualPrice, p.Currency,
            p.MaxVenues, p.MaxStaff,
            keysByPlan.TryGetValue(p.Id, out var keys) ? keys : Array.Empty<string>())).ToList();
    }

    public async Task<(bool Success, string? Error, SubscriptionPlanDto? Plan)> CreatePlanAsync(
        CreateSubscriptionPlanRequest request, CancellationToken ct)
    {
        var planKey = request.PlanKey?.Trim().ToLowerInvariant();
        var displayName = request.DisplayName?.Trim();
        if (string.IsNullOrWhiteSpace(planKey))
            return (false, "Plan key is required.", null);
        if (string.IsNullOrWhiteSpace(displayName))
            return (false, "Display name is required.", null);
        if (request.MonthlyPrice < 0)
            return (false, "Monthly price must be zero or greater.", null);
        if (request.AnnualPrice is < 0)
            return (false, "Annual price must be zero or greater.", null);
        if (request.MaxVenues is < 1)
            return (false, "Max venues must be at least 1.", null);
        if (request.MaxStaff is < 1)
            return (false, "Max staff must be at least 1.", null);

        var exists = await _db.PlatformSubscriptionPlans
            .AnyAsync(p => p.PlanKey == planKey, ct);
        if (exists)
            return (false, "A plan with this key already exists.", null);

        var now = DateTimeOffset.UtcNow;
        var plan = new PlatformSubscriptionPlan
        {
            PlanKey = planKey,
            DisplayName = displayName,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            MonthlyPrice = request.MonthlyPrice,
            AnnualPrice = request.AnnualPrice,
            Currency = string.IsNullOrWhiteSpace(request.Currency) ? "GHS" : request.Currency.Trim().ToUpperInvariant(),
            MaxVenues = request.MaxVenues,
            MaxStaff = request.MaxStaff,
            IsActive = true,
            SortOrder = request.SortOrder ?? 0,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.PlatformSubscriptionPlans.Add(plan);
        await _db.SaveChangesAsync(ct);

        return (true, null, new SubscriptionPlanDto(
            plan.Id, plan.PlanKey, plan.DisplayName, plan.Description,
            plan.MonthlyPrice, plan.AnnualPrice, plan.Currency,
            plan.MaxVenues, plan.MaxStaff, Array.Empty<string>()));
    }

    // ── Tenant Subscriptions ───────────────────────────────────────

    public async Task<List<TenantSubscriptionDto>> ListSubscriptionsAsync(CancellationToken ct)
    {
        return await _db.TenantSubscriptions
            .Include(s => s.Plan)
            .Join(_db.Tenants, s => s.TenantId, t => t.Id, (s, t) => new { s, t })
            .OrderByDescending(x => x.s.CreatedAt)
            .Select(x => new TenantSubscriptionDto(
                x.s.Id, x.s.TenantId, x.t.Name, x.t.Subdomain,
                x.s.Plan!.PlanKey, x.s.Plan.DisplayName, x.s.Status, x.s.BillingCycle,
                x.s.Amount, x.s.Currency,
                x.s.CurrentPeriodStart, x.s.CurrentPeriodEnd,
                x.s.CancelledAt, x.s.LastPaymentAt,
                x.s.TenantPaymentMethod, x.s.TenantPaymentPhone,
                x.s.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<TenantSubscriptionDto?> GetSubscriptionAsync(Guid tenantId, CancellationToken ct)
    {
        return await _db.TenantSubscriptions
            .Include(s => s.Plan)
            .Join(_db.Tenants, s => s.TenantId, t => t.Id, (s, t) => new { s, t })
            .Where(x => x.s.TenantId == tenantId)
            .OrderByDescending(x => x.s.Status == "active")
            .ThenByDescending(x => x.s.Status == "pending")
            .ThenByDescending(x => x.s.CreatedAt)
            .Select(x => new TenantSubscriptionDto(
                x.s.Id, x.s.TenantId, x.t.Name, x.t.Subdomain,
                x.s.Plan!.PlanKey, x.s.Plan.DisplayName, x.s.Status, x.s.BillingCycle,
                x.s.Amount, x.s.Currency,
                x.s.CurrentPeriodStart, x.s.CurrentPeriodEnd,
                x.s.CancelledAt, x.s.LastPaymentAt,
                x.s.TenantPaymentMethod, x.s.TenantPaymentPhone,
                x.s.CreatedAt))
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Create a new subscription for a tenant. Charges the first payment
    /// via the platform's Eganow account.
    /// </summary>
    public async Task<CreateSubscriptionResult> CreateSubscriptionAsync(
        CreateSubscriptionRequest request, CancellationToken ct)
    {
        if (request.BillingCycle is not ("monthly" or "annual"))
            return new(false, "Billing cycle must be monthly or annual.", null, null, false);
        if (!string.Equals(request.PaymentMethod, "mobile_money", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(request.PaymentPhone)
            || string.IsNullOrWhiteSpace(request.PaymentNetwork))
            return new(false, "A mobile-money phone number and provider are required.", null, null, false);

        var existingStatus = await _db.TenantSubscriptions
            .Where(s => s.TenantId == request.TenantId
                && (s.Status == "active" || s.Status == "pending"))
            .Select(s => s.Status)
            .FirstOrDefaultAsync(ct);
        if (existingStatus == "active")
            return new(false, "Tenant already has an active subscription.", null, null, true);
        if (existingStatus == "pending")
            return new(false, "A subscription payment is already pending confirmation.", null, null, true);

        // Load the plan
        var plan = await _db.PlatformSubscriptionPlans
            .FirstOrDefaultAsync(p => p.Id == request.PlanId && p.IsActive, ct);
        if (plan is null)
            return new(false, "Plan not found or inactive.", null, null, false);

        // Determine amount based on billing cycle
        var amount = request.BillingCycle == "annual" ? plan.AnnualPrice : plan.MonthlyPrice;
        if (amount is null)
            return new(false, $"Annual billing not available for {plan.DisplayName}.", null, null, false);

        // Load platform billing config
        var billingConfig = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(c => c.IsActive, ct);
        if (billingConfig is null)
            return new(false, "Platform billing is not configured. Contact the platform administrator.", null, null, false);

        // Calculate billing period
        var now = DateTimeOffset.UtcNow;
        var periodEnd = request.BillingCycle == "annual"
            ? now.AddYears(1)
            : now.AddMonths(1);

        // Create subscription record
        var subscription = new TenantSubscription
        {
            TenantId = request.TenantId,
            PlanId = request.PlanId,
            Status = "pending",
            BillingCycle = request.BillingCycle,
            Amount = amount.Value,
            Currency = plan.Currency,
            CurrentPeriodStart = now,
            CurrentPeriodEnd = periodEnd,
            TenantPaymentMethod = request.PaymentMethod,
            TenantPaymentPhone = request.PaymentPhone,
            TenantPaymentNetwork = request.PaymentNetwork,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.TenantSubscriptions.Add(subscription);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsCurrentSubscriptionConflict(ex))
        {
            _db.Entry(subscription).State = EntityState.Detached;
            _logger.LogInformation("Concurrent subscription attempt rejected for tenant {TenantId}", request.TenantId);
            return new(false, "Another subscription or payment attempt is already in progress.", null, null, true);
        }

        // Create invoice
        var invoice = new PlatformSubscriptionInvoice
        {
            SubscriptionId = subscription.Id,
            TenantId = request.TenantId,
            Purpose = "initial",
            Amount = amount.Value,
            Currency = plan.Currency,
            Status = "pending",
            Provider = billingConfig.Provider.ToLowerInvariant(),
            PaymentMethod = request.PaymentMethod,
            PaymentPhone = request.PaymentPhone,
            DueDate = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.PlatformSubscriptionInvoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        await TryAddInvoiceLinesAsync(invoice, subscription, ct);

        // Attempt payment via Eganow
        var charge = await ChargeSubscriptionAsync(billingConfig, subscription, invoice, ct);

        if (charge.Status == ChargeStatus.Succeeded)
        {
            subscription.Status = "active";
            subscription.LastPaymentAt = now;
            subscription.LastPaymentReference = charge.Reference;
            subscription.NextPaymentAttempt = periodEnd.AddDays(-3); // 3 days before renewal
            subscription.UpdatedAt = now;

            invoice.Status = "paid";
            invoice.PaymentReference = charge.Reference;
            invoice.PaidAt = now;
            invoice.FailureReason = null;
            invoice.UpdatedAt = now;

            PublishPlatformSettlementEvent(invoice);
            await _db.SaveChangesAsync(ct);
            return new(true, null, subscription.Id, "active", false);
        }
        else if (charge.Status == ChargeStatus.Pending)
        {
            subscription.UpdatedAt = now;
            invoice.Status = "pending";
            invoice.PaymentReference = charge.Reference;
            invoice.FailureReason = null;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return new(true, null, subscription.Id, "pending", false);
        }
        else
        {
            subscription.Status = "payment_failed";
            subscription.UpdatedAt = now;

            invoice.Status = "failed";
            invoice.FailureReason = charge.Error;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return new(false, $"Payment failed: {charge.Error}", null, null, false);
        }
    }

    /// <summary>
    /// Process a subscription renewal payment.
    /// </summary>
    public async Task<(bool Success, string? Error, bool Pending)> ProcessRenewalAsync(Guid subscriptionId, CancellationToken ct)
    {
        var subscription = await _db.TenantSubscriptions
            .Include(s => s.Plan)
            .FirstOrDefaultAsync(s => s.Id == subscriptionId, ct);
        if (subscription is null)
            return (false, "Subscription not found", false);

        var isInitialPayment = subscription.LastPaymentAt is null;
        if (subscription.Status is not ("active" or "past_due" or "payment_failed")
            || (subscription.Status == "active" && isInitialPayment)
            || (subscription.Status == "payment_failed" && !isInitialPayment))
            return (false, "Subscription is not eligible for a payment retry", false);
        if (await _db.TenantSubscriptions.AnyAsync(s => s.TenantId == subscription.TenantId
                && s.Id != subscription.Id && (s.Status == "active" || s.Status == "pending"), ct))
            return (false, "Another active or pending subscription exists for this tenant", false);

        var billingConfig = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(c => c.IsActive, ct);
        if (billingConfig is null)
            return (false, "Platform billing is not configured", false);

        // Create renewal invoice
        var now = DateTimeOffset.UtcNow;
        var invoice = new PlatformSubscriptionInvoice
        {
            SubscriptionId = subscription.Id,
            TenantId = subscription.TenantId,
            Purpose = isInitialPayment ? "initial" : "renewal",
            Amount = subscription.Amount,
            Currency = subscription.Currency,
            Status = "pending",
            Provider = billingConfig.Provider.ToLowerInvariant(),
            PaymentMethod = subscription.TenantPaymentMethod,
            PaymentPhone = subscription.TenantPaymentPhone,
            DueDate = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.PlatformSubscriptionInvoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        await TryAddInvoiceLinesAsync(invoice, subscription, ct);

        var charge = await ChargeSubscriptionAsync(billingConfig, subscription, invoice, ct);

        if (charge.Status == ChargeStatus.Succeeded)
        {
            if (isInitialPayment)
            {
                subscription.CurrentPeriodStart = now;
                subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
                    ? now.AddYears(1)
                    : now.AddMonths(1);
            }
            else
            {
                subscription.CurrentPeriodStart = subscription.CurrentPeriodEnd;
                subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
                    ? subscription.CurrentPeriodEnd.AddYears(1)
                    : subscription.CurrentPeriodEnd.AddMonths(1);
            }
            subscription.LastPaymentAt = now;
            subscription.LastPaymentReference = charge.Reference;
            subscription.NextPaymentAttempt = subscription.CurrentPeriodEnd.AddDays(-3);
            subscription.Status = "active";
            subscription.UpdatedAt = now;

            invoice.Status = "paid";
            invoice.PaymentReference = charge.Reference;
            invoice.PaidAt = now;
            invoice.FailureReason = null;
            invoice.UpdatedAt = now;

            PublishPlatformSettlementEvent(invoice);
            await _db.SaveChangesAsync(ct);
            return (true, null, false);
        }
        else if (charge.Status == ChargeStatus.Pending)
        {
            invoice.Status = "pending";
            invoice.PaymentReference = charge.Reference;
            invoice.FailureReason = null;
            invoice.UpdatedAt = now;
            if (subscription.Status != "active")
                subscription.Status = "pending";
            subscription.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);
            return (true, "Subscription payment is pending confirmation.", true);
        }
        else
        {
            subscription.Status = isInitialPayment ? "payment_failed" : "past_due";
            subscription.UpdatedAt = now;

            invoice.Status = "failed";
            invoice.FailureReason = charge.Error;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return (false, charge.Error, false);
        }
    }

    /// <summary>
    /// Cancel a tenant's subscription.
    /// </summary>
    public async Task<(bool Success, string? Error)> CancelSubscriptionAsync(Guid subscriptionId, CancellationToken ct)
    {
        var subscription = await _db.TenantSubscriptions
            .FirstOrDefaultAsync(s => s.Id == subscriptionId, ct);
        if (subscription is null)
            return (false, "Subscription not found");

        var now = DateTimeOffset.UtcNow;
        subscription.Status = "cancelled";
        subscription.CancelledAt = now;
        subscription.UpdatedAt = now;

        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    // ── Platform Billing Config ────────────────────────────────────

    public async Task<PlatformBillingConfigDto?> GetBillingConfigAsync(CancellationToken ct)
    {
        var config = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(c => c.IsActive, ct);
        if (config is null) return null;

        string? payoutAccountNumberMasked = null;
        if (config.PayoutAccountNumberProtected is not null)
        {
            try
            {
                payoutAccountNumberMasked = MaskAccountNumber(
                    _payoutAccountProtector.Unprotect(config.PayoutAccountNumberProtected));
            }
            catch (CryptographicException ex)
            {
                _logger.LogError(ex, "Could not decrypt the saved platform payout account. Re-enter it in platform billing settings.");
            }
        }

        return new PlatformBillingConfigDto(
            config.Id, config.Provider, config.ApiBaseUrl, config.ApiUsername,
            !string.IsNullOrEmpty(config.ApiPassword),
            config.MerchantCode, config.WebhookUrl, config.IsActive,
            config.StrictModuleEntitlementEnforcement, config.EntitlementUiMode, config.UsageBillingMode, config.PublicStorefrontBypass,
            config.UpdatedAt,
            !string.IsNullOrEmpty(config.PayoutApiPassword), !string.IsNullOrEmpty(config.PayoutXAuth),
            config.PayoutPartnerCode, config.PayoutAccountType, config.PayoutAccountName,
            payoutAccountNumberMasked,
            config.SettlementMode);
    }

    public async Task<IReadOnlyList<EganowPartner>> GetPlatformPayoutPartnersAsync(CancellationToken ct)
    {
        var config = await _db.PlatformBillingConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IsActive, ct);
        if (config is null)
            throw new InvalidOperationException("Platform payment processing is not configured.");
        var partners = await CreatePlatformGateway(config).GetPartnersAsync("GH0233", true, ct);
        return partners.Where(item => item.AccountType is "bank" or "momo")
            .Select(item => new EganowPartner(item.Code,
                item.AccountType == "bank" ? "BANK" : "MOMO", item.Name))
            .ToList();
    }

    public async Task<AccountBalances?> GetPlatformPaymentBalancesAsync(CancellationToken ct)
    {
        var config = await _db.PlatformBillingConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IsActive, ct);
        return config is null ? null : await CreatePlatformGateway(config).GetAccountBalancesAsync(ct);
    }

    public async Task<(bool Success, string? Error, string? Status)> RefreshInvoiceStatusAsync(
        Guid invoiceId,
        CancellationToken ct)
    {
        var invoice = await _db.PlatformSubscriptionInvoices.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == invoiceId, ct);
        if (invoice is null)
            return (false, "Subscription invoice not found.", null);
        var timedOut = invoice.Status == "failed"
            && PaymentReconciliationPolicy.IsTimedOut(invoice.FailureReason);
        if (invoice.Status != "pending" && !timedOut)
            return (true, null, invoice.Status);
        if (string.IsNullOrWhiteSpace(invoice.PaymentReference))
            return (false, "Pending invoice has no provider transaction reference.", invoice.Status);

        var config = await _db.PlatformBillingConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Provider == invoice.Provider, ct);
        if (config is null)
            return (false, $"Platform {invoice.Provider} billing credentials are not configured.", invoice.Status);

        var providerResult = await CreatePlatformGateway(config)
            .CheckTransactionStatusAsync(invoice.PaymentReference, ct);
        if (providerResult is null)
        {
            if (invoice.Status == "pending"
                && PaymentReconciliationPolicy.HasTimedOut(invoice.CreatedAt, DateTimeOffset.UtcNow))
            {
                var timedOutResult = await HandlePaymentWebhookAsync(
                    invoice.PaymentReference, invoice.Amount, "failed",
                    PaymentReconciliationPolicy.TimedOutFailureReason, ct);
                if (!timedOutResult.Success)
                    return (false, timedOutResult.Error, invoice.Status);
                return (true, null, "failed");
            }
            if (timedOut)
                return (true, null, invoice.Status);
            return (false, $"{invoice.Provider} could not determine the invoice status. Try again later.", invoice.Status);
        }
        var status = providerResult.Status switch
        {
            PaymentCheckStatus.Succeeded => "successful",
            PaymentCheckStatus.Failed => "failed",
            _ => "pending"
        };
        var pastTimeout = PaymentReconciliationPolicy.HasTimedOut(invoice.CreatedAt, DateTimeOffset.UtcNow);
        if (status == "pending" && !pastTimeout)
            return (true, null, invoice.Status);
        if (status == "pending" && timedOut)
            return (true, null, invoice.Status);

        if (_tenantContext is not TenantContext tenantContext)
            return (false, "Tenant context cannot be established for invoice reconciliation.", invoice.Status);
        tenantContext.Set(invoice.TenantId, "platform-billing-reconcile");

        var failureReason = status == "pending"
            ? PaymentReconciliationPolicy.TimedOutFailureReason
            : providerResult.FailureReason;
        if (status == "pending")
            status = "failed";
        var handled = await HandlePaymentWebhookAsync(
            invoice.PaymentReference,
            invoice.Amount,
            status,
            failureReason,
            ct);
        if (!handled.Success)
            return (false, handled.Error, invoice.Status);

        var currentStatus = await _db.PlatformSubscriptionInvoices.AsNoTracking()
            .Where(item => item.Id == invoiceId)
            .Select(item => item.Status)
            .FirstAsync(ct);
        return (true, null, currentStatus);
    }

    public async Task<List<PlatformPayoutDto>> ListPlatformPayoutsAsync(int limit, CancellationToken ct)
    {
        var items = await _db.Set<PlatformPaymentPayout>().AsNoTracking()
            .OrderByDescending(item => item.CreatedAt)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(ct);
        return items.Select(ToPlatformPayoutDto).ToList();
    }

    public async Task<List<PlatformTransferDto>> ListPlatformTransfersAsync(int limit, CancellationToken ct)
    {
        var items = await _db.Set<PlatformAccountTransfer>().AsNoTracking()
            .OrderByDescending(item => item.CreatedAt)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(ct);
        return items.Select(ToPlatformTransferDto).ToList();
    }

    public async Task<(bool Success, string? Error, PlatformTransferDto? Transfer)> TransferPlatformFundsAsync(
        decimal amount, CancellationToken ct)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            return (false, "Transfer amount must be positive and no more than two decimal places.", null);
        var config = await _db.PlatformBillingConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IsActive, ct);
        if (config is null)
            return (false, "Platform payment processing is not configured.", null);

        var gateway = CreatePlatformGateway(config);
        if (!gateway.SupportsInternalTransfers)
            return (false, "The configured provider pays directly from its balance and does not support internal transfers.", null);
        var balances = await gateway.GetAccountBalancesAsync(ct);
        if (balances is null)
            return (false, $"Could not verify platform {config.Provider} balances.", null);
        var availableCollectionBalance = balances.CollectionAvailableBalance ?? balances.CollectionBalance;
        if (availableCollectionBalance < amount)
            return (false, $"Insufficient Collection balance. Available: {availableCollectionBalance:0.00} {balances.CollectionCurrency}.", null);
        if (!string.Equals(balances.CollectionCurrency, balances.PayoutCurrency, StringComparison.OrdinalIgnoreCase))
            return (false, "Platform Collection and Payout accounts must use the same currency.", null);

        var transfer = new PlatformAccountTransfer
        {
            Id = Guid.NewGuid(),
            Amount = amount,
            Currency = balances.CollectionCurrency,
            Status = "started",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.Set<PlatformAccountTransfer>().Add(transfer);
        await _db.SaveChangesAsync(ct);

        var result = await gateway.InternalTransferAsync(amount, "collection", "payout", ct);
        transfer.Status = result.Success ? "completed" : "failed";
        transfer.ProviderReference = result.ProviderReference;
        transfer.FailureReason = result.Error;
        transfer.CompletedAt = result.Success ? DateTimeOffset.UtcNow : null;
        transfer.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (result.Success, result.Error, ToPlatformTransferDto(transfer));
    }

    public async Task<(bool Success, string? Error, PlatformPayoutDto? Payout)> InitiatePlatformPayoutAsync(
        PlatformManualPayoutRequest request, string initiatedBy, Guid? sourceInvoiceId,
        Guid? sourceTenantId, CancellationToken ct)
    {
        if (request.IdempotencyKey == Guid.Empty)
            return (false, "A unique idempotency key is required.", null);
        if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount)
            return (false, "Payout amount must be positive and no more than two decimal places.", null);

        var existing = await _db.Set<PlatformPaymentPayout>()
            .FirstOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null)
        {
            if (existing.Amount != request.Amount
                || existing.SourceInvoiceId != (sourceInvoiceId ?? request.SourceInvoiceId)
                || !string.Equals(existing.Narration, request.Narration?.Trim(), StringComparison.Ordinal))
                return (false, "This idempotency key was already used for a different payout.", ToPlatformPayoutDto(existing));
            return (existing.Status is "pending" or "successful", null, ToPlatformPayoutDto(existing));
        }

        var selectedInvoiceId = sourceInvoiceId ?? request.SourceInvoiceId;
        if (selectedInvoiceId == Guid.Empty || sourceInvoiceId.HasValue && sourceInvoiceId.Value != request.SourceInvoiceId)
            return (false, "Select a valid paid subscription invoice for this payout.", null);
        var invoice = await _db.PlatformSubscriptionInvoices.AsNoTracking()
            .Include(item => item.Subscription)
            .ThenInclude(item => item!.Plan)
            .FirstOrDefaultAsync(item => item.Id == selectedInvoiceId && item.Status == "paid", ct);
        if (invoice?.Subscription?.Plan is null)
            return (false, "The selected source must be a paid invoice with an available subscription plan.", null);
        var alreadyReserved = await _db.Set<PlatformPaymentPayout>()
            .Where(item => item.SourceInvoiceId == selectedInvoiceId
                && (item.Status == "pending" || item.Status == "successful"
                    || item.Status == "failed" && item.FailureReason == UnrecognizedPayoutStatusFailureReason))
            .SumAsync(item => (decimal?)item.Amount, ct) ?? 0m;
        var remainingEligibleAmount = invoice.Amount - alreadyReserved;
        if (remainingEligibleAmount <= 0 || request.Amount > remainingEligibleAmount)
            return (false, $"Payout amount exceeds the source invoice's remaining eligible amount of {remainingEligibleAmount:0.00} {invoice.Currency}.", null);

        var config = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(item => item.Provider == invoice.Provider, ct);
        if (config is null || string.IsNullOrWhiteSpace(config.PayoutPartnerCode)
            || string.IsNullOrWhiteSpace(config.PayoutAccountType)
            || string.IsNullOrWhiteSpace(config.PayoutAccountName)
            || string.IsNullOrWhiteSpace(config.PayoutAccountNumberProtected))
            return (false, "Configure the platform bank or mobile-money beneficiary account first.", null);
        if (string.IsNullOrWhiteSpace(config.WebhookUrl))
            return (false, "A public HTTPS callback URL is required for platform payouts.", null);

        var gateway = CreatePlatformGateway(config);
        var balances = await gateway.GetAccountBalancesAsync(ct);
        if (balances is null)
            return (false, $"Could not verify the current platform {config.Provider} balances.", null);
        if (!string.Equals(balances.PayoutCurrency, invoice.Currency, StringComparison.OrdinalIgnoreCase))
            return (false, $"Source invoice currency {invoice.Currency} does not match platform Payout currency {balances.PayoutCurrency}.", null);
        var availablePayoutBalance = balances.PayoutAvailableBalance ?? balances.PayoutBalance;
        if (availablePayoutBalance < request.Amount)
            return (false, gateway.SupportsInternalTransfers
                ? $"Insufficient platform Payout balance. Available: {availablePayoutBalance:0.00} {balances.PayoutCurrency}. Transfer funds from Collection first."
                : $"Insufficient platform provider balance. Available: {availablePayoutBalance:0.00} {balances.PayoutCurrency}.", null);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var lockedInvoice = await _db.PlatformSubscriptionInvoices
            .FromSqlInterpolated($"SELECT * FROM platform_subscription_invoices WHERE id = {selectedInvoiceId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (lockedInvoice is null || lockedInvoice.Status != "paid")
            return (false, "The selected source invoice is no longer eligible for payout.", null);
        alreadyReserved = await _db.Set<PlatformPaymentPayout>()
            .Where(item => item.SourceInvoiceId == selectedInvoiceId
                && (item.Status == "pending" || item.Status == "successful"
                    || item.Status == "failed" && item.FailureReason == UnrecognizedPayoutStatusFailureReason))
            .SumAsync(item => (decimal?)item.Amount, ct) ?? 0m;
        remainingEligibleAmount = lockedInvoice.Amount - alreadyReserved;
        if (remainingEligibleAmount <= 0 || request.Amount > remainingEligibleAmount)
            return (false, $"Payout amount exceeds the source invoice's remaining eligible amount of {remainingEligibleAmount:0.00} {lockedInvoice.Currency}.", null);

        string accountNumber;
        try
        {
            accountNumber = _payoutAccountProtector.Unprotect(config.PayoutAccountNumberProtected);
        }
        catch (CryptographicException ex)
        {
            _logger.LogError(ex, "Could not decrypt the platform payout account for invoice {InvoiceId}", selectedInvoiceId);
            return (false, "The saved platform payout account cannot be decrypted. Re-enter the beneficiary account in platform billing settings.", null);
        }
        var productType = $"{invoice.Subscription.Plan.PlanKey}{invoice.Purpose}";
        var transactionId = config.Provider.Equals("eganow", StringComparison.OrdinalIgnoreCase)
            ? EganowTransactionIdGenerator.ForPlatform(productType, EganowTransactionDirection.Payout, DateTimeOffset.UtcNow)
            : Guid.NewGuid().ToString("N");
        while (await _db.Set<PlatformPaymentPayout>().AnyAsync(item => item.TransactionId == transactionId, ct))
        {
            transactionId = config.Provider.Equals("eganow", StringComparison.OrdinalIgnoreCase)
                ? EganowTransactionIdGenerator.ForPlatform(productType, EganowTransactionDirection.Payout, DateTimeOffset.UtcNow)
                : Guid.NewGuid().ToString("N");
        }
        var payout = new PlatformPaymentPayout
        {
            Id = Guid.NewGuid(),
            IdempotencyKey = request.IdempotencyKey,
            SourceInvoiceId = selectedInvoiceId,
            SourceTenantId = sourceTenantId ?? invoice.TenantId,
            TransactionId = transactionId,
            Provider = config.Provider.ToLowerInvariant(),
            PaypartnerCode = config.PayoutPartnerCode,
            AccountType = config.PayoutAccountType,
            AccountName = config.PayoutAccountName,
            AccountNumberMasked = MaskAccountNumber(accountNumber),
            Amount = request.Amount,
            Currency = balances.PayoutCurrency,
            Narration = request.Narration?.Trim(),
            Status = "pending",
            InitiatedBy = initiatedBy,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.Set<PlatformPaymentPayout>().Add(payout);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var result = await gateway.InitiatePayoutAsync(new GatewayPayoutRequest(
            payout.TransactionId, payout.PaypartnerCode, payout.AccountType, accountNumber, payout.AccountName,
            payout.Amount, payout.Currency, payout.Narration, config.WebhookUrl), ct);
        payout.ProviderReference = result.ProviderReference;
        payout.EganowReferenceNo = config.Provider.Equals("eganow", StringComparison.OrdinalIgnoreCase)
            ? result.ProviderReference
            : null;
        payout.Status = result.Status;
        payout.FailureReason = result.Status == "failed" ? result.Error : null;
        payout.UpdatedAt = DateTimeOffset.UtcNow;
        if (result.Status is "successful" or "failed" or "expired" or "cancelled")
            payout.CompletedAt = payout.UpdatedAt;
        await _db.SaveChangesAsync(ct);
        return result.Success
            ? (true, null, ToPlatformPayoutDto(payout))
            : (false, result.Error ?? $"{config.Provider} rejected the platform payout.", ToPlatformPayoutDto(payout));
    }

    public async Task<(bool Success, string? Error, PlatformPayoutDto? Payout)> RefreshPlatformPayoutAsync(
        Guid payoutId, CancellationToken ct)
    {
        var payout = await _db.Set<PlatformPaymentPayout>()
            .FirstOrDefaultAsync(item => item.Id == payoutId, ct);
        if (payout is null)
            return (false, "Platform payout not found.", null);
        var unresolvedInitialStatus = payout.Status == "failed"
            && payout.FailureReason == UnrecognizedPayoutStatusFailureReason;
        var timedOut = payout.Status == "failed"
            && PaymentReconciliationPolicy.IsTimedOut(payout.FailureReason);
        if (payout.Status != "pending" && !unresolvedInitialStatus && !timedOut)
            return (true, null, ToPlatformPayoutDto(payout));

        var config = await _db.PlatformBillingConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Provider == payout.Provider, ct);
        if (config is null)
            return (false, $"Platform {payout.Provider} credentials are not configured.", ToPlatformPayoutDto(payout));
        var status = await CreatePlatformGateway(config).CheckPayoutStatusAsync(payout.TransactionId, ct);
        if (status is null)
        {
            if ((payout.Status == "pending" || unresolvedInitialStatus)
                && PaymentReconciliationPolicy.HasTimedOut(payout.CreatedAt, DateTimeOffset.UtcNow))
            {
                payout.Status = "failed";
                payout.FailureReason = PaymentReconciliationPolicy.TimedOutFailureReason;
                payout.CompletedAt = DateTimeOffset.UtcNow;
                payout.UpdatedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
                return (true, null, ToPlatformPayoutDto(payout));
            }
            if (timedOut)
                return (true, null, ToPlatformPayoutDto(payout));
            if (payout.Status == "pending" && payout.FailureReason == PendingPayoutStatusMessage)
            {
                payout.FailureReason = null;
                payout.UpdatedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
            }
            return (false, $"{payout.Provider} could not determine the platform payout status.", ToPlatformPayoutDto(payout));
        }

        var pastTimeout = PaymentReconciliationPolicy.HasTimedOut(payout.CreatedAt, DateTimeOffset.UtcNow);
        if (status.Status != PaymentCheckStatus.Pending || unresolvedInitialStatus || timedOut || pastTimeout)
        {
            payout.Status = status.Status switch
            {
                PaymentCheckStatus.Succeeded => "successful",
                PaymentCheckStatus.Failed => "failed",
                _ when pastTimeout => "failed",
                _ => "pending"
            };
            payout.FailureReason = status.Status == PaymentCheckStatus.Failed
                ? status.FailureReason
                : payout.Status == "failed" ? PaymentReconciliationPolicy.TimedOutFailureReason : null;
            payout.CompletedAt = payout.Status is "successful" or "failed" ? DateTimeOffset.UtcNow : null;
            payout.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
        else if (payout.FailureReason == PendingPayoutStatusMessage)
        {
            payout.FailureReason = null;
            payout.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
        return (true, null, ToPlatformPayoutDto(payout));
    }

    public async Task ProcessAutomaticPlatformSettlementAsync(Guid invoiceId, CancellationToken ct)
    {
        var invoice = await _db.PlatformSubscriptionInvoices.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == invoiceId && item.Status == "paid", ct);
        if (invoice is null)
            return;

        var config = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(item => item.Provider == invoice.Provider, ct);
        if (config?.SettlementMode != "immediate")
            return;
        var gateway = CreatePlatformGateway(config);
        if (!gateway.SupportsInternalTransfers)
        {
            var directPayout = await InitiatePlatformPayoutAsync(
                new PlatformManualPayoutRequest(invoice.Id, invoice.Amount,
                    $"Platform subscription invoice {invoice.Id:N}", invoice.Id),
                "automatic", invoice.Id, invoice.TenantId, ct);
            if (!directPayout.Success && directPayout.Payout is null)
                _logger.LogError("Automatic platform settlement failed for invoice {InvoiceId}: {Error}", invoice.Id, directPayout.Error);
            return;
        }

        var transfer = await _db.Set<PlatformAccountTransfer>()
            .FirstOrDefaultAsync(item => item.SourceInvoiceId == invoiceId, ct);
        var transferCreated = false;
        if (transfer is null)
        {
            transfer = new PlatformAccountTransfer
            {
                Id = Guid.NewGuid(),
                SourceInvoiceId = invoiceId,
                Amount = invoice.Amount,
                Currency = invoice.Currency,
                Status = "started",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _db.Set<PlatformAccountTransfer>().Add(transfer);
            try
            {
                await _db.SaveChangesAsync(ct);
                transferCreated = true;
            }
            catch (DbUpdateException)
            {
                _db.Entry(transfer).State = EntityState.Detached;
                transfer = await _db.Set<PlatformAccountTransfer>()
                    .FirstOrDefaultAsync(item => item.SourceInvoiceId == invoiceId, ct);
            }
        }
        if (transfer is null || transfer.Status == "started" && !transferCreated || transfer.Status == "failed")
            return;

        if (transfer.Status == "started")
        {
            var balances = await gateway.GetAccountBalancesAsync(ct);
            if (balances is null
                || (balances.CollectionAvailableBalance ?? balances.CollectionBalance) < invoice.Amount
                || !string.Equals(balances.CollectionCurrency, invoice.Currency, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(balances.PayoutCurrency, invoice.Currency, StringComparison.OrdinalIgnoreCase))
            {
                transfer.Status = "failed";
                transfer.FailureReason = "Platform collection balance or currency did not cover this subscription payment.";
                transfer.UpdatedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
                return;
            }

            var transferResult = await gateway.InternalTransferAsync(invoice.Amount, "collection", "payout", ct);
            transfer.Status = transferResult.Success ? "completed" : "failed";
            transfer.ProviderReference = transferResult.ProviderReference;
            transfer.FailureReason = transferResult.Error;
            transfer.CompletedAt = transferResult.Success ? DateTimeOffset.UtcNow : null;
            transfer.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (!transferResult.Success)
                return;
        }

        var payout = await InitiatePlatformPayoutAsync(
            new PlatformManualPayoutRequest(invoice.Id, invoice.Amount, $"Platform subscription invoice {invoice.Id:N}", invoice.Id),
            "automatic", invoice.Id, invoice.TenantId, ct);
        if (!payout.Success && payout.Payout is null)
            _logger.LogError("Automatic platform settlement failed for invoice {InvoiceId}: {Error}", invoice.Id, payout.Error);
    }

    public async Task<(bool Success, string? Error, IReadOnlyList<EganowPartner> Partners)> GetCollectionPartnersAsync(
        CancellationToken ct)
    {
        var config = await _db.PlatformBillingConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.IsActive, ct);
        if (config is null)
            return (false, "Platform payment processing is not configured.", Array.Empty<EganowPartner>());

        var gateway = CreatePlatformGateway(config);
        var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
        return (true, null, partners
            .Where(item => string.Equals(item.AccountType, "momo", StringComparison.OrdinalIgnoreCase))
            .Select(item => new EganowPartner(item.Code, "MOMO", item.Name))
            .ToList());
    }

    public async Task<(bool Success, string? Error)> UpsertBillingConfigAsync(
        UpdatePlatformBillingConfigRequest request, CancellationToken ct)
    {
        if (!Enum.TryParse<PaymentGatewayProvider>(request.Provider, true, out var provider))
            return (false, $"Unknown payment provider '{request.Provider}'.");
        var providerName = provider.ToString().ToLowerInvariant();
        var configKey = $"{providerName}_platform";
        var existing = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(c => c.ConfigKey == configKey, ct);
        var currentActive = await _db.PlatformBillingConfigs.AsNoTracking()
            .FirstOrDefaultAsync(c => c.IsActive, ct);
        string? apiBaseUrl = null;
        if (provider == PaymentGatewayProvider.Eganow
            && !TryNormalizeEganowBaseUrl(request.ApiBaseUrl, out apiBaseUrl))
            return (false, "A production HTTPS Eganow API base URL is required.");

        var apiUsername = string.IsNullOrWhiteSpace(request.ApiUsername)
            ? existing?.ApiUsername ?? string.Empty
            : request.ApiUsername.Trim();
        var apiPassword = string.IsNullOrWhiteSpace(request.ApiPassword)
            ? existing?.ApiPassword
            : request.ApiPassword;
        var merchantCode = string.IsNullOrWhiteSpace(request.MerchantCode)
            ? existing?.MerchantCode ?? string.Empty
            : request.MerchantCode.Trim();
        if (provider is PaymentGatewayProvider.Eganow or PaymentGatewayProvider.Hubtel
            && (string.IsNullOrWhiteSpace(apiUsername) || string.IsNullOrWhiteSpace(apiPassword)))
            return (false, $"{provider} requires its API ID and API key.");
        if (provider is PaymentGatewayProvider.Eganow or PaymentGatewayProvider.Hubtel
            && string.IsNullOrWhiteSpace(merchantCode))
            return (false, $"{provider} requires its collection account number.");
        if (provider == PaymentGatewayProvider.Paystack && string.IsNullOrWhiteSpace(apiPassword))
            return (false, "Paystack requires a secret key.");
        if (string.IsNullOrWhiteSpace(request.WebhookUrl)
            || !Uri.TryCreate(request.WebhookUrl, UriKind.Absolute, out var webhookUri)
            || webhookUri.Scheme != Uri.UriSchemeHttps)
            return (false, "A public HTTPS callback URL is required.");

        var settlementMode = string.IsNullOrWhiteSpace(request.SettlementMode)
            ? existing?.SettlementMode ?? currentActive?.SettlementMode ?? "accumulate"
            : request.SettlementMode.Trim().ToLowerInvariant();
        if (settlementMode is not ("immediate" or "accumulate"))
            return (false, "Settlement mode must be immediate or accumulate.");

        static string NormalizeUiMode(string? mode) => string.Equals(mode, "lock", StringComparison.OrdinalIgnoreCase) ? "lock" : "hide";
        static string NormalizeUsageMode(string? mode) => string.Equals(mode, "bill_overage", StringComparison.OrdinalIgnoreCase) ? "tracked_only" : "tracked_only"; // bill_overage reserved; not charged in this pass
        existing ??= new PlatformBillingConfig
        {
            ConfigKey = configKey,
            Provider = providerName,
            StrictModuleEntitlementEnforcement = currentActive?.StrictModuleEntitlementEnforcement ?? false,
            EntitlementUiMode = currentActive?.EntitlementUiMode ?? "hide",
            UsageBillingMode = currentActive?.UsageBillingMode ?? "tracked_only",
            PublicStorefrontBypass = currentActive?.PublicStorefrontBypass ?? true,
            SettlementMode = settlementMode,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var isNew = existing.Id == Guid.Empty;
        existing.Provider = providerName;
        existing.ConfigKey = configKey;
        existing.ApiBaseUrl = apiBaseUrl;
        existing.ApiUsername = apiUsername;
        if (apiPassword is not null)
            existing.ApiPassword = apiPassword;
        existing.MerchantCode = merchantCode;
        existing.WebhookUrl = request.WebhookUrl.Trim();
        if (request.StrictModuleEntitlementEnforcement.HasValue)
            existing.StrictModuleEntitlementEnforcement = request.StrictModuleEntitlementEnforcement.Value;
        if (!string.IsNullOrWhiteSpace(request.EntitlementUiMode))
            existing.EntitlementUiMode = NormalizeUiMode(request.EntitlementUiMode);
        if (!string.IsNullOrWhiteSpace(request.UsageBillingMode))
            existing.UsageBillingMode = NormalizeUsageMode(request.UsageBillingMode);
        if (request.PublicStorefrontBypass.HasValue)
            existing.PublicStorefrontBypass = request.PublicStorefrontBypass.Value;
        if (!string.IsNullOrWhiteSpace(request.PayoutApiUsername))
            existing.PayoutApiUsername = request.PayoutApiUsername.Trim();
        if (!string.IsNullOrWhiteSpace(request.PayoutApiPassword))
            existing.PayoutApiPassword = request.PayoutApiPassword;
        if (!string.IsNullOrWhiteSpace(request.PayoutXAuth))
            existing.PayoutXAuth = request.PayoutXAuth.Trim();
        if (!string.IsNullOrWhiteSpace(request.PayoutPartnerCode))
            existing.PayoutPartnerCode = request.PayoutPartnerCode.Trim();
        if (!string.IsNullOrWhiteSpace(request.PayoutAccountType))
            existing.PayoutAccountType = request.PayoutAccountType.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(request.PayoutAccountName))
            existing.PayoutAccountName = request.PayoutAccountName.Trim();
        if (!string.IsNullOrWhiteSpace(request.PayoutAccountNumber))
            existing.PayoutAccountNumberProtected = _payoutAccountProtector.Protect(request.PayoutAccountNumber.Trim());
        existing.SettlementMode = settlementMode;
        existing.IsActive = true;
        existing.UpdatedAt = DateTimeOffset.UtcNow;

        if (isNew)
        {
            existing.Id = Guid.NewGuid();
            _db.PlatformBillingConfigs.Add(existing);
        }

        var otherActiveConfigs = await _db.PlatformBillingConfigs
            .Where(item => item.Provider != providerName && item.IsActive)
            .ToListAsync(ct);
        foreach (var other in otherActiveConfigs)
            other.IsActive = false;

        var gateway = CreatePlatformGateway(existing);
        if (existing is not null)
        {
            var hasDestination = !string.IsNullOrWhiteSpace(existing.PayoutPartnerCode)
                && existing.PayoutAccountType is "bank" or "momo"
                && !string.IsNullOrWhiteSpace(existing.PayoutAccountName)
                && !string.IsNullOrWhiteSpace(existing.PayoutAccountNumberProtected);
            if (settlementMode == "immediate" && !hasDestination)
                return (false, "Immediate settlement requires a payout partner, bank or mobile-money destination, account holder, and account number.");

            if (existing.PayoutAccountType is not null && existing.PayoutAccountType is not ("bank" or "momo"))
                return (false, "Payout destination type must be bank or momo.");
            if (!string.IsNullOrWhiteSpace(existing.PayoutPartnerCode))
            {
                var payoutPartners = await gateway.GetPartnersAsync("GH0233", true, ct);
                if (!payoutPartners.Any(item =>
                    string.Equals(item.Code, existing.PayoutPartnerCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(item.AccountType, existing.PayoutAccountType, StringComparison.OrdinalIgnoreCase)))
                    return (false, "Selected platform payout partner does not match the saved bank or mobile-money account type.");
            }
        }

        await _db.SaveChangesAsync(ct);
        PlatformModuleBillingService.InvalidateEntitlementCache();
        return (true, null);
    }

    private static bool TryNormalizeEganowBaseUrl(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || uri.AbsolutePath != "/"
            || uri.Host.Contains("sandbox", StringComparison.OrdinalIgnoreCase))
            return false;
        normalized = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        return true;
    }

    private IPaymentGateway CreatePlatformGateway(PlatformBillingConfig config)
    {
        if (!Enum.TryParse<PaymentGatewayProvider>(config.Provider, true, out var provider))
            throw new InvalidOperationException($"Unknown platform payment provider '{config.Provider}'.");
        var gatewayConfig = new PluggableGatewayConfig(
            config.Id,
            config.ApiUsername,
            config.ApiPassword,
            config.MerchantCode,
            config.WebhookUrl,
            config.ApiBaseUrl,
            config.PayoutApiUsername,
            config.PayoutApiPassword,
            config.PayoutXAuth);
        if (_paymentGatewayFactory is not null)
            return _paymentGatewayFactory.CreateGateway(provider, gatewayConfig);
        if (provider == PaymentGatewayProvider.Eganow)
            return new EganowPaymentGateway(gatewayConfig, _httpClientFactory.CreateClient("EganowGateway"));
        throw new InvalidOperationException("The provider-neutral payment gateway factory is not available.");
    }

    private string MaskAccountNumber(string accountNumber) =>
        accountNumber.Length <= 4 ? new string('*', accountNumber.Length) : $"****{accountNumber[^4..]}";

    // ── Invoices ───────────────────────────────────────────────────

    public async Task<List<SubscriptionInvoiceDto>> ListInvoicesAsync(Guid? tenantId, CancellationToken ct)
    {
        var query = _db.PlatformSubscriptionInvoices.AsQueryable();
        if (tenantId.HasValue)
            query = query.Where(i => i.TenantId == tenantId.Value);

        return await query
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => new SubscriptionInvoiceDto(
                i.Id, i.SubscriptionId, i.TenantId,
                i.Amount, i.Currency, i.Status,
                i.PaymentReference, i.PaymentMethod,
                i.FailureReason, i.DueDate, i.Purpose, i.Subscription!.Plan!.PlanKey,
                i.PaidAt, i.CreatedAt, i.Provider))
            .ToListAsync(ct);
    }

    // ── Webhook Handling ───────────────────────────────────────────

    public async Task<(bool Success, string? Error, string? Status)> HandleProviderWebhookAsync(
        PaymentGatewayProvider provider, string payload, string signatureHeader, CancellationToken ct)
    {
        var providerName = provider.ToString().ToLowerInvariant();
        var config = await _db.PlatformBillingConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Provider == providerName, ct);
        if (config is null)
            return (false, $"Platform {provider} credentials are not configured.", null);

        var gateway = CreatePlatformGateway(config);
        var webhookEvent = gateway.VerifyAndParseWebhook(payload, signatureHeader);
        if (webhookEvent is null)
            return (false, "Invalid payment webhook signature or payload.", null);
        if (webhookEvent.Type == WebhookEventType.Unknown)
            return (true, null, "ignored");

        var payout = await _db.Set<PlatformPaymentPayout>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Provider == providerName
                && (item.TransactionId == webhookEvent.ProviderPaymentIntentId
                    || item.ProviderReference == webhookEvent.ProviderPaymentIntentId), ct);
        var amount = TryReadWebhookAmount(payload, provider);
        if (payout is not null)
        {
            var statusCheck = await gateway.CheckPayoutStatusAsync(payout.TransactionId, ct);
            if (statusCheck is null || statusCheck.Status == PaymentCheckStatus.Pending)
                return (true, null, "pending");
            var status = statusCheck.Status == PaymentCheckStatus.Succeeded ? "successful" : "failed";
            var result = await HandlePaymentWebhookAsync(
                payout.TransactionId, amount, status,
                statusCheck.FailureReason ?? webhookEvent.FailureReason, ct);
            return (result.Success, result.Error, status);
        }

        var invoice = await _db.PlatformSubscriptionInvoices.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Provider == providerName
                && item.PaymentReference == webhookEvent.ProviderPaymentIntentId, ct);
        if (invoice is null)
            return (false, "No matching platform invoice or payout was found for this webhook.", null);
        var paymentStatus = await gateway.CheckTransactionStatusAsync(invoice.PaymentReference!, ct);
        if (paymentStatus is null || paymentStatus.Status == PaymentCheckStatus.Pending)
            return (true, null, "pending");
        var normalizedStatus = paymentStatus.Status == PaymentCheckStatus.Succeeded ? "successful" : "failed";
        var handled = await HandlePaymentWebhookAsync(
            invoice.PaymentReference!, amount, normalizedStatus,
            paymentStatus.FailureReason ?? webhookEvent.FailureReason, ct);
        return (handled.Success, handled.Error, normalizedStatus);
    }

    public async Task<bool> IsEganowSubscriptionWebhookAuthenticatedAsync(string? suppliedCredential, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(suppliedCredential))
            return false;

        var credentials = await _db.PlatformBillingConfigs.AsNoTracking()
            .Where(config => config.ConfigKey == "eganow_platform" && config.IsActive)
            .Select(config => new { config.MerchantCode, config.PayoutXAuth })
            .FirstOrDefaultAsync(ct);
        var supplied = Encoding.UTF8.GetBytes(suppliedCredential);
        return credentials is not null
            && (FixedTimeCredentialEquals(supplied, credentials.MerchantCode)
                || FixedTimeCredentialEquals(supplied, credentials.PayoutXAuth));
    }

    /// <summary>
    /// Handle an authenticated Eganow callback after checking its exact
    /// reference and amount against the stored invoice.
    /// </summary>
    public async Task<(bool Success, string? Error)> HandlePaymentWebhookAsync(
        string transactionRef, decimal? amount, string status, string? failureReason, CancellationToken ct)
    {
        var normalizedStatus = status.Trim().ToLowerInvariant();
        var isSuccess = normalizedStatus is "successful" or "02";
        var isFailure = normalizedStatus is "failed" or "expired" or "cancelled" or "03";
        var isPending = normalizedStatus is "pending" or "authentication_in_progress" or "01";
        if (!isSuccess && !isFailure && !isPending)
            return (false, "Unrecognized payment status.");
        if (string.IsNullOrWhiteSpace(transactionRef))
            return (false, "Payment reference is required.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var invoice = await _db.PlatformSubscriptionInvoices
            .FromSqlInterpolated($"SELECT * FROM platform_subscription_invoices WHERE payment_reference = {transactionRef} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (invoice is null)
        {
            var payout = await _db.Set<PlatformPaymentPayout>()
                .FromSqlInterpolated($"SELECT * FROM platform_payment_payouts WHERE transaction_id = {transactionRef} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            if (payout is null)
                return (false, "Invoice or platform payout not found for webhook.");
            if (amount.HasValue && payout.Amount != amount.Value)
                return (false, "Payout webhook amount does not match the recorded payout.");
            var timedOut = payout.Status == "failed"
                && PaymentReconciliationPolicy.IsTimedOut(payout.FailureReason);
            if (payout.Status is "successful" or "failed" or "expired" or "cancelled" && !timedOut)
            {
                await transaction.CommitAsync(ct);
                return (true, null);
            }
            if (isPending)
            {
                await transaction.CommitAsync(ct);
                return (true, null);
            }
            payout.Status = isSuccess ? "successful" : normalizedStatus is "expired" or "cancelled" ? normalizedStatus : "failed";
            payout.FailureReason = isSuccess ? null : failureReason ?? normalizedStatus;
            payout.CompletedAt = DateTimeOffset.UtcNow;
            payout.UpdatedAt = payout.CompletedAt.Value;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return (true, null);
        }
        if (amount.HasValue && invoice.Amount != amount.Value)
            return (false, "Webhook amount does not match the invoice.");

        var invoiceTimedOut = invoice.Status == "failed"
            && PaymentReconciliationPolicy.IsTimedOut(invoice.FailureReason);
        if (invoice.Status == "paid" || invoice.Status == "failed" && isFailure && !invoiceTimedOut)
        {
            await transaction.CommitAsync(ct);
            return (true, null);
        }
        if (isPending)
        {
            await transaction.CommitAsync(ct);
            return (invoice.Status == "pending", invoice.Status == "pending" ? null : "Invoice is no longer pending.");
        }
        if (invoice.Status is not ("pending" or "failed"))
            return (false, "Invoice is not awaiting payment confirmation.");

        var subscription = await _db.TenantSubscriptions
            .FirstOrDefaultAsync(s => s.Id == invoice.SubscriptionId, ct);
        if (subscription is null)
            return (false, "Subscription not found");

        if (isSuccess)
        {
            var competingCurrentSubscription = await _db.TenantSubscriptions
                .AnyAsync(s => s.TenantId == subscription.TenantId
                    && s.Id != subscription.Id
                    && (s.Status == "active" || s.Status == "pending"), ct);
            if (competingCurrentSubscription)
                return (false, "Another active or pending subscription exists for this tenant.");
        }

        var now = DateTimeOffset.UtcNow;
        if (isSuccess)
        {
            invoice.Status = "paid";
            invoice.PaidAt = now;
            invoice.FailureReason = null;
            invoice.UpdatedAt = now;

            if (invoice.Purpose == "renewal")
            {
                subscription.CurrentPeriodStart = subscription.CurrentPeriodEnd;
                subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
                    ? subscription.CurrentPeriodEnd.AddYears(1)
                    : subscription.CurrentPeriodEnd.AddMonths(1);
                subscription.NextPaymentAttempt = subscription.CurrentPeriodEnd.AddDays(-3);
            }
            else if (subscription.LastPaymentAt is null)
            {
                subscription.CurrentPeriodStart = now;
                subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
                    ? now.AddYears(1)
                    : now.AddMonths(1);
                subscription.NextPaymentAttempt = subscription.CurrentPeriodEnd.AddDays(-3);
            }
            subscription.Status = "active";
            subscription.LastPaymentAt = now;
            subscription.LastPaymentReference = invoice.PaymentReference;
            subscription.UpdatedAt = now;
            PublishPlatformSettlementEvent(invoice);
        }
        else
        {
            invoice.Status = "failed";
            invoice.FailureReason = failureReason;
            invoice.UpdatedAt = now;

            subscription.Status = invoice.Purpose == "initial" ? "payment_failed" : "past_due";
            subscription.UpdatedAt = now;
        }

        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (IsCurrentSubscriptionConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            _logger.LogInformation("Concurrent subscription update rejected for tenant {TenantId}", subscription.TenantId);
            return (false, "Another active or pending subscription exists for this tenant.");
        }
        return (true, null);
    }

    private void PublishPlatformSettlementEvent(PlatformSubscriptionInvoice invoice)
    {
        if (_tenantContext is not TenantContext tenantContext)
            throw new InvalidOperationException("Tenant context implementation does not support platform settlement events.");
        tenantContext.Set(invoice.TenantId, "platform-subscription-settlement");
        _db.PublishOutboxEvent(invoice.TenantId, "PlatformSubscription.Payment.Succeeded", new { invoiceId = invoice.Id });
    }

    private static bool FixedTimeCredentialEquals(byte[] supplied, string? expectedCredential)
    {
        if (string.IsNullOrWhiteSpace(expectedCredential))
            return false;
        var expected = Encoding.UTF8.GetBytes(expectedCredential);
        return expected.Length == supplied.Length && CryptographicOperations.FixedTimeEquals(expected, supplied);
    }

    private static decimal? TryReadWebhookAmount(string payload, PaymentGatewayProvider provider)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var data = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("data", out var dataElement)
                && dataElement.ValueKind == JsonValueKind.Object
                    ? dataElement
                    : root;
            foreach (var name in new[] { "amount", "Amount" })
            {
                if (!data.TryGetProperty(name, out var value))
                    continue;
                decimal amount;
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out amount))
                    return provider == PaymentGatewayProvider.Paystack ? amount / 100m : amount;
                if (value.ValueKind == JsonValueKind.String
                    && decimal.TryParse(value.GetString(), System.Globalization.NumberStyles.Number,
                        System.Globalization.CultureInfo.InvariantCulture, out amount))
                    return provider == PaymentGatewayProvider.Paystack ? amount / 100m : amount;
            }
        }
        catch (JsonException)
        {
            return null;
        }
        return null;
    }

    private static PlatformPayoutDto ToPlatformPayoutDto(PlatformPaymentPayout payout) => new(
        payout.Id, payout.SourceInvoiceId, payout.TransactionId, payout.Provider,
        payout.ProviderReference, payout.EganowReferenceNo, payout.PaypartnerCode,
        payout.AccountType, payout.AccountName, payout.AccountNumberMasked, payout.Amount,
        payout.Currency, payout.Narration, payout.Status, payout.FailureReason,
        payout.InitiatedBy, payout.CreatedAt, payout.CompletedAt);

    private static PlatformTransferDto ToPlatformTransferDto(PlatformAccountTransfer transfer) => new(
        transfer.Id, transfer.Amount, transfer.Currency, transfer.ProviderReference,
        transfer.Status, transfer.FailureReason, transfer.CreatedAt, transfer.CompletedAt);

    // ── Private Helpers ────────────────────────────────────────────

    private async Task TryAddInvoiceLinesAsync(PlatformSubscriptionInvoice invoice, TenantSubscription subscription, CancellationToken ct)
    {
        if (_moduleBillingService == null) return;
        try
        {
            var lines = await _moduleBillingService.BuildInvoiceLinesAsync(invoice, subscription, ct);
            if (lines.Count == 0) return;
            _db.PlatformSubscriptionInvoiceLines.AddRange(lines);
            await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to build invoice lines for invoice {InvoiceId}", invoice.Id);
        }
    }

    private async Task<ChargeResult> ChargeSubscriptionAsync(
        PlatformBillingConfig billingConfig,
        TenantSubscription subscription,
        PlatformSubscriptionInvoice invoice,
        CancellationToken ct)
    {
        var planKey = await _db.PlatformSubscriptionPlans.AsNoTracking()
            .Where(item => item.Id == subscription.PlanId)
            .Select(item => item.PlanKey)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(planKey))
            return new(ChargeStatus.Failed, null, "Subscription plan was not found.");
        var productType = $"{planKey}{invoice.Purpose}";
        var transactionRef = billingConfig.Provider.Equals("eganow", StringComparison.OrdinalIgnoreCase)
            ? EganowTransactionIdGenerator.ForPlatform(productType, EganowTransactionDirection.Collection, DateTimeOffset.UtcNow)
            : Guid.NewGuid().ToString("N");
        while (await _db.PlatformSubscriptionInvoices.AnyAsync(item => item.PaymentReference == transactionRef, ct))
        {
            transactionRef = billingConfig.Provider.Equals("eganow", StringComparison.OrdinalIgnoreCase)
                ? EganowTransactionIdGenerator.ForPlatform(productType, EganowTransactionDirection.Collection, DateTimeOffset.UtcNow)
                : Guid.NewGuid().ToString("N");
        }
        try
        {
            invoice.PaymentReference = transactionRef;
            invoice.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);

            var gateway = CreatePlatformGateway(billingConfig);
            var partnerCode = subscription.TenantPaymentNetwork?.Trim();
            var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
            if (string.IsNullOrWhiteSpace(partnerCode)
                || !partners.Any(partner =>
                    string.Equals(partner.Code, partnerCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(partner.AccountType, "momo", StringComparison.OrdinalIgnoreCase)))
                return new(ChargeStatus.Failed, null, $"Select an active mobile-money partner from {billingConfig.Provider}.");

            var tenantBillingEmail = await _db.Tenants.AsNoTracking()
                .Where(item => item.Id == subscription.TenantId)
                .Select(item => item.BillingEmail)
                .FirstOrDefaultAsync(ct);

            var result = await gateway.CreatePaymentIntentAsync(
                subscription.Amount, subscription.Currency, billingConfig.Id, invoice.Id,
                new EganowCollectionDetails(
                    partnerCode, subscription.TenantPaymentPhone ?? string.Empty, null,
                    $"Subscription: {subscription.BillingCycle} plan",
                    TransactionId: transactionRef, PerformKycBeforeCollection: true, Email: tenantBillingEmail),
                ct);
            if (!result.Success)
                return new(ChargeStatus.Failed, null, result.Error ?? "Payment was rejected by the provider.");

            return result.Status?.ToLowerInvariant() switch
            {
                "successful" => new(ChargeStatus.Succeeded, result.ProviderPaymentIntentId ?? transactionRef, null),
                "pending" or "authentication_in_progress" =>
                    new(ChargeStatus.Pending, result.ProviderPaymentIntentId ?? transactionRef, result.Error),
                _ => new(ChargeStatus.Failed, null, "Payment provider returned an invalid collection status.")
            };
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Error charging subscription {SubscriptionId}", subscription.Id);
            return new(ChargeStatus.Failed, null, "Payment provider is temporarily unreachable. Please try again later.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Payment provider timed out for subscription {SubscriptionId}", subscription.Id);
            return new(ChargeStatus.Failed, null, "Payment provider did not respond in time. Please try again later.");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Invalid response from payment provider for subscription {SubscriptionId}", subscription.Id);
            return new(ChargeStatus.Failed, null, "Payment provider returned an invalid response.");
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Invalid Eganow collection configuration for subscription {SubscriptionId}", subscription.Id);
            return new(ChargeStatus.Failed, null, "Payment provider returned an invalid response.");
        }
    }

    private static bool IsCurrentSubscriptionConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: CurrentSubscriptionIndexName
        };

}
