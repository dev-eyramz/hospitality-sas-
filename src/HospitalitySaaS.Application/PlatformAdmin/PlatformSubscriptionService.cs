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
    decimal? MonthlyPrice, decimal? AnnualPrice, string Currency,
    int? MaxVenues, int? MaxStaff, IReadOnlyList<string>? ModuleKeys = null,
    IReadOnlyList<string>? BundleKeys = null, int SortOrder = 0, bool IsActive = true,
    DateTimeOffset CreatedAt = default, DateTimeOffset UpdatedAt = default,
    string DiscountType = "none", decimal? DiscountValue = null,
    int ActiveSubscribers = 0, int TotalSubscribers = 0,
    IReadOnlyList<string>? ManualModuleKeys = null,
    string PlanType = "paid", int? TrialDays = null);

public record TenantSubscriptionDto(
    Guid Id, Guid TenantId, string TenantName, string Subdomain,
    string PlanKey, string PlanName, string Status, string BillingCycle,
    decimal Amount, string Currency,
    DateTimeOffset CurrentPeriodStart, DateTimeOffset CurrentPeriodEnd,
    DateTimeOffset? CancelledAt, DateTimeOffset? LastPaymentAt,
    string? TenantPaymentMethod, string? TenantPaymentPhone,
    DateTimeOffset CreatedAt, bool AutoRenew = false,
    string? TenantPaymentNetwork = null, bool SupportsAutoRenew = false,
    string PlanType = "paid", bool CancelAtPeriodEnd = false,
    string? PendingPlanName = null, string? PendingBillingCycle = null,
    string? PendingPlanType = null);

public record SubscriptionInvoiceDto(
    Guid Id, Guid SubscriptionId, Guid TenantId,
    decimal Amount, string Currency, string Status,
    string? PaymentReference, string? PaymentMethod,
    string? FailureReason, DateTimeOffset DueDate,
    string Purpose, string PlanKey,
    DateTimeOffset? PaidAt, DateTimeOffset CreatedAt, string Provider = "eganow",
    string? ProviderReference = null, string? PaymentPhone = null,
    string? PaymentNetwork = null, Guid? GatewayConfigId = null,
    DateTimeOffset? ManualReconciledAt = null, string? ManualReconciledBy = null,
    string? ManualReconciliationReference = null);

public record TenantSubscriptionPaymentOptions(
    string Provider, bool SupportsEganowPayout, bool SupportsMobileMoney,
    bool SupportsHostedCardCheckout, bool SupportsAutoRenew,
    IReadOnlyList<PaymentPartner> Partners);

public record PlatformBillingConfigDto(
    Guid Id, string Provider, string? ApiBaseUrl, string ApiUsername, bool HasApiPassword, string MerchantCode,
    string? WebhookUrl, bool IsActive,
    bool StrictModuleEntitlementEnforcement, string EntitlementUiMode, string UsageBillingMode, bool PublicStorefrontBypass,
    DateTimeOffset UpdatedAt, bool HasPayoutApiPassword, bool HasPayoutXAuth,
    string? PayoutPartnerCode, string? PayoutAccountType, string? PayoutAccountName,
    string? PayoutAccountNumberMasked, string SettlementMode);

public record PlatformSettlementConfigDto(
    string? PayoutPartnerCode, string? PayoutPartnerName, string? PayoutAccountType,
    string? PayoutAccountName, string? PayoutAccountNumberMasked, string SettlementMode,
    DateTimeOffset? UpdatedAt);

public record UpdatePlatformSettlementConfigRequest(
    string? PayoutPartnerCode, string? PayoutPartnerName, string? PayoutAccountType,
    string? PayoutAccountName, string? PayoutAccountNumber, string? SettlementMode);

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
    bool Success, string? Error, Guid? SubscriptionId, string? Status, bool Conflict,
    string? PaymentUrl = null);

// Requests
public record CreateSubscriptionRequest(
    Guid TenantId, Guid PlanId, string BillingCycle,
    string PaymentMethod, string? PaymentPhone, string? PaymentNetwork, bool AutoRenew = false,
    string? PaymentEmail = null, string? PaymentReturnUrl = null, bool StartTrial = false);

public record RenewSubscriptionPaymentRequest(
    string PaymentMethod, string? PaymentPhone, string? PaymentNetwork,
    string? PaymentEmail, string? PaymentReturnUrl = null);

public record ManualReconcileSubscriptionInvoiceRequest(string? ExternalReference = null);

public record UpdatePlatformBillingConfigRequest(
    string ApiBaseUrl, string ApiUsername, string? ApiPassword, string MerchantCode, string? WebhookUrl,
    bool? StrictModuleEntitlementEnforcement = null, string? EntitlementUiMode = null, string? UsageBillingMode = null, bool? PublicStorefrontBypass = null,
    string? PayoutApiUsername = null, string? PayoutApiPassword = null, string? PayoutXAuth = null,
    string? PayoutPartnerCode = null, string? PayoutAccountType = null, string? PayoutAccountName = null,
    string? PayoutAccountNumber = null, string? SettlementMode = null, string Provider = "eganow");

public record SaveSubscriptionPlanRequest(
    string PlanKey,
    string DisplayName,
    string? Description,
    decimal? MonthlyPrice,
    decimal? AnnualPrice,
    string? Currency,
    int? MaxVenues,
    int? MaxStaff,
    int? SortOrder,
    IReadOnlyList<string>? BundleKeys = null,
    IReadOnlyList<string>? ModuleKeys = null,
    string? DiscountType = null,
    decimal? DiscountValue = null,
    bool? IsActive = null,
    string? PlanType = null,
    int? TrialDays = null);

/// <summary>
/// Service for managing platform subscription billing. Handles plan
/// listing, tenant subscription creation/management, and the platform's
/// own collection and settlement configuration. Tenant-initiated
/// subscription bill payments use the platform's configured collection gateway.
/// </summary>
public class PlatformSubscriptionService
{
    private const string CurrentSubscriptionIndexName = "uq_tenant_subscriptions_current";
    private const string UnrecognizedPayoutStatusFailureReason = "Eganow returned an unrecognized payout status.";
    private const string PendingPayoutStatusMessage = "Eganow returned an unrecognized payout status; confirmation is pending.";

    private enum ChargeStatus { Pending, Failed }

    private sealed record ChargeResult(
        ChargeStatus Status, string? Reference, string? Error, string? ProviderReference = null,
        string? PaymentUrl = null);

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

