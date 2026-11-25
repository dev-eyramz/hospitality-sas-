using System.Net.Http.Json;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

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
    DateTimeOffset? PaidAt, DateTimeOffset CreatedAt);

public record PlatformBillingConfigDto(
    Guid Id, string Provider, string ApiUsername, string MerchantCode,
    string? WebhookUrl, bool IsActive,
    bool StrictModuleEntitlementEnforcement, string EntitlementUiMode, string UsageBillingMode, bool PublicStorefrontBypass,
    DateTimeOffset UpdatedAt);

// Requests
public record CreateSubscriptionRequest(
    Guid TenantId, Guid PlanId, string BillingCycle,
    string PaymentMethod, string? PaymentPhone, string? PaymentNetwork);

public record UpdatePlatformBillingConfigRequest(
    string ApiUsername, string ApiPassword, string MerchantCode, string? WebhookUrl,
    bool? StrictModuleEntitlementEnforcement = null, string? EntitlementUiMode = null, string? UsageBillingMode = null, bool? PublicStorefrontBypass = null);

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
    private readonly AppDbContext _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PlatformSubscriptionService> _logger;
    private readonly PlatformModuleBillingService? _moduleBillingService;

    public PlatformSubscriptionService(
        AppDbContext db,
        IHttpClientFactory httpClientFactory,
        ILogger<PlatformSubscriptionService> logger,
        PlatformModuleBillingService? moduleBillingService = null)
    {
        _db = db;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _moduleBillingService = moduleBillingService;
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
    public async Task<(bool Success, string? Error, Guid? SubscriptionId)> CreateSubscriptionAsync(
        CreateSubscriptionRequest request, CancellationToken ct)
    {
        // Check if tenant already has an active subscription
        var existing = await _db.TenantSubscriptions
            .Where(s => s.TenantId == request.TenantId && s.Status == "active")
            .AnyAsync(ct);
        if (existing)
            return (false, "Tenant already has an active subscription", null);

        // Load the plan
        var plan = await _db.PlatformSubscriptionPlans
            .FirstOrDefaultAsync(p => p.Id == request.PlanId && p.IsActive, ct);
        if (plan is null)
            return (false, "Plan not found or inactive", null);

        // Determine amount based on billing cycle
        var amount = request.BillingCycle == "annual" ? plan.AnnualPrice : plan.MonthlyPrice;
        if (amount is null)
            return (false, $"Annual billing not available for {plan.DisplayName}", null);

        // Load platform billing config
        var billingConfig = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(c => c.IsActive, ct);
        if (billingConfig is null)
            return (false, "Platform billing is not configured. Contact the platform administrator.", null);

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
        await _db.SaveChangesAsync(ct);

        // Create invoice
        var invoice = new PlatformSubscriptionInvoice
        {
            SubscriptionId = subscription.Id,
            TenantId = request.TenantId,
            Amount = amount.Value,
            Currency = plan.Currency,
            Status = "pending",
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
        var (paymentSuccess, reference, error) = await ChargeSubscriptionAsync(
            billingConfig, subscription, invoice, ct);

        if (paymentSuccess)
        {
            subscription.Status = "active";
            subscription.LastPaymentAt = now;
            subscription.LastPaymentReference = reference;
            subscription.NextPaymentAttempt = periodEnd.AddDays(-3); // 3 days before renewal
            subscription.UpdatedAt = now;

            invoice.Status = "paid";
            invoice.PaymentReference = reference;
            invoice.PaidAt = now;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return (true, null, subscription.Id);
        }
        else
        {
            subscription.Status = "past_due";
            subscription.UpdatedAt = now;

            invoice.Status = "failed";
            invoice.FailureReason = error;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return (false, $"Payment failed: {error}", null);
        }
    }

    /// <summary>
    /// Process a subscription renewal payment.
    /// </summary>
    public async Task<(bool Success, string? Error)> ProcessRenewalAsync(Guid subscriptionId, CancellationToken ct)
    {
        var subscription = await _db.TenantSubscriptions
            .Include(s => s.Plan)
            .FirstOrDefaultAsync(s => s.Id == subscriptionId, ct);
        if (subscription is null)
            return (false, "Subscription not found");

        if (subscription.Status != "active")
            return (false, "Subscription is not active");

        var billingConfig = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(c => c.IsActive, ct);
        if (billingConfig is null)
            return (false, "Platform billing is not configured");

        // Create renewal invoice
        var now = DateTimeOffset.UtcNow;
        var invoice = new PlatformSubscriptionInvoice
        {
            SubscriptionId = subscription.Id,
            TenantId = subscription.TenantId,
            Amount = subscription.Amount,
            Currency = subscription.Currency,
            Status = "pending",
            PaymentMethod = subscription.TenantPaymentMethod,
            PaymentPhone = subscription.TenantPaymentPhone,
            DueDate = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.PlatformSubscriptionInvoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        await TryAddInvoiceLinesAsync(invoice, subscription, ct);

        var (paymentSuccess, reference, error) = await ChargeSubscriptionAsync(
            billingConfig, subscription, invoice, ct);

        if (paymentSuccess)
        {
            // Extend subscription period
            var newPeriodEnd = subscription.BillingCycle == "annual"
                ? subscription.CurrentPeriodEnd.AddYears(1)
                : subscription.CurrentPeriodEnd.AddMonths(1);

            subscription.CurrentPeriodStart = subscription.CurrentPeriodEnd;
            subscription.CurrentPeriodEnd = newPeriodEnd;
            subscription.LastPaymentAt = now;
            subscription.LastPaymentReference = reference;
            subscription.NextPaymentAttempt = newPeriodEnd.AddDays(-3);
            subscription.UpdatedAt = now;

            invoice.Status = "paid";
            invoice.PaymentReference = reference;
            invoice.PaidAt = now;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return (true, null);
        }
        else
        {
            subscription.Status = "past_due";
            subscription.UpdatedAt = now;

            invoice.Status = "failed";
            invoice.FailureReason = error;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return (false, error);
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

        return new PlatformBillingConfigDto(
            config.Id, config.Provider, config.ApiUsername,
            config.MerchantCode, config.WebhookUrl, config.IsActive,
            config.StrictModuleEntitlementEnforcement, config.EntitlementUiMode, config.UsageBillingMode, config.PublicStorefrontBypass,
            config.UpdatedAt);
    }

    public async Task<(bool Success, string? Error)> UpsertBillingConfigAsync(
        UpdatePlatformBillingConfigRequest request, CancellationToken ct)
    {
        var existing = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(c => c.ConfigKey == "eganow_platform", ct);

        static string NormalizeUiMode(string? mode) => string.Equals(mode, "lock", StringComparison.OrdinalIgnoreCase) ? "lock" : "hide";
        static string NormalizeUsageMode(string? mode) => string.Equals(mode, "bill_overage", StringComparison.OrdinalIgnoreCase) ? "tracked_only" : "tracked_only"; // bill_overage reserved; not charged in this pass
        if (existing is not null)
        {
            existing.ApiUsername = request.ApiUsername;
            existing.ApiPassword = request.ApiPassword;
            existing.MerchantCode = request.MerchantCode;
            existing.WebhookUrl = request.WebhookUrl;
            if (request.StrictModuleEntitlementEnforcement.HasValue) existing.StrictModuleEntitlementEnforcement = request.StrictModuleEntitlementEnforcement.Value;
            if (!string.IsNullOrWhiteSpace(request.EntitlementUiMode)) existing.EntitlementUiMode = NormalizeUiMode(request.EntitlementUiMode);
            if (!string.IsNullOrWhiteSpace(request.UsageBillingMode)) existing.UsageBillingMode = NormalizeUsageMode(request.UsageBillingMode);
            if (request.PublicStorefrontBypass.HasValue) existing.PublicStorefrontBypass = request.PublicStorefrontBypass.Value;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            existing = new PlatformBillingConfig
            {
                ConfigKey = "eganow_platform",
                Provider = "eganow",
                ApiUsername = request.ApiUsername,
                ApiPassword = request.ApiPassword,
                MerchantCode = request.MerchantCode,
                WebhookUrl = request.WebhookUrl,
                IsActive = true,
                StrictModuleEntitlementEnforcement = request.StrictModuleEntitlementEnforcement ?? false,
                EntitlementUiMode = NormalizeUiMode(request.EntitlementUiMode),
                UsageBillingMode = NormalizeUsageMode(request.UsageBillingMode),
                PublicStorefrontBypass = request.PublicStorefrontBypass ?? true,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _db.PlatformBillingConfigs.Add(existing);
        }

        await _db.SaveChangesAsync(ct);
        PlatformModuleBillingService.InvalidateEntitlementCache();
        return (true, null);
    }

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
                i.FailureReason, i.DueDate, i.PaidAt, i.CreatedAt))
            .ToListAsync(ct);
    }

    // ── Webhook Handling ───────────────────────────────────────────

    /// <summary>
    /// Handle payment webhook callback from Eganow. Updates subscription
    /// and invoice status based on payment result.
    /// </summary>
    public async Task<(bool Success, string? Error)> HandlePaymentWebhookAsync(
        string transactionRef, bool success, string? failureReason, CancellationToken ct)
    {
        var invoice = await _db.PlatformSubscriptionInvoices
            .FirstOrDefaultAsync(i => i.PaymentReference == transactionRef, ct);
        if (invoice is null)
        {
            // Try finding by subscription reference pattern
            invoice = await _db.PlatformSubscriptionInvoices
                .FirstOrDefaultAsync(i => i.Status == "pending" &&
                    i.PaymentReference != null &&
                    transactionRef.Contains(i.SubscriptionId.ToString()), ct);
        }

        if (invoice is null)
            return (false, "Invoice not found for webhook");

        var subscription = await _db.TenantSubscriptions
            .FirstOrDefaultAsync(s => s.Id == invoice.SubscriptionId, ct);
        if (subscription is null)
            return (false, "Subscription not found");

        var now = DateTimeOffset.UtcNow;
        if (success)
        {
            invoice.Status = "paid";
            invoice.PaidAt = now;
            invoice.UpdatedAt = now;

            subscription.Status = "active";
            subscription.LastPaymentAt = now;
            subscription.LastPaymentReference = invoice.PaymentReference;
            subscription.UpdatedAt = now;
        }
        else
        {
            invoice.Status = "failed";
            invoice.FailureReason = failureReason;
            invoice.UpdatedAt = now;

            subscription.Status = "past_due";
            subscription.UpdatedAt = now;
        }

        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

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

    private async Task<(bool Success, string? Reference, string? Error)> ChargeSubscriptionAsync(
        PlatformBillingConfig billingConfig,
        TenantSubscription subscription,
        PlatformSubscriptionInvoice invoice,
        CancellationToken ct)
    {
        try
        {
            // Build Eganow payment request using platform credentials
            var client = _httpClientFactory.CreateClient("EganowGateway");

            // Step 1: Get auth token
            var basicAuth = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes($"{billingConfig.ApiUsername}:{billingConfig.ApiPassword}"));
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", basicAuth);

            var authContent = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("username", billingConfig.ApiUsername),
                new KeyValuePair<string, string>("password", billingConfig.ApiPassword)
            });
            var authResponse = await client.PostAsync("https://api.eganow.com/api/auth/login", authContent, ct);
            if (!authResponse.IsSuccessStatusCode)
                return (false, null, "Failed to authenticate with payment provider");

            var authResult = await authResponse.Content.ReadFromJsonAsync<JsonElement>(ct);
            var token = authResult.GetProperty("data").GetProperty("token").GetString();

            // Step 2: Create payment
            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.Add("x-Auth", billingConfig.MerchantCode);
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            var transactionRef = $"sub_{subscription.Id:N}";
            var paymentPayload = new
            {
                reference = transactionRef,
                amount = subscription.Amount.ToString("F2"),
                paypartner = subscription.TenantPaymentNetwork?.ToUpper() switch
                {
                    "MTN" => "MTNGH",
                    "VODAFONE" => "TCELGH",
                    "TIGO" => "ATGH",
                    _ => "MTNGH"
                },
                msisdn = subscription.TenantPaymentPhone ?? "",
                narration = $"Subscription: {subscription.BillingCycle} plan"
            };

            var paymentContent = new StringContent(
                JsonSerializer.Serialize(paymentPayload),
                System.Text.Encoding.UTF8,
                "application/json");

            var paymentResponse = await client.PostAsync(
                "https://api.eganow.com/api/merchant/pay", paymentContent, ct);

            if (!paymentResponse.IsSuccessStatusCode)
            {
                var errorBody = await paymentResponse.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Eganow payment failed: {Status} {Body}",
                    paymentResponse.StatusCode, errorBody);
                return (false, null, $"Payment request failed: {paymentResponse.StatusCode}");
            }

            var paymentResult = await paymentResponse.Content.ReadFromJsonAsync<JsonElement>(ct);

            // Check if payment was successful or pending
            if (paymentResult.TryGetProperty("data", out var data))
            {
                var status = data.TryGetProperty("status", out var s) ? s.GetString() : null;
                if (status == "successful" || status == "02")
                {
                    invoice.PaymentReference = transactionRef;
                    return (true, transactionRef, null);
                }
                else if (status == "pending" || status == "01")
                {
                    invoice.PaymentReference = transactionRef;
                    // Payment pending — will be confirmed via webhook
                    return (true, transactionRef, null);
                }
                else
                {
                    var message = data.TryGetProperty("message", out var m) ? m.GetString() : "Unknown error";
                    return (false, null, message);
                }
            }

            return (false, null, "Invalid payment response");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error charging subscription {SubscriptionId}", subscription.Id);
            return (false, null, ex.Message);
        }
    }
}