    public async Task<List<SubscriptionPlanDto>> ListPlansAsync(CancellationToken ct, bool includeInactive = false)
    {
        var planQuery = _db.PlatformSubscriptionPlans
            .Where(p => includeInactive || p.IsActive);
        var plans = includeInactive
            ? await planQuery.OrderByDescending(plan => plan.CreatedAt).ToListAsync(ct)
            : await planQuery.OrderBy(plan => plan.SortOrder).ThenBy(plan => plan.CreatedAt).ToListAsync(ct);
        var planIds = plans.Select(p => p.Id).ToList();
        var subscriberCounts = new Dictionary<Guid, (int Active, int Total)>();
        if (includeInactive)
        {
            subscriberCounts = await _db.TenantSubscriptions.AsNoTracking()
                .Where(subscription => planIds.Contains(subscription.PlanId))
                .GroupBy(subscription => subscription.PlanId)
                .Select(group => new
                {
                    PlanId = group.Key,
                    Total = group.Count(),
                    Active = group.Count(subscription => subscription.Status == "active" || subscription.Status == "trialing")
                })
                .ToDictionaryAsync(item => item.PlanId, item => (item.Active, item.Total), ct);
        }
        var entitlements = await _db.PlatformPlanModuleEntitlements
            .Where(e => planIds.Contains(e.PlanId))
            .Join(_db.PlatformModules, e => e.ModuleId, m => m.Id,
                (e, m) => new { e.PlanId, m.ModuleKey, e.EntitlementSource })
            .ToListAsync(ct);
        var keysByPlan = entitlements.GroupBy(e => e.PlanId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.ModuleKey).Distinct().OrderBy(x => x).ToList());
        var manualKeysByPlan = entitlements.Where(item => item.EntitlementSource != "bundle_default")
            .GroupBy(item => item.PlanId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)group
                .Select(item => item.ModuleKey).Distinct().OrderBy(key => key).ToList());
        var planBundles = await _db.PlatformPlanBundles
            .Where(link => planIds.Contains(link.PlanId))
            .Join(_db.PlatformBundles, link => link.BundleId, bundle => bundle.Id,
                (link, bundle) => new { link.PlanId, bundle.BundleKey })
            .ToListAsync(ct);
        var bundlesByPlan = planBundles.GroupBy(item => item.PlanId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)group
                .Select(item => item.BundleKey).Distinct().OrderBy(key => key).ToList());
        return plans.Select(p => new SubscriptionPlanDto(
            p.Id, p.PlanKey, p.DisplayName, p.Description,
            p.MonthlyPrice, p.AnnualPrice, p.Currency,
            p.MaxVenues, p.MaxStaff,
            keysByPlan.TryGetValue(p.Id, out var keys) ? keys : Array.Empty<string>(),
            bundlesByPlan.TryGetValue(p.Id, out var bundleKeys) ? bundleKeys : Array.Empty<string>(),
            p.SortOrder, p.IsActive, p.CreatedAt, p.UpdatedAt,
            p.DiscountType, p.DiscountValue,
            subscriberCounts.TryGetValue(p.Id, out var counts) ? counts.Active : 0,
            subscriberCounts.TryGetValue(p.Id, out counts) ? counts.Total : 0,
            includeInactive && manualKeysByPlan.TryGetValue(p.Id, out var manualKeys)
                ? manualKeys
                : Array.Empty<string>(),
            p.PlanType, p.TrialDays)).ToList();
    }

    public async Task<(bool Success, string? Error, SubscriptionPlanDto? Plan)> CreatePlanAsync(
        SaveSubscriptionPlanRequest request, CancellationToken ct)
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
        if (request.TrialDays is < 0 or > 365)
            return (false, "Trial duration must be between 1 and 365 days, or left blank to disable trials.", null);
        var planType = (request.PlanType ?? "paid").Trim().ToLowerInvariant();
        var trialDays = request.TrialDays is > 0 ? request.TrialDays : null;
        var accessSettingsError = ValidatePlanAccessSettings(
            planType, trialDays, request.MonthlyPrice, request.AnnualPrice);
        if (accessSettingsError is not null)
            return (false, accessSettingsError, null);
        if (request.MaxVenues is < 1)
            return (false, "Max venues must be at least 1.", null);
        if (request.MaxStaff is < 1)
            return (false, "Max staff must be at least 1.", null);
        var currency = await ResolveSupportedCurrencyAsync(request.Currency, ct);
        if (currency is null)
            return (false, "Select a supported ISO 4217 currency for this plan.", null);
        var (discountError, discountType, discountValue) = ValidatePlanDiscount(
            request.DiscountType, request.DiscountValue, request.MonthlyPrice, request.AnnualPrice);
        if (discountError is not null)
            return (false, discountError, null);

        var exists = await _db.PlatformSubscriptionPlans
            .AnyAsync(p => p.PlanKey.ToLower() == planKey, ct);
        if (exists)
            return (false, "A plan with this key already exists.", null);

        var bundleKeys = (request.BundleKeys ?? [])
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (bundleKeys.Count == 0)
            return (false, "Select at least one base bundle for this package.", null);
        var bundles = await _db.PlatformBundles
            .Where(bundle => bundle.IsActive && bundleKeys.Contains(bundle.BundleKey))
            .ToListAsync(ct);
        var missingBundles = bundleKeys.Except(bundles.Select(bundle => bundle.BundleKey), StringComparer.OrdinalIgnoreCase).ToList();
        if (missingBundles.Count > 0)
            return (false, $"Unknown or inactive base bundles: {string.Join(", ", missingBundles)}", null);

        var moduleKeys = (request.ModuleKeys ?? [])
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var modules = await _db.PlatformModules
            .Where(module => module.IsActive && moduleKeys.Contains(module.ModuleKey))
            .ToListAsync(ct);
        var missingModules = moduleKeys.Except(modules.Select(module => module.ModuleKey), StringComparer.OrdinalIgnoreCase).ToList();
        if (missingModules.Count > 0)
            return (false, $"Unknown or inactive modules: {string.Join(", ", missingModules)}", null);

        var bundleIds = bundles.Select(bundle => bundle.Id).ToList();
        var defaultModuleIds = await _db.PlatformBundleModules
            .Where(link => bundleIds.Contains(link.BundleId) && link.IncludedByDefault)
            .Select(link => link.ModuleId)
            .Distinct()
            .ToListAsync(ct);
        var manualModuleIds = modules.Select(module => module.Id).ToHashSet();
        var includedModuleIds = manualModuleIds.Union(defaultModuleIds).Distinct().ToList();

        var now = DateTimeOffset.UtcNow;
        var plan = new PlatformSubscriptionPlan
        {
            PlanKey = planKey,
            DisplayName = displayName,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            MonthlyPrice = request.MonthlyPrice,
            AnnualPrice = request.AnnualPrice,
            PlanType = planType,
            TrialDays = trialDays,
            DiscountType = discountType,
            DiscountValue = discountValue,
            Currency = currency,
            MaxVenues = request.MaxVenues,
            MaxStaff = request.MaxStaff,
            IsActive = true,
            SortOrder = request.SortOrder ?? 0,
            CreatedAt = now,
            UpdatedAt = now
        };
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        _db.PlatformSubscriptionPlans.Add(plan);
        await _db.SaveChangesAsync(ct);
        foreach (var bundle in bundles)
            _db.PlatformPlanBundles.Add(new PlatformPlanBundle
            {
                PlanId = plan.Id,
                BundleId = bundle.Id,
                CreatedAt = now
            });
        foreach (var moduleId in includedModuleIds)
            _db.PlatformPlanModuleEntitlements.Add(new PlatformPlanModuleEntitlement
            {
                PlanId = plan.Id,
                ModuleId = moduleId,
                EntitlementSource = defaultModuleIds.Contains(moduleId) && !manualModuleIds.Contains(moduleId)
                    ? "bundle_default"
                    : "included",
                CreatedAt = now
            });
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var includedKeys = await _db.PlatformPlanModuleEntitlements
            .Where(item => item.PlanId == plan.Id)
            .Join(_db.PlatformModules, item => item.ModuleId, module => module.Id, (_, module) => module.ModuleKey)
            .OrderBy(key => key)
            .ToListAsync(ct);

        return (true, null, new SubscriptionPlanDto(
            plan.Id, plan.PlanKey, plan.DisplayName, plan.Description,
            plan.MonthlyPrice, plan.AnnualPrice, plan.Currency,
            plan.MaxVenues, plan.MaxStaff,
            includedKeys,
            bundleKeys.OrderBy(key => key).ToList(),
            plan.SortOrder, plan.IsActive, plan.CreatedAt, plan.UpdatedAt,
            plan.DiscountType, plan.DiscountValue,
            ManualModuleKeys: moduleKeys.OrderBy(key => key).ToList(),
            PlanType: plan.PlanType, TrialDays: plan.TrialDays));
    }

    public async Task<(bool Success, string? Error, SubscriptionPlanDto? Plan)> UpdatePlanAsync(
        Guid planId, SaveSubscriptionPlanRequest request, CancellationToken ct)
    {
        var plan = await _db.PlatformSubscriptionPlans.FirstOrDefaultAsync(item => item.Id == planId, ct);
        if (plan is null)
            return (false, "Plan not found.", null);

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
        if (request.TrialDays is < 0 or > 365)
            return (false, "Trial duration must be between 1 and 365 days, or left blank to disable trials.", null);
        var planType = (request.PlanType ?? plan.PlanType).Trim().ToLowerInvariant();
        var trialDays = request.TrialDays is > 0 ? request.TrialDays : null;
        var accessSettingsError = ValidatePlanAccessSettings(
            planType, trialDays, request.MonthlyPrice, request.AnnualPrice);
        if (accessSettingsError is not null)
            return (false, accessSettingsError, null);
        if (request.MaxVenues is < 1)
            return (false, "Max venues must be at least 1.", null);
        if (request.MaxStaff is < 1)
            return (false, "Max staff must be at least 1.", null);
        var currency = await ResolveSupportedCurrencyAsync(request.Currency ?? plan.Currency, ct);
        if (currency is null)
            return (false, "Select a supported ISO 4217 currency for this plan.", null);
        if (await _db.PlatformSubscriptionPlans.AnyAsync(
                item => item.Id != planId && item.PlanKey.ToLower() == planKey, ct))
            return (false, "A plan with this key already exists.", null);
        var (discountError, discountType, discountValue) = ValidatePlanDiscount(
            request.DiscountType, request.DiscountValue, request.MonthlyPrice, request.AnnualPrice);
        if (discountError is not null)
            return (false, discountError, null);

        var bundleKeys = (request.BundleKeys ?? [])
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (bundleKeys.Count == 0)
            return (false, "Select at least one base bundle for this package.", null);
        var bundles = await _db.PlatformBundles
            .Where(bundle => bundle.IsActive && bundleKeys.Contains(bundle.BundleKey))
            .ToListAsync(ct);
        var missingBundles = bundleKeys.Except(bundles.Select(bundle => bundle.BundleKey), StringComparer.OrdinalIgnoreCase).ToList();
        if (missingBundles.Count > 0)
            return (false, $"Unknown or inactive base bundles: {string.Join(", ", missingBundles)}", null);

        var moduleKeys = (request.ModuleKeys ?? [])
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var modules = await _db.PlatformModules
            .Where(module => module.IsActive && moduleKeys.Contains(module.ModuleKey))
            .ToListAsync(ct);
        var missingModules = moduleKeys.Except(modules.Select(module => module.ModuleKey), StringComparer.OrdinalIgnoreCase).ToList();
        if (missingModules.Count > 0)
            return (false, $"Unknown or inactive modules: {string.Join(", ", missingModules)}", null);

        var bundleIds = bundles.Select(bundle => bundle.Id).ToList();
        var defaultModuleIds = await _db.PlatformBundleModules
            .Where(link => bundleIds.Contains(link.BundleId) && link.IncludedByDefault)
            .Select(link => link.ModuleId)
            .Distinct()
            .ToListAsync(ct);
        var manualModuleIds = modules.Select(module => module.Id).ToHashSet();
        var includedModuleIds = manualModuleIds.Union(defaultModuleIds).Distinct().ToList();
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        plan.PlanKey = planKey;
        plan.DisplayName = displayName;
        plan.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        plan.MonthlyPrice = request.MonthlyPrice;
        plan.AnnualPrice = request.AnnualPrice;
        plan.PlanType = planType;
        plan.TrialDays = trialDays;
        plan.DiscountType = discountType;
        plan.DiscountValue = discountValue;
        plan.Currency = currency;
        plan.MaxVenues = request.MaxVenues;
        plan.MaxStaff = request.MaxStaff;
        plan.SortOrder = request.SortOrder ?? plan.SortOrder;
        plan.IsActive = request.IsActive ?? plan.IsActive;
        plan.UpdatedAt = now;

        var existingBundles = await _db.PlatformPlanBundles.Where(link => link.PlanId == planId).ToListAsync(ct);
        _db.PlatformPlanBundles.RemoveRange(existingBundles);
        foreach (var bundle in bundles)
            _db.PlatformPlanBundles.Add(new PlatformPlanBundle
            {
                PlanId = planId,
                BundleId = bundle.Id,
                CreatedAt = now
            });

        var existingEntitlements = await _db.PlatformPlanModuleEntitlements
            .Where(entitlement => entitlement.PlanId == planId)
            .ToListAsync(ct);
        _db.PlatformPlanModuleEntitlements.RemoveRange(existingEntitlements);
        foreach (var moduleId in includedModuleIds)
            _db.PlatformPlanModuleEntitlements.Add(new PlatformPlanModuleEntitlement
            {
                PlanId = planId,
                ModuleId = moduleId,
                EntitlementSource = defaultModuleIds.Contains(moduleId) && !manualModuleIds.Contains(moduleId)
                    ? "bundle_default"
                    : "included",
                CreatedAt = now
            });

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        PlatformModuleBillingService.InvalidateEntitlementCache();
        var updatedPlan = (await ListPlansAsync(ct, includeInactive: true)).First(item => item.Id == planId);
        return (true, null, updatedPlan);
    }

    public async Task<(bool Success, string? Error)> ArchivePlanAsync(Guid planId, CancellationToken ct)
    {
        var plan = await _db.PlatformSubscriptionPlans.FirstOrDefaultAsync(item => item.Id == planId, ct);
        if (plan is null)
            return (false, "Plan not found.");
        if (!plan.IsActive)
            return (true, null);
        plan.IsActive = false;
        plan.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    private async Task<string?> ResolveSupportedCurrencyAsync(string? value, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var currency = value.Trim().ToUpperInvariant();
        if (currency.Length != 3 || currency.Any(character => !char.IsAsciiLetter(character)))
            return null;

        return await _db.IsoCurrencies.AsNoTracking()
            .AnyAsync(item => item.Code == currency, ct)
            ? currency
            : null;
    }

    private static string? ValidatePlanAccessSettings(
        string planType, int? trialDays, decimal? monthlyPrice, decimal? annualPrice)
    {
        if (planType is not ("paid" or "free"))
            return "Plan type must be paid or free.";
        if (planType == "free")
        {
            if (trialDays.HasValue)
                return "Free plans cannot have a trial duration.";
            if (monthlyPrice is null && annualPrice is null)
                return "Configure at least one zero-price billing cycle for a free plan.";
            if (monthlyPrice is > 0 || annualPrice is > 0)
                return "Free plans must have a price of zero for every configured billing cycle.";
        }

        return null;
    }

    private static (string? Error, string DiscountType, decimal? DiscountValue) ValidatePlanDiscount(
        string? discountType, decimal? discountValue, decimal? monthlyPrice, decimal? annualPrice)
    {
        var normalizedType = string.IsNullOrWhiteSpace(discountType)
            ? "none"
            : discountType.Trim().ToLowerInvariant();
        if (normalizedType is not ("none" or "percentage" or "fixed"))
            return ("Discount type must be none, percentage, or fixed.", "none", null);
        if (normalizedType == "none")
            return (discountValue is not null ? "A discount value requires a discount type." : null, "none", null);
        if (discountValue is null || discountValue < 0)
            return ("Enter a discount value of zero or greater.", normalizedType, null);
        if (normalizedType == "percentage" && discountValue > 100)
            return ("Percentage discount cannot exceed 100%.", normalizedType, null);
        if (normalizedType == "fixed"
            && (monthlyPrice is null || discountValue > monthlyPrice
                || annualPrice is decimal annual && discountValue > annual))
            return ("Fixed discounts require a configured monthly price and cannot exceed any configured plan price.", normalizedType, null);
        return (null, normalizedType, discountValue);
    }

    public static decimal ApplyPlanDiscount(PlatformSubscriptionPlan plan, decimal basePrice)
    {
        var discountedPrice = plan.DiscountType switch
        {
            "percentage" => basePrice * (1 - (plan.DiscountValue ?? 0) / 100),
            "fixed" => basePrice - (plan.DiscountValue ?? 0),
            _ => basePrice
        };
        return decimal.Round(Math.Max(0, discountedPrice), 2, MidpointRounding.AwayFromZero);
    }

    // ── Tenant Subscriptions ───────────────────────────────────────

    public async Task<List<TenantSubscriptionDto>> ListSubscriptionsAsync(CancellationToken ct)
    {
        var platformSupportsAutoRenew = await _db.PlatformBillingConfigs.AsNoTracking()
            .AnyAsync(config => config.IsActive && config.Provider == "eganow", ct);
        return await _db.TenantSubscriptions
            .Include(s => s.Plan)
            .Include(s => s.PendingPlan)
            .Join(_db.Tenants, s => s.TenantId, t => t.Id, (s, t) => new { s, t })
            .OrderByDescending(x => x.s.CreatedAt)
            .Select(x => new TenantSubscriptionDto(
                x.s.Id, x.s.TenantId, x.t.Name, x.t.Subdomain,
                x.s.Plan!.PlanKey, x.s.Plan.DisplayName, x.s.Status, x.s.BillingCycle,
                x.s.Amount, x.s.Currency,
                x.s.CurrentPeriodStart, x.s.CurrentPeriodEnd,
                x.s.CancelledAt, x.s.LastPaymentAt,
                x.s.TenantPaymentMethod, x.s.TenantPaymentPhone,
                x.s.CreatedAt, x.s.AutoRenew, x.s.TenantPaymentNetwork,
                platformSupportsAutoRenew && x.s.TenantPaymentMethod == "mobile_money",
                x.s.Plan!.PlanType, x.s.CancelAtPeriodEnd,
                x.s.PendingPlan == null ? null : x.s.PendingPlan.DisplayName,
                x.s.PendingBillingCycle,
                x.s.PendingPlan == null ? null : x.s.PendingPlan.PlanType))
            .ToListAsync(ct);
    }

    public async Task<TenantSubscriptionDto?> GetSubscriptionAsync(Guid tenantId, CancellationToken ct)
    {
        var platformSupportsAutoRenew = await _db.PlatformBillingConfigs.AsNoTracking()
            .AnyAsync(config => config.IsActive && config.Provider == "eganow", ct);
        return await _db.TenantSubscriptions
            .Include(s => s.Plan)
            .Include(s => s.PendingPlan)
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
                x.s.CreatedAt, x.s.AutoRenew, x.s.TenantPaymentNetwork,
                platformSupportsAutoRenew && x.s.TenantPaymentMethod == "mobile_money",
                x.s.Plan!.PlanType, x.s.CancelAtPeriodEnd,
                x.s.PendingPlan == null ? null : x.s.PendingPlan.DisplayName,
                x.s.PendingBillingCycle,
                x.s.PendingPlan == null ? null : x.s.PendingPlan.PlanType))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<(bool Success, string? Error)> SetAutoRenewAsync(
        Guid tenantId, bool autoRenew, CancellationToken ct)
    {
        var subscription = await _db.TenantSubscriptions
            .Include(item => item.Plan)
            .Include(item => item.PendingPlan)
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Status == "active", ct);
        if (subscription is null)
            return (false, "An active subscription is required to change auto-renewal.");
        if (autoRenew && string.Equals(subscription.Plan?.PlanType, "free", StringComparison.OrdinalIgnoreCase))
            return (false, "Automatic renewal is not available for a free plan.");
        if (autoRenew && !subscription.LastPaymentAt.HasValue)
            return (false, "Automatic renewal requires a subscription with a confirmed payment.");
        if (autoRenew && subscription.CurrentPeriodEnd <= DateTimeOffset.UtcNow)
            return (false, "The current period has ended. Make a manual renewal payment to restore access.");
        if (autoRenew && subscription.PendingPlan?.PlanType == "free")
            return (false, "Automatic renewal is not available for a scheduled free plan.");

        if (autoRenew)
        {
            var platformConfig = await GetActivePlatformBillingConfigAsync(ct);
            if (subscription.TenantPaymentMethod != "mobile_money"
                || platformConfig?.Provider != "eganow"
                || string.IsNullOrWhiteSpace(subscription.TenantPaymentPhone)
                || string.IsNullOrWhiteSpace(subscription.TenantPaymentNetwork))
                return (false, "Automatic renewal requires an Eganow platform collection account saved on the subscription.");
        }

        subscription.AutoRenew = autoRenew;
        if (autoRenew)
        {
            subscription.CancelAtPeriodEnd = false;
            subscription.CancelledAt = null;
        }
        subscription.NextPaymentAttempt = autoRenew
            ? subscription.CurrentPeriodEnd.AddDays(subscription.PendingPlanId.HasValue ? 0 : -3)
            : null;
        subscription.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> SchedulePlanChangeAsync(
        Guid tenantId, Guid planId, string billingCycle, CancellationToken ct)
    {
        var cycle = billingCycle.Trim().ToLowerInvariant();
        if (cycle is not ("monthly" or "annual"))
            return (false, "Billing cycle must be monthly or annual.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var subscriptionId = await _db.TenantSubscriptions.AsNoTracking()
            .Where(item => item.TenantId == tenantId)
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefaultAsync(ct);
        if (subscriptionId is null)
            return (false, "An active paid subscription is required to schedule a plan change.");

        var subscription = await _db.TenantSubscriptions
            .FromSqlInterpolated($"SELECT * FROM tenant_subscriptions WHERE id = {subscriptionId.Value} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (subscription is null)
            return (false, "Subscription not found.");
        await _db.Entry(subscription).Reference(item => item.Plan).LoadAsync(ct);
        await _db.Entry(subscription).Reference(item => item.PendingPlan).LoadAsync(ct);

        var now = DateTimeOffset.UtcNow;
        if (subscription.Status != "active"
            || !string.Equals(subscription.Plan?.PlanType, "paid", StringComparison.OrdinalIgnoreCase)
            || subscription.LastPaymentAt is null
            || subscription.CurrentPeriodEnd <= now)
            return (false, "Plan changes are available during a current, paid subscription period.");
        if (subscription.CancelAtPeriodEnd)
            return (false, "Undo the scheduled cancellation before changing plans.");
        if (await HasPendingRenewalInvoiceAsync(subscription.Id, ct))
            return (false, "A renewal payment is already pending; wait for its result before changing plans.");
        if (subscription.PendingPlanId.HasValue && subscription.PendingPlan == null)
            return (false, "The scheduled package is no longer available. Contact the platform administrator.");

        var target = await _db.PlatformSubscriptionPlans
            .FirstOrDefaultAsync(item => item.Id == planId && item.IsActive, ct);
        if (target is null)
            return (false, "The selected package was not found or is inactive.");

        if (target.Id == subscription.PlanId && cycle == subscription.BillingCycle)
        {
            if (!subscription.PendingPlanId.HasValue)
                return (false, "This package and billing cycle are already active.");
            subscription.PendingPlanId = null;
            subscription.PendingBillingCycle = null;
            subscription.PendingPlan = null;
            subscription.NextPaymentAttempt = subscription.AutoRenew
                ? subscription.CurrentPeriodEnd.AddDays(-3)
                : null;
            subscription.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return (true, "Scheduled plan change cancelled. Your current package will continue.");
        }

        var targetIsFree = string.Equals(target.PlanType, "free", StringComparison.OrdinalIgnoreCase);
        if (!targetIsFree)
        {
            var price = cycle == "annual" ? target.AnnualPrice : target.MonthlyPrice;
            if (price is null)
                return (false, $"{(cycle == "annual" ? "Annual" : "Monthly")} pricing is not configured for {target.DisplayName}.");

            var targetPeriodEnd = cycle == "annual"
                ? subscription.CurrentPeriodEnd.AddYears(1)
                : subscription.CurrentPeriodEnd.AddMonths(1);
            if (!string.Equals(target.Currency, subscription.Currency, StringComparison.OrdinalIgnoreCase)
                && await HasBillableAddonAsync(
                    tenantId, subscription.CurrentPeriodEnd, targetPeriodEnd, ct))
                return (false, "Cancel paid add-ons before changing the subscription currency.");
        }
        else
        {
            if (cycle != "monthly")
                return (false, "Free plans use a monthly billing cycle.");
            if (await HasBillableAddonAsync(
                    tenantId, subscription.CurrentPeriodEnd, subscription.CurrentPeriodEnd.AddMonths(1), ct))
                return (false, "Cancel billable add-ons before scheduling a change to a free plan.");
        }

        subscription.PendingPlanId = target.Id;
        subscription.PendingPlan = target;
        subscription.PendingBillingCycle = cycle;
        subscription.CancelAtPeriodEnd = false;
        subscription.CancelledAt = null;
        if (string.Equals(target.PlanType, "free", StringComparison.OrdinalIgnoreCase))
        {
            subscription.AutoRenew = false;
            subscription.NextPaymentAttempt = null;
        }
        else
        {
            subscription.NextPaymentAttempt = subscription.AutoRenew
                ? subscription.CurrentPeriodEnd
                : null;
        }
        subscription.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (true, $"Your change to {target.DisplayName} is scheduled for {subscription.CurrentPeriodEnd:MMM d, yyyy}. Your current package remains active until then.");
    }

    public async Task<(bool Success, string? Error)> CancelPlanChangeAsync(Guid tenantId, CancellationToken ct)
    {
        var subscriptionId = await _db.TenantSubscriptions.AsNoTracking()
            .Where(item => item.TenantId == tenantId
                && item.PendingPlanId != null
                && (item.Status == "active" || item.Status == "past_due" || item.Status == "payment_failed"))
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefaultAsync(ct);
        if (subscriptionId is null)
            return (false, "There is no scheduled plan change to cancel.");
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var subscription = await _db.TenantSubscriptions
            .FromSqlInterpolated($"SELECT * FROM tenant_subscriptions WHERE id = {subscriptionId.Value} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (subscription is null || !subscription.PendingPlanId.HasValue)
            return (false, "There is no scheduled plan change to cancel.");
        if (await _db.PlatformSubscriptionInvoices.AnyAsync(invoice =>
                invoice.SubscriptionId == subscription.Id && invoice.Status == "pending", ct))
            return (false, "A subscription payment is already pending; wait for its result before changing plans.");

        subscription.PendingPlanId = null;
        subscription.PendingPlan = null;
        subscription.PendingBillingCycle = null;
        subscription.NextPaymentAttempt = subscription.AutoRenew
            ? subscription.CurrentPeriodEnd.AddDays(-3)
            : null;
        subscription.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (true, "Scheduled plan change cancelled.");
    }

    public async Task<(bool Success, string? Error)> SetCancellationAtPeriodEndAsync(
        Guid tenantId, bool cancelAtPeriodEnd, CancellationToken ct)
    {
        var subscriptionId = await _db.TenantSubscriptions.AsNoTracking()
            .Where(item => item.TenantId == tenantId)
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefaultAsync(ct);
        if (subscriptionId is null)
            return (false, "No subscription was found.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var subscription = await _db.TenantSubscriptions
            .FromSqlInterpolated($"SELECT * FROM tenant_subscriptions WHERE id = {subscriptionId.Value} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (subscription is null)
            return (false, "Subscription not found.");
        await _db.Entry(subscription).Reference(item => item.Plan).LoadAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var isCurrentPaidOrTrial = subscription.CurrentPeriodEnd > now
            && (subscription.Status == "trialing"
                || subscription.Status == "active" && subscription.LastPaymentAt.HasValue);

        if (!cancelAtPeriodEnd)
        {
            if (!isCurrentPaidOrTrial)
                return (false, "Only a current paid subscription or trial can have its scheduled cancellation undone.");
            subscription.CancelAtPeriodEnd = false;
            subscription.CancelledAt = null;
            subscription.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return (true, "Scheduled cancellation removed. Automatic renewal remains off unless you enable it separately.");
        }

        if (await _db.PlatformSubscriptionInvoices.AnyAsync(invoice =>
                invoice.SubscriptionId == subscription.Id && invoice.Status == "pending", ct))
            return (false, "A subscription payment is already pending; wait for its result before cancelling.");

        subscription.PendingPlanId = null;
        subscription.PendingPlan = null;
        subscription.PendingBillingCycle = null;
        subscription.AutoRenew = false;
        subscription.NextPaymentAttempt = null;
        if (subscription.Status == "active"
            && string.Equals(subscription.Plan?.PlanType, "free", StringComparison.OrdinalIgnoreCase))
        {
            subscription.Status = "cancelled";
            subscription.CancelledAt = now;
            subscription.CancelAtPeriodEnd = false;
            subscription.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            PlatformModuleBillingService.InvalidateEntitlementCache();
            return (true, "Free plan cancelled. Access has ended.");
        }

        if (!isCurrentPaidOrTrial)
        {
            if (subscription.Status is "active" or "trialing" or "pending" or "past_due" or "payment_failed")
            {
                subscription.Status = "cancelled";
                subscription.CancelledAt = now;
                subscription.CancelAtPeriodEnd = false;
                subscription.UpdatedAt = now;
                await _db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                PlatformModuleBillingService.InvalidateEntitlementCache();
                return (true, "Subscription cancelled. Access is inactive.");
            }
            return (false, "There is no current paid period or trial to cancel.");
        }

        subscription.CancelAtPeriodEnd = true;
        subscription.CancelledAt = now;
        subscription.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (true, $"Cancellation scheduled for {subscription.CurrentPeriodEnd:MMM d, yyyy}. Access continues until then.");
    }

    public async Task<(bool Success, string? Error)> ApplyDueFreePlanChangeAsync(
        Guid subscriptionId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var subscription = await _db.TenantSubscriptions
            .FromSqlInterpolated($"SELECT * FROM tenant_subscriptions WHERE id = {subscriptionId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (subscription is null)
            return (false, "Subscription not found.");
        await _db.Entry(subscription).Reference(item => item.PendingPlan).LoadAsync(ct);
        if (subscription.Status != "active"
            || subscription.PendingPlan is null
            || !string.Equals(subscription.PendingPlan.PlanType, "free", StringComparison.OrdinalIgnoreCase)
            || subscription.CurrentPeriodEnd > DateTimeOffset.UtcNow)
            return (false, "No free plan change is due.");

        var now = DateTimeOffset.UtcNow;
        var hasBillableAddons = await HasBillableAddonAsync(
            subscription.TenantId, now, now.AddMonths(1), ct);
        if (hasBillableAddons)
            return (false, "The scheduled free plan is blocked by active billable add-ons.");

        subscription.PlanId = subscription.PendingPlan.Id;
        subscription.Plan = subscription.PendingPlan;
        subscription.BillingCycle = subscription.PendingBillingCycle ?? "monthly";
        subscription.Amount = 0;
        subscription.Currency = subscription.PendingPlan.Currency;
        subscription.LastPaymentAt = null;
        subscription.LastPaymentReference = null;
        subscription.CurrentPeriodStart = subscription.CurrentPeriodEnd;
        subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
            ? subscription.CurrentPeriodEnd.AddYears(1)
            : subscription.CurrentPeriodEnd.AddMonths(1);
        subscription.PendingPlanId = null;
        subscription.PendingPlan = null;
        subscription.PendingBillingCycle = null;
        subscription.CancelAtPeriodEnd = false;
        subscription.AutoRenew = false;
        subscription.NextPaymentAttempt = null;
        subscription.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        PlatformModuleBillingService.InvalidateEntitlementCache();
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> ExpireDueCancellationAsync(
        Guid subscriptionId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var subscription = await _db.TenantSubscriptions
            .FromSqlInterpolated($"SELECT * FROM tenant_subscriptions WHERE id = {subscriptionId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (subscription is null)
            return (false, "Subscription not found.");
        var now = DateTimeOffset.UtcNow;
        var shouldExpire = subscription.CurrentPeriodEnd <= now
            && subscription.PendingPlanId is null
            && (subscription.CancelAtPeriodEnd || subscription.Status == "trialing");
        if (!shouldExpire)
            return (true, null);

        subscription.Status = "expired";
        subscription.CancelAtPeriodEnd = false;
        subscription.AutoRenew = false;
        subscription.NextPaymentAttempt = null;
        subscription.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        PlatformModuleBillingService.InvalidateEntitlementCache();
        return (true, null);
    }

    public async Task<(bool Success, string? Error, bool Pending, string? PaymentUrl)> ProcessTenantRenewalAsync(
        Guid tenantId, RenewSubscriptionPaymentRequest? paymentDetails, CancellationToken ct)
    {
        var subscriptionId = await _db.TenantSubscriptions.AsNoTracking()
            .Where(item => item.TenantId == tenantId
                && (item.Status == "active" || item.Status == "past_due" || item.Status == "payment_failed"))
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefaultAsync(ct);
        if (subscriptionId is null)
            return (false, "No subscription is available to renew.", false, null);
        return await ProcessRenewalAsync(subscriptionId.Value, ct, paymentDetails);
    }

    /// <summary>
    /// Create a subscription using the platform's configured collection
    /// gateway and the tenant's external debit account.
    /// </summary>
    public async Task<CreateSubscriptionResult> CreateSubscriptionAsync(
        CreateSubscriptionRequest request, CancellationToken ct)
    {
        if (request.BillingCycle is not ("monthly" or "annual"))
            return new(false, "Billing cycle must be monthly or annual.", null, null, false);

        var now = DateTimeOffset.UtcNow;
        var currentSubscriptions = await _db.TenantSubscriptions
            .Include(subscription => subscription.Plan)
            .Where(subscription => subscription.TenantId == request.TenantId
                && (subscription.Status == "active" || subscription.Status == "pending"
                    || subscription.Status == "trialing"))
            .ToListAsync(ct);
        var expiredCurrentSubscription = false;
        foreach (var current in currentSubscriptions)
        {
            var isIndefiniteFreePlan = current.Status == "active"
                && current.Amount == 0
                && string.Equals(current.Plan?.PlanType, "free", StringComparison.OrdinalIgnoreCase);
            if (!isIndefiniteFreePlan
                && (current.Status is "active" or "trialing")
                && current.CurrentPeriodEnd <= now)
            {
                current.Status = "expired";
                current.CancelAtPeriodEnd = false;
                current.PendingPlanId = null;
                current.PendingBillingCycle = null;
                current.UpdatedAt = now;
                expiredCurrentSubscription = true;
            }
        }
        if (expiredCurrentSubscription)
        {
            await _db.SaveChangesAsync(ct);
            PlatformModuleBillingService.InvalidateEntitlementCache();
        }

        var existingStatus = currentSubscriptions
            .FirstOrDefault(subscription => subscription.Status is "active" or "pending" or "trialing")
            ?.Status;
        if (existingStatus == "active")
            return new(false, "Tenant already has an active subscription.", null, null, true);
        if (existingStatus == "pending")
            return new(false, "A subscription payment is already pending confirmation.", null, null, true);
        if (existingStatus == "trialing")
            return new(false, "A subscription trial is already active.", null, null, true);

        // Load the plan
        var plan = await _db.PlatformSubscriptionPlans
            .FirstOrDefaultAsync(p => p.Id == request.PlanId && p.IsActive, ct);
        if (plan is null)
            return new(false, "Plan not found or inactive.", null, null, false);

        // Determine the package price based on billing cycle
        var listedBaseAmount = request.BillingCycle == "annual" ? plan.AnnualPrice : plan.MonthlyPrice;
        if (listedBaseAmount is null)
            return new(false,
                $"{(request.BillingCycle == "annual" ? "Annual" : "Monthly")} pricing is not configured for {plan.DisplayName}.",
                null, null, false);
        var baseAmount = ApplyPlanDiscount(plan, listedBaseAmount.Value);

        var periodEnd = request.BillingCycle == "annual"
            ? now.AddYears(1)
            : now.AddMonths(1);
        var addonAmount = _moduleBillingService is null
            ? 0
            : await _moduleBillingService.GetBillableAddonTotalAsync(
                request.TenantId, now, periodEnd, plan.Currency, ct);
        var amount = baseAmount + addonAmount;

        if (request.StartTrial)
        {
            if (string.Equals(plan.PlanType, "free", StringComparison.OrdinalIgnoreCase))
                return new(false, "Free plans do not need a trial; start the free plan directly.", null, null, false);
            if (plan.TrialDays is not > 0)
                return new(false, "A trial is not configured for this package.", null, null, false);
            if (await _db.TenantSubscriptions.AnyAsync(subscription =>
                    subscription.TenantId == request.TenantId
                    && subscription.PlanId == plan.Id
                    && subscription.TrialStartedAt != null, ct))
                return new(false, "This tenant has already used the trial for this package.", null, null, false);

            var trialEnd = now.AddDays(plan.TrialDays.Value);
            var trialAddonAmount = _moduleBillingService is null
                ? 0
                : await _moduleBillingService.GetBillableAddonTotalAsync(
                    request.TenantId, now, trialEnd, plan.Currency, ct);
            if (trialAddonAmount > 0)
                return new(false, "Remove paid add-ons before starting a package trial.", null, null, false);

            return await CreateNoPaymentSubscriptionAsync(new TenantSubscription
            {
                TenantId = request.TenantId,
                PlanId = request.PlanId,
                Status = "trialing",
                BillingCycle = request.BillingCycle,
                Amount = 0,
                Currency = plan.Currency,
                CurrentPeriodStart = now,
                CurrentPeriodEnd = trialEnd,
                TrialStartedAt = now,
                AutoRenew = false,
                CreatedAt = now,
                UpdatedAt = now
            }, "Your package trial is active.", ct);
        }

        if (string.Equals(plan.PlanType, "free", StringComparison.OrdinalIgnoreCase) && addonAmount > 0)
            return new(false, "A free plan cannot be started while paid add-ons are active.", null, null, false);

        if (amount == 0)
        {
            var message = string.Equals(plan.PlanType, "free", StringComparison.OrdinalIgnoreCase)
                ? "Free plan activated; access remains until the plan is changed or cancelled."
                : "Zero-cost subscription activated for the current billing period.";
            return await CreateNoPaymentSubscriptionAsync(new TenantSubscription
            {
                TenantId = request.TenantId,
                PlanId = request.PlanId,
                Status = "active",
                BillingCycle = request.BillingCycle,
                Amount = 0,
                Currency = plan.Currency,
                CurrentPeriodStart = now,
                CurrentPeriodEnd = periodEnd,
                AutoRenew = false,
                CreatedAt = now,
                UpdatedAt = now
            }, message, ct);
        }

        var paymentMethod = request.PaymentMethod?.Trim().ToLowerInvariant();
        if (paymentMethod is not ("mobile_money" or "card"))
            return new(false, "Select mobile money or card as the subscription debit method.", null, null, false);

        var platformConfig = await GetActivePlatformBillingConfigAsync(ct);
        if (platformConfig is null)
            return new(false, "Platform Admin must configure a platform payment provider before subscription payments can be made.", null, null, false);
        if (string.IsNullOrWhiteSpace(platformConfig.WebhookUrl))
            return new(false, "The platform payment provider needs a callback URL before subscription payments can be made.", null, null, false);
        if (paymentMethod == "card" && platformConfig.Provider != "paystack")
            return new(false, "Hosted card checkout is available when the platform payment provider is Paystack.", null, null, false);
        if (paymentMethod == "mobile_money"
            && (string.IsNullOrWhiteSpace(request.PaymentPhone) || string.IsNullOrWhiteSpace(request.PaymentNetwork)))
            return new(false, "Select a mobile-money partner and enter the payer's phone number.", null, null, false);
        if (platformConfig.Provider == "paystack"
            && (paymentMethod is "mobile_money" or "card")
            && string.IsNullOrWhiteSpace(request.PaymentEmail))
            return new(false, "Enter an email address for Paystack checkout.", null, null, false);
        if (request.AutoRenew && (paymentMethod != "mobile_money" || platformConfig.Provider != "eganow"))
            return new(false, "Automatic renewal requires an Eganow platform collection and a saved mobile-money account.", null, null, false);

        var gateway = CreatePlatformGateway(platformConfig);
        if (paymentMethod == "mobile_money")
        {
            var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
            if (!partners.Any(item => string.Equals(item.Code, request.PaymentNetwork, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(item.AccountType, "momo", StringComparison.OrdinalIgnoreCase)))
                return new(false, "Select a supported mobile-money partner from the platform payment provider.", null, null, false);
        }

        // Create subscription record
        var subscription = new TenantSubscription
        {
            TenantId = request.TenantId,
            PlanId = request.PlanId,
            Status = "pending",
            BillingCycle = request.BillingCycle,
            Amount = amount,
            Currency = plan.Currency,
            CurrentPeriodStart = now,
            CurrentPeriodEnd = periodEnd,
            TenantPaymentMethod = paymentMethod,
            TenantPaymentPhone = paymentMethod == "mobile_money" ? request.PaymentPhone?.Trim() : null,
            TenantPaymentNetwork = paymentMethod == "mobile_money" ? request.PaymentNetwork?.Trim() : null,
            TenantPaymentEmail = request.PaymentEmail?.Trim(),
            TenantPaymentReturnUrl = paymentMethod == "card" ? request.PaymentReturnUrl : null,
            AutoRenew = request.AutoRenew,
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
        PlatformModuleBillingService.InvalidateEntitlementCache();

        // Create invoice
        var invoice = new PlatformSubscriptionInvoice
        {
            SubscriptionId = subscription.Id,
            TenantId = request.TenantId,
            Purpose = "initial",
            Amount = amount,
            Currency = plan.Currency,
            Status = "pending",
            Provider = platformConfig.Provider,
            GatewayConfigId = null,
            PaymentReference = await GenerateSubscriptionReferenceAsync(
                request.PlanId, "initial", Enum.Parse<PaymentGatewayProvider>(platformConfig.Provider, true),
                EganowTransactionDirection.Collection, ct),
            PaymentMethod = paymentMethod,
            PaymentPhone = paymentMethod == "mobile_money" ? request.PaymentPhone?.Trim() : null,
            PaymentNetwork = paymentMethod == "mobile_money" ? request.PaymentNetwork?.Trim() : null,
            DueDate = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.PlatformSubscriptionInvoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        await TryAddInvoiceLinesAsync(invoice, subscription, ct);

        var charge = await ChargePlatformSubscriptionAsync(platformConfig, subscription, invoice, ct);
        invoice.PaymentReference = charge.Reference ?? invoice.PaymentReference;
        invoice.ProviderReference = charge.ProviderReference;

        if (charge.Status == ChargeStatus.Pending)
        {
            subscription.NextPaymentAttempt = null;
            subscription.UpdatedAt = now;
            invoice.Status = "pending";
            invoice.FailureReason = null;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return new(true, charge.Error ?? "Payment is awaiting platform provider confirmation.", subscription.Id, "pending", false, charge.PaymentUrl);
        }
        else
        {
            subscription.Status = "payment_failed";
            subscription.NextPaymentAttempt = null;
            subscription.UpdatedAt = now;

            invoice.Status = "failed";
            invoice.FailureReason = charge.Error;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return new(false, $"Payment failed: {charge.Error}", null, null, false);
        }
    }

    private async Task<CreateSubscriptionResult> CreateNoPaymentSubscriptionAsync(
        TenantSubscription subscription, string message, CancellationToken ct)
    {
        _db.TenantSubscriptions.Add(subscription);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsCurrentSubscriptionConflict(ex))
        {
            _db.Entry(subscription).State = EntityState.Detached;
            _logger.LogInformation("Concurrent no-payment subscription attempt rejected for tenant {TenantId}", subscription.TenantId);
            return new(false, "Another subscription or payment attempt is already in progress.", null, null, true);
        }

        PlatformModuleBillingService.InvalidateEntitlementCache();
        return new(true, message, subscription.Id, subscription.Status, false);
    }

    /// <summary>
    /// Process a subscription renewal payment.
    /// </summary>
    public async Task<(bool Success, string? Error, bool Pending, string? PaymentUrl)> ProcessRenewalAsync(
        Guid subscriptionId, CancellationToken ct, RenewSubscriptionPaymentRequest? paymentDetails = null)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var subscription = await _db.TenantSubscriptions
            .FromSqlInterpolated($"SELECT * FROM tenant_subscriptions WHERE id = {subscriptionId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (subscription is null)
            return (false, "Subscription not found", false, null);
        await _db.Entry(subscription).Reference(item => item.Plan).LoadAsync(ct);
        await _db.Entry(subscription).Reference(item => item.PendingPlan).LoadAsync(ct);

        if (subscription.Status == "active"
            && string.Equals(subscription.Plan?.PlanType, "free", StringComparison.OrdinalIgnoreCase))
            return (true, "Your free plan does not require a renewal payment.", false, null);

        var isInitialPayment = subscription.LastPaymentAt is null;
        if (subscription.Status is not ("active" or "past_due" or "payment_failed")
            || (subscription.Status == "active" && isInitialPayment)
            || (subscription.Status == "payment_failed" && !isInitialPayment))
            return (false, "Subscription is not eligible for a payment retry", false, null);
        if (subscription.CancelAtPeriodEnd)
            return (false, "This subscription is scheduled to end; undo the cancellation before renewing.", false, null);
        if (subscription.PendingPlanId.HasValue && subscription.CurrentPeriodEnd > DateTimeOffset.UtcNow)
            return (false, "A scheduled package change can only be paid at the end of the current period.", false, null);
        if (subscription.PendingPlan?.PlanType == "free")
            return (true, "The scheduled free plan will activate at the end of the current period without payment.", false, null);
        if (subscription.PendingPlanId.HasValue && subscription.PendingPlan is null)
            return (false, "The scheduled package is no longer available. Contact the platform administrator.", false, null);
        var renewalPlan = subscription.PendingPlan ?? subscription.Plan;
        var renewalCycle = subscription.PendingBillingCycle ?? subscription.BillingCycle;
        if (renewalPlan is null || !renewalPlan.IsActive)
            return (false, "The subscription package is no longer available.", false, null);
        if (await _db.TenantSubscriptions.AnyAsync(s => s.TenantId == subscription.TenantId
                && s.Id != subscription.Id && (s.Status == "active" || s.Status == "pending"), ct))
            return (false, "Another active or pending subscription exists for this tenant", false, null);
        if (await _db.PlatformSubscriptionInvoices.AnyAsync(invoice =>
                invoice.SubscriptionId == subscription.Id
                && invoice.Purpose == "renewal"
                && invoice.Status == "pending", ct))
            return (true, "A renewal payment is already pending confirmation.", true, null);

        var now = DateTimeOffset.UtcNow;
        var renewalPeriodStart = subscription.CurrentPeriodEnd > now
            ? subscription.CurrentPeriodEnd
            : now;
        var listedBaseAmount = renewalCycle == "annual"
            ? renewalPlan.AnnualPrice
            : renewalPlan.MonthlyPrice;
        if (listedBaseAmount is null)
            return (false, "The subscription package does not have a price for its billing cycle.", false, null);
        var baseAmount = ApplyPlanDiscount(renewalPlan, listedBaseAmount.Value);
        var nextPeriodEnd = renewalCycle == "annual"
            ? renewalPeriodStart.AddYears(1)
            : renewalPeriodStart.AddMonths(1);
        var addonAmount = _moduleBillingService is null
            ? 0
            : await _moduleBillingService.GetBillableAddonTotalAsync(
                subscription.TenantId, renewalPeriodStart, nextPeriodEnd, renewalPlan.Currency, ct);
        var renewalAmount = baseAmount + addonAmount;
        if (renewalAmount <= 0)
        {
            if (subscription.CurrentPeriodEnd > now)
            {
                subscription.Status = "active";
                if (subscription.AutoRenew)
                    subscription.NextPaymentAttempt = subscription.CurrentPeriodEnd;
                subscription.UpdatedAt = now;
                await _db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                PlatformModuleBillingService.InvalidateEntitlementCache();
                return (true, "No payment is required before the current period ends; access continues through that date.", false, null);
            }

            subscription.PlanId = renewalPlan.Id;
            subscription.Plan = renewalPlan;
            subscription.BillingCycle = renewalCycle;
            subscription.Amount = 0;
            subscription.Currency = renewalPlan.Currency;
            subscription.CurrentPeriodStart = renewalPeriodStart;
            subscription.CurrentPeriodEnd = nextPeriodEnd;
            subscription.PendingPlanId = null;
            subscription.PendingPlan = null;
            subscription.PendingBillingCycle = null;
            subscription.Status = "active";
            subscription.NextPaymentAttempt = subscription.AutoRenew ? nextPeriodEnd : null;
            subscription.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            PlatformModuleBillingService.InvalidateEntitlementCache();
            return (true, "No payment was required; your subscription has been renewed.", false, null);
        }

        var platformConfig = await GetActivePlatformBillingConfigAsync(ct);
        if (platformConfig is null || string.IsNullOrWhiteSpace(platformConfig.WebhookUrl))
            return (false, "Platform Admin must configure the platform payment provider and callback URL before renewing.", false, null);

        var previousPaymentMethod = subscription.TenantPaymentMethod;
        if (paymentDetails is null && subscription.AutoRenew
            && (platformConfig.Provider != "eganow" || previousPaymentMethod != "mobile_money"))
        {
            subscription.AutoRenew = false;
            subscription.NextPaymentAttempt = null;
            subscription.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return (false, "Automatic renewal was disabled because the platform payment method changed. Submit a new payment to continue.", false, null);
        }
        var paymentMethod = (paymentDetails?.PaymentMethod ?? subscription.TenantPaymentMethod)?.Trim().ToLowerInvariant();
        if (paymentMethod is not ("mobile_money" or "card"))
            return (false, "Select mobile money or card as the subscription debit method.", false, null);
        if (paymentMethod == "card" && platformConfig.Provider != "paystack")
            return (false, "Hosted card checkout is available when the platform payment provider is Paystack.", false, null);

        var paymentPhone = paymentDetails is null
            ? subscription.TenantPaymentPhone
            : paymentMethod == "mobile_money" ? paymentDetails.PaymentPhone?.Trim() : null;
        var paymentNetwork = paymentDetails is null
            ? subscription.TenantPaymentNetwork
            : paymentMethod == "mobile_money" ? paymentDetails.PaymentNetwork?.Trim() : null;
        var paymentEmail = paymentDetails?.PaymentEmail?.Trim() ?? subscription.TenantPaymentEmail;
        var paymentReturnUrl = paymentDetails?.PaymentReturnUrl ?? subscription.TenantPaymentReturnUrl;
        if (paymentMethod == "mobile_money"
            && (string.IsNullOrWhiteSpace(paymentPhone) || string.IsNullOrWhiteSpace(paymentNetwork)))
            return (false, "Select a mobile-money partner and enter the payer's phone number.", false, null);
        if (platformConfig.Provider == "paystack" && string.IsNullOrWhiteSpace(paymentEmail))
            return (false, "Enter an email address for Paystack checkout.", false, null);

        var gateway = CreatePlatformGateway(platformConfig);
        if (paymentMethod == "mobile_money")
        {
            var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
            if (!partners.Any(item => string.Equals(item.Code, paymentNetwork, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(item.AccountType, "momo", StringComparison.OrdinalIgnoreCase)))
                return (false, "Select a supported mobile-money partner from the platform payment provider.", false, null);
        }

        if (paymentDetails is not null)
        {
            var accountChanged = !string.Equals(previousPaymentMethod, paymentMethod, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(subscription.TenantPaymentPhone, paymentPhone, StringComparison.Ordinal)
                || !string.Equals(subscription.TenantPaymentNetwork, paymentNetwork, StringComparison.OrdinalIgnoreCase);
            subscription.TenantPaymentMethod = paymentMethod;
            subscription.TenantPaymentPhone = paymentPhone;
            subscription.TenantPaymentNetwork = paymentNetwork;
            subscription.TenantPaymentEmail = paymentEmail;
            subscription.TenantPaymentReturnUrl = paymentReturnUrl;
            if (accountChanged || previousPaymentMethod is "eganow" or "third_party_payout")
            {
                subscription.AutoRenew = false;
                subscription.NextPaymentAttempt = null;
            }
        }
        else
        {
            subscription.TenantPaymentMethod = paymentMethod;
        }

        if (subscription.AutoRenew
            && (paymentMethod != "mobile_money" || platformConfig.Provider != "eganow"))
        {
            subscription.AutoRenew = false;
            subscription.NextPaymentAttempt = null;
        }

        subscription.NextPaymentAttempt = null;
        var renewalPurpose = isInitialPayment ? "initial" : "renewal";
        var transactionReference = await GenerateSubscriptionReferenceAsync(
            renewalPlan.Id, renewalPurpose,
            Enum.Parse<PaymentGatewayProvider>(platformConfig.Provider, true),
            EganowTransactionDirection.Collection, ct);

        // Create renewal invoice
        var invoice = new PlatformSubscriptionInvoice
        {
            SubscriptionId = subscription.Id,
            TenantId = subscription.TenantId,
            Purpose = renewalPurpose,
            Amount = renewalAmount,
            Currency = renewalPlan.Currency,
            Status = "pending",
            Provider = platformConfig.Provider,
            GatewayConfigId = null,
            PaymentReference = transactionReference,
            PaymentMethod = paymentMethod,
            PaymentPhone = paymentPhone,
            PaymentNetwork = paymentNetwork,
            DueDate = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.PlatformSubscriptionInvoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await TryAddInvoiceLinesAsync(
            invoice, subscription, ct, renewalPlan, renewalCycle, renewalPeriodStart);

        var charge = await ChargePlatformSubscriptionAsync(platformConfig, subscription, invoice, ct);
        invoice.PaymentReference = charge.Reference ?? invoice.PaymentReference;
        invoice.ProviderReference = charge.ProviderReference;

        if (charge.Status == ChargeStatus.Pending)
        {
            subscription.NextPaymentAttempt = null;
            invoice.Status = "pending";
            invoice.FailureReason = null;
            invoice.UpdatedAt = now;
            if (subscription.Status != "active")
                subscription.Status = "pending";
            subscription.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);
            PlatformModuleBillingService.InvalidateEntitlementCache();
            return (true, charge.Error ?? "Subscription payment is awaiting platform provider confirmation.", true, charge.PaymentUrl);
        }
        else
        {
            subscription.NextPaymentAttempt = null;
            subscription.AutoRenew = false;
            subscription.Status = isInitialPayment ? "payment_failed" : "past_due";
            subscription.UpdatedAt = now;

            invoice.Status = "failed";
            invoice.FailureReason = charge.Error;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            PlatformModuleBillingService.InvalidateEntitlementCache();
            return (false, charge.Error, false, null);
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
        if (await _db.PlatformSubscriptionInvoices.AnyAsync(invoice =>
                invoice.SubscriptionId == subscription.Id && invoice.Status == "pending", ct))
            return (false, "A subscription payment is pending; wait for its result before cancelling.");

        var now = DateTimeOffset.UtcNow;
        subscription.Status = "cancelled";
        subscription.CancelledAt = now;
        subscription.CancelAtPeriodEnd = false;
        subscription.PendingPlanId = null;
        subscription.PendingPlan = null;
        subscription.PendingBillingCycle = null;
        subscription.AutoRenew = false;
        subscription.NextPaymentAttempt = null;
        subscription.UpdatedAt = now;

        await _db.SaveChangesAsync(ct);
        PlatformModuleBillingService.InvalidateEntitlementCache();
        return (true, null);
    }

    // ── Platform Billing Config ────────────────────────────────────

    public async Task<PlatformBillingConfigDto?> GetBillingConfigAsync(CancellationToken ct)
    {
        var config = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(c => c.IsActive, ct);
        if (config is null) return null;

        var settlementConfig = await _db.PlatformSettlementConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.ConfigKey == "default", ct);
        var payoutAccountNumberMasked = UnprotectAndMaskPlatformAccount(
            settlementConfig?.PayoutAccountNumberProtected
            ?? config.PayoutAccountNumberProtected);

        return new PlatformBillingConfigDto(
            config.Id, config.Provider, config.ApiBaseUrl, config.ApiUsername,
            !string.IsNullOrEmpty(config.ApiPassword),
            config.MerchantCode, config.WebhookUrl, config.IsActive,
            config.StrictModuleEntitlementEnforcement, config.EntitlementUiMode, config.UsageBillingMode, config.PublicStorefrontBypass,
            config.UpdatedAt,
            !string.IsNullOrEmpty(config.PayoutApiPassword), !string.IsNullOrEmpty(config.PayoutXAuth),
            settlementConfig?.PayoutPartnerCode ?? config.PayoutPartnerCode,
            settlementConfig?.PayoutAccountType ?? config.PayoutAccountType,
            settlementConfig?.PayoutAccountName ?? config.PayoutAccountName,
            payoutAccountNumberMasked,
            settlementConfig?.SettlementMode ?? config.SettlementMode);
    }

    public async Task<PlatformSettlementConfigDto> GetPlatformSettlementConfigAsync(CancellationToken ct)
    {
        var config = await _db.PlatformSettlementConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.ConfigKey == "default", ct);
        if (config is null)
            return new(null, null, null, null, null, "accumulate", null);

        return new PlatformSettlementConfigDto(
            config.PayoutPartnerCode,
            config.PayoutPartnerName,
            config.PayoutAccountType,
            config.PayoutAccountName,
            UnprotectAndMaskPlatformAccount(config.PayoutAccountNumberProtected),
            config.SettlementMode,
            config.UpdatedAt);
    }

    public async Task<(bool Success, string? Error)> UpsertPlatformSettlementConfigAsync(
        UpdatePlatformSettlementConfigRequest request, CancellationToken ct)
    {
        var partnerCode = request.PayoutPartnerCode?.Trim();
        var partnerName = request.PayoutPartnerName?.Trim();
        var accountType = request.PayoutAccountType?.Trim().ToLowerInvariant();
        var accountName = request.PayoutAccountName?.Trim();
        var settlementMode = request.SettlementMode?.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(partnerCode) || partnerCode.Length > 100)
            return (false, "A bank or mobile-money partner code of 1-100 characters is required.");
        if (string.IsNullOrWhiteSpace(partnerName) || partnerName.Length > 120)
            return (false, "The bank or mobile-money partner name is required and must be 120 characters or fewer.");
        if (accountType is not ("bank" or "momo"))
            return (false, "Beneficiary account type must be bank or momo.");
        if (string.IsNullOrWhiteSpace(accountName) || accountName.Length > 120)
            return (false, "Beneficiary account holder is required and must be 120 characters or fewer.");
        if (settlementMode is not ("immediate" or "accumulate"))
            return (false, "Settlement mode must be immediate or accumulate.");

        var config = await _db.PlatformSettlementConfigs
            .FirstOrDefaultAsync(item => item.ConfigKey == "default", ct);
        var accountNumber = request.PayoutAccountNumber?.Trim();
        if (accountNumber is { Length: > 256 })
            return (false, "Beneficiary account number must be 256 characters or fewer.");
        if (config is null && string.IsNullOrWhiteSpace(accountNumber))
            return (false, "Beneficiary account number is required.");
        if (config is not null
            && string.IsNullOrWhiteSpace(accountNumber)
            && string.IsNullOrWhiteSpace(config.PayoutAccountNumberProtected))
            return (false, "Beneficiary account number is required.");

        var now = DateTimeOffset.UtcNow;
        config ??= new PlatformSettlementConfig
        {
            ConfigKey = "default",
            CreatedAt = now
        };
        config.PayoutPartnerCode = partnerCode;
        config.PayoutPartnerName = partnerName;
        config.PayoutAccountType = accountType;
        config.PayoutAccountName = accountName;
        if (!string.IsNullOrWhiteSpace(accountNumber))
            config.PayoutAccountNumberProtected = _payoutAccountProtector.Protect(accountNumber);
        config.SettlementMode = settlementMode;
        config.UpdatedAt = now;
        if (_db.Entry(config).State == EntityState.Detached)
            _db.PlatformSettlementConfigs.Add(config);
        await _db.SaveChangesAsync(ct);
        return (true, null);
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
        if (invoice.GatewayConfigId is not null)
            return (true, "This tenant-provider invoice requires manual Platform Admin reconciliation.", invoice.Status);
        var timedOut = invoice.Status == "failed"
            && PaymentReconciliationPolicy.IsTimedOut(invoice.FailureReason);
        if (invoice.Status != "pending" && !timedOut)
            return (true, null, invoice.Status);
        if (string.IsNullOrWhiteSpace(invoice.PaymentReference))
            return (false, "Pending invoice has no provider transaction reference.", invoice.Status);
        if (_tenantContext is not TenantContext tenantContext)
            return (false, "Tenant context cannot be established for invoice reconciliation.", invoice.Status);
        tenantContext.Set(invoice.TenantId, "platform-billing-reconcile");

        PaymentStatusCheckResult? providerResult;
        if (invoice.GatewayConfigId is Guid gatewayConfigId)
        {
            var tenantGatewayConfig = await _db.TenantPaymentGatewayConfigs.AsNoTracking()
                .FirstOrDefaultAsync(config => config.Id == gatewayConfigId
                    && config.TenantId == invoice.TenantId
                    && config.ConfigurationPurpose == "third_party", ct);
            if (tenantGatewayConfig is null)
                return (false, "The invoice's tenant third-party gateway configuration is unavailable.", invoice.Status);
            if (_paymentGatewayFactory is null)
                return (false, "The tenant third-party payment gateway factory is unavailable.", invoice.Status);
            var gateway = _paymentGatewayFactory.CreateGateway(tenantGatewayConfig.Provider,
                new PluggableGatewayConfig(
                    tenantGatewayConfig.TenantId, tenantGatewayConfig.ApiUsername, tenantGatewayConfig.ApiPassword,
                    tenantGatewayConfig.XAuth, tenantGatewayConfig.WebhookUrl, tenantGatewayConfig.ApiBaseUrl,
                    tenantGatewayConfig.PayoutApiUsername, tenantGatewayConfig.PayoutApiPassword,
                    tenantGatewayConfig.PayoutXAuth));
            providerResult = await gateway.CheckPayoutStatusAsync(invoice.PaymentReference, ct);
        }
        else
        {
            var config = await _db.PlatformBillingConfigs.AsNoTracking()
                .FirstOrDefaultAsync(item => item.Provider == invoice.Provider, ct);
            if (config is null)
                return (false, $"Platform {invoice.Provider} billing credentials are not configured.", invoice.Status);
            providerResult = await CreatePlatformGateway(config)
                .CheckTransactionStatusAsync(invoice.PaymentReference, ct);
        }
        if (providerResult is null)
        {
            if (invoice.Status == "pending"
                && PaymentReconciliationPolicy.HasTimedOut(invoice.CreatedAt, DateTimeOffset.UtcNow))
            {
                var timedOutResult = await HandlePaymentWebhookAsync(
                    invoice.PaymentReference, invoice.Amount, "failed",
                    PaymentReconciliationPolicy.TimedOutFailureReason, ct, invoice.GatewayConfigId);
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
            ct,
            invoice.GatewayConfigId);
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
            .FirstOrDefaultAsync(item => item.Id == selectedInvoiceId
                && item.Status == "paid"
                && item.GatewayConfigId == null, ct);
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
        var settlementConfig = await _db.PlatformSettlementConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.ConfigKey == "default", ct);
        if (config is null || !HasPlatformBeneficiary(settlementConfig))
            return (false, "Configure the platform bank or mobile-money beneficiary account first.", null);
        if (string.IsNullOrWhiteSpace(config.WebhookUrl))
            return (false, "A public HTTPS callback URL is required for platform payouts.", null);

        var gateway = CreatePlatformGateway(config);
        var partnerCodeResult = await ResolvePlatformBeneficiaryPartnerCodeAsync(
            settlementConfig!, config, gateway, ct);
        if (partnerCodeResult.Code is null)
            return (false, partnerCodeResult.Error, null);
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
            accountNumber = _payoutAccountProtector.Unprotect(settlementConfig!.PayoutAccountNumberProtected!);
        }
        catch (CryptographicException ex)
        {
            _logger.LogError(ex, "Could not decrypt the platform payout account for invoice {InvoiceId}", selectedInvoiceId);
            return (false, "The saved platform payout account cannot be decrypted. Re-enter it in platform settlement settings.", null);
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
            PaypartnerCode = partnerCodeResult.Code,
            AccountType = settlementConfig!.PayoutAccountType!,
            AccountName = settlementConfig.PayoutAccountName!,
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
            .FirstOrDefaultAsync(item => item.Id == invoiceId
                && item.Status == "paid"
                && item.GatewayConfigId == null, ct);
        if (invoice is null)
            return;

        var config = await _db.PlatformBillingConfigs
            .FirstOrDefaultAsync(item => item.Provider == invoice.Provider, ct);
        var settlementConfig = await _db.PlatformSettlementConfigs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.ConfigKey == "default", ct);
        if (config is null || settlementConfig?.SettlementMode != "immediate")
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

    public async Task<(bool Success, string? Error, TenantSubscriptionPaymentOptions? Options)> GetSubscriptionPaymentOptionsAsync(
        Guid tenantId, CancellationToken ct)
    {
        var config = await GetActivePlatformBillingConfigAsync(ct);
        if (config is null)
            return (false, "Platform Admin must configure a platform payment provider before subscription payments can be made.", null);
        if (string.IsNullOrWhiteSpace(config.WebhookUrl))
            return (false, "The platform payment provider needs a callback URL before subscription payments can be made.", null);

        IPaymentGateway gateway;
        try
        {
            gateway = CreatePlatformGateway(config);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Platform payment gateway is unavailable while loading subscription payment options");
            return (false, "The platform payment gateway is unavailable.", null);
        }
        var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
        return (true, null, BuildSubscriptionPaymentOptions(config, partners));
    }

    internal static TenantSubscriptionPaymentOptions BuildSubscriptionPaymentOptions(
        PlatformBillingConfig platformConfig, IReadOnlyList<PaymentPartner> partners)
    {
        var momoPartners = partners
            .Where(item => string.Equals(item.AccountType, "momo", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var provider = platformConfig.Provider.ToLowerInvariant();
        return new TenantSubscriptionPaymentOptions(
            provider,
            SupportsEganowPayout: false,
            SupportsMobileMoney: momoPartners.Count > 0,
            SupportsHostedCardCheckout: provider == "paystack",
            SupportsAutoRenew: provider == "eganow" && momoPartners.Count > 0,
            Partners: momoPartners);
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

    private string? UnprotectAndMaskPlatformAccount(string? protectedAccountNumber)
    {
        if (string.IsNullOrWhiteSpace(protectedAccountNumber))
            return null;
        try
        {
            return MaskAccountNumber(_payoutAccountProtector.Unprotect(protectedAccountNumber));
        }
        catch (CryptographicException ex)
        {
            _logger.LogError(ex, "Could not decrypt the saved platform beneficiary account. Re-enter it in platform settlement settings.");
            return null;
        }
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
                i.FailureReason, i.DueDate, i.Purpose,
                i.Purpose == "renewal" && i.Status == "pending" && i.Subscription!.PendingPlan != null
                    ? i.Subscription.PendingPlan.PlanKey
                    : i.Subscription!.Plan!.PlanKey,
                i.PaidAt, i.CreatedAt, i.Provider, i.ProviderReference,
                i.PaymentPhone, i.PaymentNetwork, i.GatewayConfigId,
                i.ManualReconciledAt, i.ManualReconciledBy, i.ManualReconciliationReference))
            .ToListAsync(ct);
    }

    public async Task<(bool Success, string? Error)> ManuallyReconcileInvoiceAsync(
        Guid invoiceId, string adminId, string? externalReference, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(adminId))
            return (false, "An authenticated Platform Admin identity is required.");
        if (externalReference?.Length > 120)
            return (false, "External payment reference must be 120 characters or fewer.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var invoice = await _db.PlatformSubscriptionInvoices
            .FromSqlInterpolated($"SELECT * FROM platform_subscription_invoices WHERE id = {invoiceId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (invoice is null)
            return (false, "Subscription invoice not found.");
        if (invoice.GatewayConfigId is null)
            return (false, "Only tenant third-party subscription invoices can be manually reconciled here.");
        if (invoice.Status != "pending")
            return (false, $"Only pending invoices can be reconciled; current status is '{invoice.Status}'.");
        if (string.IsNullOrWhiteSpace(invoice.PaymentReference))
            return (false, "The invoice has no payment reference to reconcile.");

        var subscription = await _db.TenantSubscriptions
            .FromSqlInterpolated($"SELECT * FROM tenant_subscriptions WHERE id = {invoice.SubscriptionId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (subscription is null)
            return (false, "The subscription associated with this invoice was not found.");
        await _db.Entry(subscription).Reference(item => item.PendingPlan).LoadAsync(ct);
        if (await _db.TenantSubscriptions.AnyAsync(item => item.TenantId == invoice.TenantId
                && item.Id != subscription.Id && (item.Status == "active" || item.Status == "pending"), ct))
            return (false, "Another active or pending subscription exists for this tenant.");

        var now = DateTimeOffset.UtcNow;
        if (invoice.Purpose == "renewal" && subscription.LastPaymentAt is not null)
        {
            if (subscription.PendingPlanId.HasValue && subscription.PendingPlan is null)
                return (false, "The scheduled package was not found; payment cannot be reconciled.");
            var nextBillingCycle = subscription.PendingPlan is null
                ? subscription.BillingCycle
                : subscription.PendingBillingCycle ?? subscription.BillingCycle;
            var nextPeriodStart = subscription.CurrentPeriodEnd > now
                ? subscription.CurrentPeriodEnd
                : now;
            subscription.CurrentPeriodStart = nextPeriodStart;
            subscription.CurrentPeriodEnd = nextBillingCycle == "annual"
                ? nextPeriodStart.AddYears(1)
                : nextPeriodStart.AddMonths(1);
            if (subscription.PendingPlan is not null)
            {
                subscription.PlanId = subscription.PendingPlan.Id;
                subscription.Plan = subscription.PendingPlan;
                subscription.BillingCycle = nextBillingCycle;
                subscription.Currency = subscription.PendingPlan.Currency;
                subscription.PendingPlanId = null;
                subscription.PendingPlan = null;
                subscription.PendingBillingCycle = null;
            }
        }
        else
        {
            subscription.CurrentPeriodStart = now;
            subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
                ? now.AddYears(1)
                : now.AddMonths(1);
        }
        subscription.Amount = invoice.Amount;
        subscription.Currency = invoice.Currency;

        invoice.Status = "paid";
        invoice.PaidAt = now;
        invoice.ManualReconciledBy = adminId.Trim();
        invoice.ManualReconciledAt = now;
        invoice.ManualReconciliationReference = string.IsNullOrWhiteSpace(externalReference)
            ? null
            : externalReference.Trim();
        invoice.FailureReason = null;
        invoice.UpdatedAt = now;

        subscription.Status = "active";
        subscription.CancelAtPeriodEnd = false;
        subscription.LastPaymentAt = now;
        subscription.LastPaymentReference = invoice.PaymentReference;
        var autoRenewPlatformConfig = await GetActivePlatformBillingConfigAsync(ct);
        subscription.NextPaymentAttempt = subscription.AutoRenew
            && subscription.TenantPaymentMethod == "mobile_money"
            && autoRenewPlatformConfig?.Provider == "eganow"
            ? subscription.CurrentPeriodEnd.AddDays(-3)
            : null;
        subscription.UpdatedAt = now;

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        PlatformModuleBillingService.InvalidateEntitlementCache();
        return (true, null);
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
                && item.PaymentReference == webhookEvent.ProviderPaymentIntentId
                && item.GatewayConfigId == null, ct);
        if (invoice is null)
            return (false, "No matching platform invoice or payout was found for this webhook.", null);
        var paymentStatus = await gateway.CheckTransactionStatusAsync(invoice.PaymentReference!, ct);
        if (paymentStatus is null || paymentStatus.Status == PaymentCheckStatus.Pending)
            return (true, null, "pending");
        var normalizedStatus = paymentStatus.Status == PaymentCheckStatus.Succeeded ? "successful" : "failed";
        var handled = await HandlePaymentWebhookAsync(
            invoice.PaymentReference!, amount, normalizedStatus,
            paymentStatus.FailureReason ?? webhookEvent.FailureReason, ct, invoice.GatewayConfigId);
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
        string transactionRef, decimal? amount, string status, string? failureReason, CancellationToken ct,
        Guid? expectedGatewayConfigId = null)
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
            .FromSqlInterpolated($"SELECT * FROM platform_subscription_invoices WHERE payment_reference = {transactionRef} AND gateway_config_id IS NOT DISTINCT FROM {expectedGatewayConfigId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (invoice is null)
        {
            if (expectedGatewayConfigId.HasValue)
                return (false, "Subscription invoice was not found for the verified tenant gateway.");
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
        if (invoice.GatewayConfigId is not null)
        {
            await transaction.CommitAsync(ct);
            return (true, null);
        }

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
                var previousPeriodEnd = subscription.CurrentPeriodEnd;
                var changedPlan = subscription.PendingPlanId.HasValue
                    ? await _db.PlatformSubscriptionPlans.FirstOrDefaultAsync(
                        plan => plan.Id == subscription.PendingPlanId.Value, ct)
                    : null;
                if (subscription.PendingPlanId.HasValue && changedPlan is null)
                    return (false, "The scheduled package was not found; payment was recorded but the plan change could not be applied.");
                var nextBillingCycle = changedPlan is null
                    ? subscription.BillingCycle
                    : subscription.PendingBillingCycle ?? subscription.BillingCycle;
                var nextPeriodStart = previousPeriodEnd > now ? previousPeriodEnd : now;
                var nextPeriodEnd = nextBillingCycle == "annual"
                    ? nextPeriodStart.AddYears(1)
                    : nextPeriodStart.AddMonths(1);
                subscription.CurrentPeriodStart = nextPeriodStart;
                subscription.CurrentPeriodEnd = nextPeriodEnd;
                if (changedPlan is not null)
                {
                    subscription.PlanId = changedPlan.Id;
                    subscription.Plan = changedPlan;
                    subscription.BillingCycle = nextBillingCycle;
                    subscription.Currency = changedPlan.Currency;
                    subscription.PendingPlanId = null;
                    subscription.PendingPlan = null;
                    subscription.PendingBillingCycle = null;
                }
                subscription.Amount = invoice.Amount;
                subscription.Currency = invoice.Currency;
                subscription.NextPaymentAttempt = subscription.AutoRenew
                    && invoice.Provider == "eganow"
                    && invoice.PaymentMethod == "mobile_money"
                    ? nextPeriodEnd.AddDays(-3)
                    : null;
                if (subscription.AutoRenew && subscription.NextPaymentAttempt is null)
                    subscription.AutoRenew = false;
            }
            else if (subscription.LastPaymentAt is null)
            {
                subscription.CurrentPeriodStart = now;
                subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
                    ? now.AddYears(1)
                    : now.AddMonths(1);
                subscription.NextPaymentAttempt = subscription.AutoRenew
                    ? subscription.CurrentPeriodEnd.AddDays(-3)
                    : null;
                subscription.Amount = invoice.Amount;
                subscription.Currency = invoice.Currency;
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
            subscription.AutoRenew = false;
            subscription.NextPaymentAttempt = null;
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
        PlatformModuleBillingService.InvalidateEntitlementCache();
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

    private async Task TryAddInvoiceLinesAsync(
        PlatformSubscriptionInvoice invoice,
        TenantSubscription subscription,
        CancellationToken ct,
        PlatformSubscriptionPlan? planOverride = null,
        string? billingCycleOverride = null,
        DateTimeOffset? periodStartOverride = null)
    {
        if (_moduleBillingService == null) return;
        try
        {
            var lines = await _moduleBillingService.BuildInvoiceLinesAsync(
                invoice, subscription, ct, planOverride, billingCycleOverride, periodStartOverride);
            if (lines.Count == 0) return;
            _db.PlatformSubscriptionInvoiceLines.AddRange(lines);
            await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to build invoice lines for invoice {InvoiceId}", invoice.Id);
        }
    }

    private Task<bool> HasPendingRenewalInvoiceAsync(Guid subscriptionId, CancellationToken ct) =>
        _db.PlatformSubscriptionInvoices.AnyAsync(invoice =>
            invoice.SubscriptionId == subscriptionId
            && invoice.Purpose == "renewal"
            && invoice.Status == "pending", ct);

    private Task<bool> HasBillableAddonAsync(
        Guid tenantId, DateTimeOffset periodStart, DateTimeOffset periodEnd, CancellationToken ct) =>
        _db.TenantModuleSubscriptions.AnyAsync(addon =>
            addon.TenantId == tenantId
            && addon.Status == "active"
            && addon.Source == "addon"
            && addon.Amount > 0
            && addon.StartsAt < periodEnd
            && (addon.EndsAt == null || addon.EndsAt > periodStart), ct);

    private async Task<ChargeResult> ChargePlatformSubscriptionAsync(
        PlatformBillingConfig platformConfig,
        TenantSubscription subscription,
        PlatformSubscriptionInvoice invoice,
        CancellationToken ct)
    {
        var providerName = platformConfig.Provider;
        var transactionRef = invoice.PaymentReference
            ?? await GenerateSubscriptionReferenceAsync(
                subscription.PlanId, invoice.Purpose,
                Enum.Parse<PaymentGatewayProvider>(platformConfig.Provider, true),
                EganowTransactionDirection.Collection, ct);
        var paymentMethod = subscription.TenantPaymentMethod;
        if (paymentMethod is not ("mobile_money" or "card"))
            return new(ChargeStatus.Failed, transactionRef, "The subscription debit method is not supported.");
        if (paymentMethod == "card" && platformConfig.Provider != "paystack")
            return new(ChargeStatus.Failed, transactionRef, "Hosted card checkout requires Paystack as the platform payment provider.");
        if (paymentMethod == "mobile_money"
            && (string.IsNullOrWhiteSpace(subscription.TenantPaymentPhone)
                || string.IsNullOrWhiteSpace(subscription.TenantPaymentNetwork)))
            return new(ChargeStatus.Failed, transactionRef, "The mobile-money debit account is incomplete.");
        if (platformConfig.Provider == "paystack" && string.IsNullOrWhiteSpace(subscription.TenantPaymentEmail))
            return new(ChargeStatus.Failed, transactionRef, "The Paystack checkout email is missing.");

        try
        {
            var gateway = CreatePlatformGateway(platformConfig);
            if (paymentMethod == "mobile_money")
            {
                var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
                if (!partners.Any(item => string.Equals(item.Code, subscription.TenantPaymentNetwork, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(item.AccountType, "momo", StringComparison.OrdinalIgnoreCase)))
                    return new(ChargeStatus.Failed, transactionRef, "The mobile-money partner is not available from the platform payment provider.");
            }

            var details = new PaymentCollectionDetails(
                paymentMethod == "mobile_money" ? subscription.TenantPaymentNetwork! : string.Empty,
                paymentMethod == "mobile_money" ? subscription.TenantPaymentPhone! : string.Empty,
                Email: subscription.TenantPaymentEmail,
                Narration: $"Platform subscription invoice {invoice.Id:N}",
                TransactionId: transactionRef,
                Channel: paymentMethod == "card" ? "card" : "mobile_money",
                CallbackUrl: paymentMethod == "card" ? subscription.TenantPaymentReturnUrl : null);

            invoice.PaymentReference = transactionRef;
            invoice.Provider = providerName;
            invoice.GatewayConfigId = null;
            invoice.PaymentMethod = paymentMethod;
            invoice.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);

            var result = await gateway.CreatePaymentIntentAsync(
                invoice.Amount, invoice.Currency, subscription.TenantId, invoice.Id, details, ct);
            if (!result.Success)
                return new(ChargeStatus.Failed, transactionRef, result.Error ?? "The platform payment provider rejected the request.");
            return new(ChargeStatus.Pending, result.ProviderPaymentIntentId ?? transactionRef,
                "Payment request sent through the platform provider. Access will activate after the provider confirms success.",
                result.ProviderPaymentIntentId, result.ClientSecret);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Error initiating platform subscription collection for invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Pending, transactionRef,
                "The provider could not confirm the payment request. Payment status is being reconciled.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Platform payment provider timed out for subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Pending, transactionRef,
                "The provider did not confirm the payment request in time. Payment status is being reconciled.");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Invalid platform payment response for subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Pending, transactionRef,
                "The provider returned an invalid response. Payment status is being reconciled.");
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Invalid platform payment configuration for subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Failed, transactionRef, "The platform payment provider configuration is invalid.");
        }
    }

    private async Task<(string? Code, string? Error)> ResolvePlatformBeneficiaryPartnerCodeAsync(
        PlatformSettlementConfig settlementConfig,
        PlatformBillingConfig billingConfig,
        IPaymentGateway gateway,
        CancellationToken ct)
    {
        var partners = await gateway.GetPartnersAsync("GH0233", true, ct);
        var matches = partners.Where(partner =>
                string.Equals(partner.AccountType, settlementConfig.PayoutAccountType, StringComparison.OrdinalIgnoreCase)
                && ((!string.IsNullOrWhiteSpace(settlementConfig.PayoutPartnerName)
                        && string.Equals(partner.Name?.Trim(), settlementConfig.PayoutPartnerName.Trim(), StringComparison.OrdinalIgnoreCase))
                    || string.IsNullOrWhiteSpace(settlementConfig.PayoutPartnerName)
                        && string.Equals(partner.Code, settlementConfig.PayoutPartnerCode, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        return matches.Count switch
        {
            1 => (matches[0].Code, null),
            0 => (null, $"The platform {billingConfig.Provider} provider does not have the configured beneficiary partner."),
            _ => (null, $"The configured platform beneficiary partner is ambiguous for {billingConfig.Provider}.")
        };
    }

    private static bool HasPlatformBeneficiary(PlatformSettlementConfig? config) =>
        config is not null
        && !string.IsNullOrWhiteSpace(config.PayoutPartnerCode)
        && config.PayoutAccountType is "bank" or "momo"
        && !string.IsNullOrWhiteSpace(config.PayoutAccountName)
        && !string.IsNullOrWhiteSpace(config.PayoutAccountNumberProtected);

    private async Task<string> GenerateSubscriptionReferenceAsync(
        Guid planId, string purpose, PaymentGatewayProvider provider,
        EganowTransactionDirection direction, CancellationToken ct)
    {
        var planKey = await _db.PlatformSubscriptionPlans.AsNoTracking()
            .Where(item => item.Id == planId)
            .Select(item => item.PlanKey)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(planKey))
            throw new InvalidOperationException("Subscription plan was not found while generating a payment reference.");

        var productType = $"{planKey}{purpose}";
        var transactionRef = provider == PaymentGatewayProvider.Eganow
            ? EganowTransactionIdGenerator.ForPlatform(productType, direction, DateTimeOffset.UtcNow)
            : Guid.NewGuid().ToString("N");
        while (await _db.PlatformSubscriptionInvoices.AnyAsync(item => item.PaymentReference == transactionRef, ct))
        {
            transactionRef = provider == PaymentGatewayProvider.Eganow
                ? EganowTransactionIdGenerator.ForPlatform(productType, direction, DateTimeOffset.UtcNow)
                : Guid.NewGuid().ToString("N");
        }
        return transactionRef;
    }

    private Task<PlatformBillingConfig?> GetActivePlatformBillingConfigAsync(CancellationToken ct) =>
        _db.PlatformBillingConfigs.AsNoTracking()
            .Where(config => config.IsActive)
            .OrderByDescending(config => config.UpdatedAt)
            .FirstOrDefaultAsync(ct);

    private Task<TenantPaymentGatewayConfig?> GetActiveThirdPartyGatewayConfigAsync(Guid tenantId, CancellationToken ct) =>
        _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(config => config.TenantId == tenantId
                && config.ConfigurationPurpose == "third_party"
                && config.IsThirdPartyPaymentActive)
            .OrderBy(config => config.ServiceLabel == "" ? 0 : 1)
            .ThenBy(config => config.ServiceLabel)
            .FirstOrDefaultAsync(ct);

    private static bool IsCurrentSubscriptionConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: CurrentSubscriptionIndexName
        };

}
