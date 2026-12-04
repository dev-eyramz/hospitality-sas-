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
    string? PayoutPartnerCode = null, string? PayoutPartnerName = null,
    string? PayoutAccountType = null, string? PayoutAccountName = null,
    bool HasPayoutAccountNumber = false);

public record TenantSubscriptionDto(
    Guid Id, Guid TenantId, string TenantName, string Subdomain,
    string PlanKey, string PlanName, string Status, string BillingCycle,
    decimal Amount, string Currency,
    DateTimeOffset CurrentPeriodStart, DateTimeOffset CurrentPeriodEnd,
    DateTimeOffset? CancelledAt, DateTimeOffset? LastPaymentAt,
    string? TenantPaymentMethod, string? TenantPaymentPhone,
    DateTimeOffset CreatedAt, bool AutoRenew = false,
    string? TenantPaymentNetwork = null, bool SupportsAutoRenew = false);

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
    IReadOnlyList<PaymentPartner> Partners,
    bool SupportsTenantPayout = false, bool SupportsExternalPayment = true);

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
    string? PaymentEmail = null, string? PaymentReturnUrl = null);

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
    string? PayoutPartnerCode = null,
    string? PayoutPartnerName = null,
    string? PayoutAccountType = null,
    string? PayoutAccountName = null,
    string? PayoutAccountNumber = null,
    bool ClearPayoutDestination = false);

/// <summary>
/// Service for managing platform subscription billing. Handles plan
/// listing, tenant subscription creation/management, and the platform's
/// own collection and settlement configuration. Subscription payments use
/// package receiving accounts and require manual reconciliation.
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
                    Active = group.Count(subscription => subscription.Status == "active")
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
            PayoutPartnerCode: includeInactive ? p.PayoutPartnerCode : null,
            PayoutPartnerName: includeInactive ? p.PayoutPartnerName : null,
            PayoutAccountType: includeInactive ? p.PayoutAccountType : null,
            PayoutAccountName: includeInactive ? p.PayoutAccountName : null,
            HasPayoutAccountNumber: includeInactive && !string.IsNullOrEmpty(p.PayoutAccountNumberProtected))).ToList();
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
        if (!TrySetPlanPayoutDestination(plan, request, out var payoutDestinationError))
            return (false, payoutDestinationError, null);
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
            PayoutPartnerCode: plan.PayoutPartnerCode,
            PayoutPartnerName: plan.PayoutPartnerName,
            PayoutAccountType: plan.PayoutAccountType,
            PayoutAccountName: plan.PayoutAccountName,
            HasPayoutAccountNumber: !string.IsNullOrEmpty(plan.PayoutAccountNumberProtected)));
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
        if (!TrySetPlanPayoutDestination(plan, request, out var payoutDestinationError))
            return (false, payoutDestinationError, null);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        plan.PlanKey = planKey;
        plan.DisplayName = displayName;
        plan.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        plan.MonthlyPrice = request.MonthlyPrice;
        plan.AnnualPrice = request.AnnualPrice;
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

    private bool TrySetPlanPayoutDestination(
        PlatformSubscriptionPlan plan,
        SaveSubscriptionPlanRequest request,
        out string? error)
    {
        error = null;
        if (request.ClearPayoutDestination)
        {
            plan.PayoutPartnerCode = null;
            plan.PayoutPartnerName = null;
            plan.PayoutAccountType = null;
            plan.PayoutAccountName = null;
            plan.PayoutAccountNumberProtected = null;
            return true;
        }

        var partnerCode = request.PayoutPartnerCode?.Trim();
        var partnerName = request.PayoutPartnerName?.Trim();
        var accountType = request.PayoutAccountType?.Trim().ToLowerInvariant();
        var accountName = request.PayoutAccountName?.Trim();
        var accountNumber = request.PayoutAccountNumber?.Trim();
        var hasAnyDetails = new[] { partnerCode, partnerName, accountName, accountNumber }
            .Any(value => !string.IsNullOrWhiteSpace(value));
        if (!hasAnyDetails)
            return true;

        if (string.IsNullOrWhiteSpace(partnerCode)
            || string.IsNullOrWhiteSpace(partnerName)
            || accountType is not ("bank" or "momo")
            || string.IsNullOrWhiteSpace(accountName))
        {
            error = "Complete the package receiving account provider, type, and account holder.";
            return false;
        }
        if (partnerCode.Length > 100 || partnerName.Length > 120 || accountName.Length > 120)
        {
            error = "Package receiving account details exceed the allowed length.";
            return false;
        }
        if (accountNumber is { Length: > 256 })
        {
            error = "Package receiving account number must be 256 characters or fewer.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(accountNumber)
            && string.IsNullOrWhiteSpace(plan.PayoutAccountNumberProtected))
        {
            error = "Package receiving account number is required.";
            return false;
        }

        plan.PayoutPartnerCode = partnerCode;
        plan.PayoutPartnerName = partnerName;
        plan.PayoutAccountType = accountType;
        plan.PayoutAccountName = accountName;
        if (!string.IsNullOrWhiteSpace(accountNumber))
            plan.PayoutAccountNumberProtected = _payoutAccountProtector.Protect(accountNumber);
        return true;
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
                x.s.CreatedAt, x.s.AutoRenew, x.s.TenantPaymentNetwork,
                false))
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
                x.s.CreatedAt, x.s.AutoRenew, x.s.TenantPaymentNetwork,
                false))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<(bool Success, string? Error)> SetAutoRenewAsync(
        Guid tenantId, bool autoRenew, CancellationToken ct)
    {
        if (autoRenew)
            return (false, "Automatic subscription payments are disabled. Renewals require payment and Platform Admin confirmation.");

        var subscription = await _db.TenantSubscriptions
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Status == "active", ct);
        if (subscription is null)
            return (false, "An active subscription is required to change auto-renewal.");

        subscription.AutoRenew = autoRenew;
        subscription.NextPaymentAttempt = null;
        subscription.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<(bool Success, string? Error, bool Pending, string? PaymentUrl)> ProcessTenantRenewalAsync(
        Guid tenantId, CancellationToken ct)
    {
        var subscriptionId = await _db.TenantSubscriptions.AsNoTracking()
            .Where(item => item.TenantId == tenantId
                && (item.Status == "active" || item.Status == "past_due" || item.Status == "payment_failed"))
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefaultAsync(ct);
        if (subscriptionId is null)
            return (false, "No subscription is available to renew.", false, null);
        return await ProcessRenewalAsync(subscriptionId.Value, ct);
    }

    /// <summary>Create a pending subscription payment using a tenant payout API or an external route.</summary>
    public async Task<CreateSubscriptionResult> CreateSubscriptionAsync(
        CreateSubscriptionRequest request, CancellationToken ct)
    {
        if (request.BillingCycle is not ("monthly" or "annual"))
            return new(false, "Billing cycle must be monthly or annual.", null, null, false);
        var paymentMethod = request.PaymentMethod?.Trim().ToLowerInvariant();
        if (paymentMethod is not ("tenant_payout" or "external"))
            return new(false, "Select a tenant payout account or an external payment route.", null, null, false);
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

        // Determine the package price based on billing cycle
        var listedBaseAmount = request.BillingCycle == "annual" ? plan.AnnualPrice : plan.MonthlyPrice;
        if (listedBaseAmount is null)
            return new(false,
                $"{(request.BillingCycle == "annual" ? "Annual" : "Monthly")} pricing is not configured for {plan.DisplayName}.",
                null, null, false);
        var baseAmount = ApplyPlanDiscount(plan, listedBaseAmount.Value);

        var payoutGatewayConfig = paymentMethod == "tenant_payout"
            ? await GetActiveBusinessPaymentGatewayConfigAsync(request.TenantId, ct)
            : null;
        if (paymentMethod == "tenant_payout" && payoutGatewayConfig is null)
            return new(false, "No active tenant payout API is configured for this tenant.", null, null, false);
        if (paymentMethod == "tenant_payout" && string.IsNullOrWhiteSpace(payoutGatewayConfig!.WebhookUrl))
            return new(false, "The selected tenant payout API needs a payment callback URL before payments can be made.", null, null, false);
        if (paymentMethod == "tenant_payout" && _paymentGatewayFactory is null)
            return new(false, "The tenant payout API is unavailable.", null, null, false);

        // Calculate billing period
        var now = DateTimeOffset.UtcNow;
        var periodEnd = request.BillingCycle == "annual"
            ? now.AddYears(1)
            : now.AddMonths(1);
        var addonAmount = _moduleBillingService is null
            ? 0
            : await _moduleBillingService.GetBillableAddonTotalAsync(
                request.TenantId, now, periodEnd, plan.Currency, ct);
        var amount = baseAmount + addonAmount;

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
            TenantPaymentPhone = null,
            TenantPaymentNetwork = null,
            TenantPaymentEmail = null,
            TenantPaymentReturnUrl = null,
            AutoRenew = false,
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
            Amount = amount,
            Currency = plan.Currency,
            Status = "pending",
            Provider = payoutGatewayConfig?.Provider.ToString().ToLowerInvariant() ?? "external",
            GatewayConfigId = payoutGatewayConfig?.Id,
            PaymentReference = payoutGatewayConfig is null
                ? $"EXT-{Guid.NewGuid():N}"
                : await GenerateSubscriptionReferenceAsync(
                    request.PlanId, "initial", payoutGatewayConfig.Provider,
                    EganowTransactionDirection.Payout, ct),
            PaymentMethod = paymentMethod,
            DueDate = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.PlatformSubscriptionInvoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        await TryAddInvoiceLinesAsync(invoice, subscription, ct);

        var charge = paymentMethod == "tenant_payout"
            ? await ChargePackageSubscriptionPayoutAsync(payoutGatewayConfig!, plan, subscription, invoice, ct)
            : new ChargeResult(ChargeStatus.Pending, invoice.PaymentReference,
                "Complete payment through your external payment route. Platform Admin will confirm receipt before activating access.");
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
            return new(true, charge.Error ?? "Payment is awaiting Platform Admin reconciliation.", subscription.Id, "pending", false, charge.PaymentUrl);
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

    /// <summary>
    /// Process a subscription renewal payment.
    /// </summary>
    public async Task<(bool Success, string? Error, bool Pending, string? PaymentUrl)> ProcessRenewalAsync(Guid subscriptionId, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var subscription = await _db.TenantSubscriptions
            .FromSqlInterpolated($"SELECT * FROM tenant_subscriptions WHERE id = {subscriptionId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (subscription is null)
            return (false, "Subscription not found", false, null);
        await _db.Entry(subscription).Reference(item => item.Plan).LoadAsync(ct);

        var isInitialPayment = subscription.LastPaymentAt is null;
        if (subscription.Status is not ("active" or "past_due" or "payment_failed")
            || (subscription.Status == "active" && isInitialPayment)
            || (subscription.Status == "payment_failed" && !isInitialPayment))
            return (false, "Subscription is not eligible for a payment retry", false, null);
        if (await _db.TenantSubscriptions.AnyAsync(s => s.TenantId == subscription.TenantId
                && s.Id != subscription.Id && (s.Status == "active" || s.Status == "pending"), ct))
            return (false, "Another active or pending subscription exists for this tenant", false, null);
        if (await _db.PlatformSubscriptionInvoices.AnyAsync(invoice =>
                invoice.SubscriptionId == subscription.Id
                && invoice.Purpose == "renewal"
                && invoice.Status == "pending", ct))
            return (true, "A renewal payment is already pending confirmation.", true, null);

        var paymentMethod = NormalizeRenewalPaymentMethod(subscription.TenantPaymentMethod);
        subscription.TenantPaymentMethod = paymentMethod;
        TenantPaymentGatewayConfig? tenantPayoutConfig = null;
        if (paymentMethod == "tenant_payout")
        {
            tenantPayoutConfig = await GetActiveBusinessPaymentGatewayConfigAsync(subscription.TenantId, ct);
            if (tenantPayoutConfig is null || string.IsNullOrWhiteSpace(tenantPayoutConfig.WebhookUrl))
                return (false, "Configure an active tenant payout API and callback URL before renewing.", false, null);
        }

        var listedBaseAmount = subscription.BillingCycle == "annual"
            ? subscription.Plan?.AnnualPrice
            : subscription.Plan?.MonthlyPrice;
        if (listedBaseAmount is null)
            return (false, "The subscription package does not have a price for its billing cycle.", false, null);
        var baseAmount = subscription.Plan is null
            ? listedBaseAmount.Value
            : ApplyPlanDiscount(subscription.Plan, listedBaseAmount.Value);
        var nextPeriodEnd = subscription.BillingCycle == "annual"
            ? subscription.CurrentPeriodEnd.AddYears(1)
            : subscription.CurrentPeriodEnd.AddMonths(1);
        var addonAmount = _moduleBillingService is null
            ? 0
            : await _moduleBillingService.GetBillableAddonTotalAsync(
                subscription.TenantId, subscription.CurrentPeriodEnd, nextPeriodEnd, subscription.Currency, ct);
        var renewalAmount = baseAmount + addonAmount;
        subscription.Amount = renewalAmount;
        subscription.NextPaymentAttempt = null;
        var renewalPurpose = isInitialPayment ? "initial" : "renewal";
        var transactionReference = tenantPayoutConfig is null
            ? $"EXT-{Guid.NewGuid():N}"
            : await GenerateSubscriptionReferenceAsync(
                subscription.PlanId, renewalPurpose, tenantPayoutConfig.Provider,
                EganowTransactionDirection.Payout, ct);

        // Create renewal invoice
        var now = DateTimeOffset.UtcNow;
        var invoice = new PlatformSubscriptionInvoice
        {
            SubscriptionId = subscription.Id,
            TenantId = subscription.TenantId,
            Purpose = renewalPurpose,
            Amount = renewalAmount,
            Currency = subscription.Currency,
            Status = "pending",
            Provider = tenantPayoutConfig?.Provider.ToString().ToLowerInvariant() ?? "external",
            GatewayConfigId = tenantPayoutConfig?.Id,
            PaymentReference = transactionReference,
            PaymentMethod = paymentMethod,
            DueDate = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.PlatformSubscriptionInvoices.Add(invoice);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await TryAddInvoiceLinesAsync(invoice, subscription, ct);

        var charge = paymentMethod switch
        {
            "tenant_payout" => await ChargePackageSubscriptionPayoutAsync(
                tenantPayoutConfig!, subscription.Plan!, subscription, invoice, ct),
            "external" => new ChargeResult(ChargeStatus.Pending, invoice.PaymentReference,
                "Complete payment through your external payment route. Platform Admin will confirm receipt before renewing access."),
            _ => throw new InvalidOperationException($"Unsupported subscription payment method '{paymentMethod}'.")
        };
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
            return (true, charge.Error ?? "Subscription payment is awaiting Platform Admin reconciliation.", true, charge.PaymentUrl);
        }
        else
        {
            subscription.NextPaymentAttempt = null;
            subscription.Status = isInitialPayment ? "payment_failed" : "past_due";
            subscription.UpdatedAt = now;

            invoice.Status = "failed";
            invoice.FailureReason = charge.Error;
            invoice.UpdatedAt = now;

            await _db.SaveChangesAsync(ct);
            return (false, charge.Error, false, null);
        }
    }

    internal static string NormalizeRenewalPaymentMethod(string? paymentMethod) =>
        paymentMethod?.Trim().ToLowerInvariant() switch
        {
            "tenant_payout" => "tenant_payout",
            "external" => "external",
            "third_party_payout" or "eganow" => "tenant_payout",
            _ => "external"
        };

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
        subscription.AutoRenew = false;
        subscription.NextPaymentAttempt = null;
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
        if (invoice.PaymentMethod == "external")
            return (true, "This external-payment invoice requires manual Platform Admin reconciliation.", invoice.Status);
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
        var config = await GetActiveBusinessPaymentGatewayConfigAsync(tenantId, ct);
        var gateway = config is not null && _paymentGatewayFactory is not null
            ? _paymentGatewayFactory.CreateGateway(config.Provider, new PluggableGatewayConfig(
                config.TenantId, config.ApiUsername, config.ApiPassword, config.XAuth, config.WebhookUrl,
                config.ApiBaseUrl, config.PayoutApiUsername, config.PayoutApiPassword, config.PayoutXAuth))
            : null;
        IReadOnlyList<PaymentPartner> partners = gateway is null
            ? Array.Empty<PaymentPartner>()
            : await gateway.GetPartnersAsync("GH0233", false, ct);
        var momoPartners = partners
            .Where(item => string.Equals(item.AccountType, "momo", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var payoutPartners = gateway is null
            ? Array.Empty<PaymentPartner>()
            : await gateway.GetPartnersAsync("GH0233", true, ct);
        return (true, null, new TenantSubscriptionPaymentOptions(
            config?.Provider.ToString().ToLowerInvariant() ?? "external",
            config is not null && payoutPartners.Count > 0,
            momoPartners.Count > 0,
            config?.Provider == PaymentGatewayProvider.Paystack,
            false,
            momoPartners,
            config is not null && payoutPartners.Count > 0,
            true));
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
                i.FailureReason, i.DueDate, i.Purpose, i.Subscription!.Plan!.PlanKey,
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
        if (invoice.GatewayConfigId is null && invoice.PaymentMethod != "external")
            return (false, "Only tenant-provider or external subscription invoices can be manually reconciled here.");
        if (invoice.Status != "pending")
            return (false, $"Only pending invoices can be reconciled; current status is '{invoice.Status}'.");
        if (string.IsNullOrWhiteSpace(invoice.PaymentReference))
            return (false, "The invoice has no payment reference to reconcile.");

        var subscription = await _db.TenantSubscriptions
            .FirstOrDefaultAsync(item => item.Id == invoice.SubscriptionId, ct);
        if (subscription is null)
            return (false, "The subscription associated with this invoice was not found.");
        if (await _db.TenantSubscriptions.AnyAsync(item => item.TenantId == invoice.TenantId
                && item.Id != subscription.Id && (item.Status == "active" || item.Status == "pending"), ct))
            return (false, "Another active or pending subscription exists for this tenant.");

        var now = DateTimeOffset.UtcNow;
        if (invoice.Purpose == "renewal" && subscription.LastPaymentAt is not null)
        {
            subscription.CurrentPeriodStart = subscription.CurrentPeriodEnd;
            subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
                ? subscription.CurrentPeriodEnd.AddYears(1)
                : subscription.CurrentPeriodEnd.AddMonths(1);
        }
        else
        {
            subscription.CurrentPeriodStart = now;
            subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
                ? now.AddYears(1)
                : now.AddMonths(1);
        }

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
        subscription.LastPaymentAt = now;
        subscription.LastPaymentReference = invoice.PaymentReference;
        subscription.NextPaymentAttempt = subscription.AutoRenew
            && subscription.TenantPaymentMethod == "eganow"
            ? subscription.CurrentPeriodEnd.AddDays(-3)
            : null;
        subscription.UpdatedAt = now;

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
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
                subscription.CurrentPeriodStart = subscription.CurrentPeriodEnd;
                subscription.CurrentPeriodEnd = subscription.BillingCycle == "annual"
                    ? subscription.CurrentPeriodEnd.AddYears(1)
                    : subscription.CurrentPeriodEnd.AddMonths(1);
                subscription.NextPaymentAttempt = subscription.AutoRenew
                    ? subscription.CurrentPeriodEnd.AddDays(-3)
                    : null;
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

    private async Task<ChargeResult> ChargePackageSubscriptionPayoutAsync(
        TenantPaymentGatewayConfig gatewayConfig,
        PlatformSubscriptionPlan plan,
        TenantSubscription subscription,
        PlatformSubscriptionInvoice invoice,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(plan.PayoutPartnerCode)
            || string.IsNullOrWhiteSpace(plan.PayoutPartnerName)
            || plan.PayoutAccountType is not ("bank" or "momo")
            || string.IsNullOrWhiteSpace(plan.PayoutAccountName)
            || string.IsNullOrWhiteSpace(plan.PayoutAccountNumberProtected))
            return new(ChargeStatus.Failed, invoice.PaymentReference,
                "Platform Admin must configure a receiving account on this package before payment.");
        if (_paymentGatewayFactory is null)
            return new(ChargeStatus.Failed, invoice.PaymentReference, "The tenant payout API is unavailable.");

        var gateway = _paymentGatewayFactory.CreateGateway(gatewayConfig.Provider, new PluggableGatewayConfig(
            gatewayConfig.TenantId,
            gatewayConfig.ApiUsername,
            gatewayConfig.ApiPassword,
            gatewayConfig.XAuth,
            gatewayConfig.WebhookUrl,
            gatewayConfig.ApiBaseUrl,
            gatewayConfig.PayoutApiUsername,
            gatewayConfig.PayoutApiPassword,
            gatewayConfig.PayoutXAuth));
        var balances = await gateway.GetAccountBalancesAsync(ct);
        if (balances is null)
            return new(ChargeStatus.Failed, invoice.PaymentReference,
                $"Could not verify the tenant's {gatewayConfig.Provider} payout balance.");
        var availableBalance = balances.PayoutAvailableBalance ?? balances.PayoutBalance;
        if (!string.Equals(balances.PayoutCurrency, invoice.Currency, StringComparison.OrdinalIgnoreCase))
            return new(ChargeStatus.Failed, invoice.PaymentReference,
                $"Package currency {invoice.Currency} does not match the {gatewayConfig.Provider} payout currency {balances.PayoutCurrency}.");
        if (availableBalance < invoice.Amount)
            return new(ChargeStatus.Failed, invoice.PaymentReference,
                $"Insufficient {gatewayConfig.Provider} payout balance. Available: {availableBalance:0.00} {balances.PayoutCurrency}.");

        var partners = await gateway.GetPartnersAsync("GH0233", true, ct);
        var matchingPartners = partners.Where(partner =>
                string.Equals(partner.AccountType, plan.PayoutAccountType, StringComparison.OrdinalIgnoreCase)
                && (string.Equals(partner.Name?.Trim(), plan.PayoutPartnerName.Trim(), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(partner.Code, plan.PayoutPartnerCode, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (matchingPartners.Count != 1)
            return new(ChargeStatus.Failed, invoice.PaymentReference,
                matchingPartners.Count == 0
                    ? $"The package receiving provider '{plan.PayoutPartnerName}' is not supported by the tenant's {gatewayConfig.Provider} payout API."
                    : $"The package receiving provider '{plan.PayoutPartnerName}' is ambiguous for the tenant's {gatewayConfig.Provider} payout API.");

        string accountNumber;
        try
        {
            accountNumber = _payoutAccountProtector.Unprotect(plan.PayoutAccountNumberProtected);
        }
        catch (CryptographicException ex)
        {
            _logger.LogError(ex, "Could not decrypt receiving account for subscription plan {PlanId}", plan.Id);
            return new(ChargeStatus.Failed, invoice.PaymentReference,
                "The package receiving account cannot be decrypted. Re-enter it in package settings.");
        }

        var transactionReference = invoice.PaymentReference
            ?? await GenerateSubscriptionPayoutReferenceAsync(plan.Id, invoice.Purpose, gatewayConfig.Provider, ct);
        invoice.PaymentReference = transactionReference;
        invoice.GatewayConfigId = gatewayConfig.Id;
        invoice.Provider = gatewayConfig.Provider.ToString().ToLowerInvariant();
        invoice.PaymentMethod = "tenant_payout";
        invoice.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        try
        {
            var payout = await gateway.InitiatePayoutAsync(new GatewayPayoutRequest(
                transactionReference,
                matchingPartners[0].Code,
                plan.PayoutAccountType.ToUpperInvariant(),
                accountNumber,
                plan.PayoutAccountName,
                invoice.Amount,
                invoice.Currency,
                $"Subscription invoice {invoice.Id:N}",
                gatewayConfig.WebhookUrl!), ct);
            invoice.ProviderReference = payout.ProviderReference;
            invoice.UpdatedAt = DateTimeOffset.UtcNow;

            var status = payout.Status?.Trim().ToLowerInvariant();
            if (!payout.Success && status == "successful")
            {
                await _db.SaveChangesAsync(ct);
                return new(ChargeStatus.Pending, transactionReference,
                    "The provider response was inconsistent; payment is pending Platform Admin confirmation.",
                    payout.ProviderReference);
            }
            if (status is "successful" or "pending" or "authentication_in_progress")
            {
                await _db.SaveChangesAsync(ct);
                return new(ChargeStatus.Pending, transactionReference,
                    "Payout submitted. Platform Admin will confirm receipt before activating access.",
                    payout.ProviderReference);
            }

            await _db.SaveChangesAsync(ct);
            return new(ChargeStatus.Failed, transactionReference,
                payout.Error ?? "The payout was rejected by the provider.",
                payout.ProviderReference);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Error initiating package payout for subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Pending, transactionReference,
                "The provider could not confirm the payout request. Platform Admin confirmation is required.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Package payout timed out for subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Pending, transactionReference,
                "The provider did not confirm the payout request in time. Platform Admin confirmation is required.");
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Invalid tenant payout configuration for subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Failed, transactionReference,
                "The tenant payout API configuration is invalid.");
        }
    }

    private async Task<ChargeResult> ChargeSubscriptionAsync(
        PlatformSettlementConfig? settlementConfig,
        TenantPaymentGatewayConfig thirdPartyConfig,
        TenantSubscription subscription,
        PlatformSubscriptionInvoice invoice,
        CancellationToken ct)
    {
        var provider = thirdPartyConfig.Provider;
        var providerName = provider.ToString().ToLowerInvariant();
        var transactionRef = invoice.PaymentReference
            ?? await GenerateSubscriptionPayoutReferenceAsync(
                subscription.PlanId, invoice.Purpose, provider, ct);
        var gatewayConfig = new PluggableGatewayConfig(
            thirdPartyConfig.TenantId,
            thirdPartyConfig.ApiUsername,
            thirdPartyConfig.ApiPassword,
            thirdPartyConfig.XAuth,
            thirdPartyConfig.WebhookUrl,
            thirdPartyConfig.ApiBaseUrl,
            thirdPartyConfig.PayoutApiUsername,
            thirdPartyConfig.PayoutApiPassword,
            thirdPartyConfig.PayoutXAuth);
        var gateway = _paymentGatewayFactory?.CreateGateway(provider, gatewayConfig);
        if (gateway is null)
            return new(ChargeStatus.Failed, null, "Tenant third-party payment gateway is unavailable.");

        var paymentMethod = subscription.TenantPaymentMethod == "third_party_payout"
            ? "eganow"
            : subscription.TenantPaymentMethod;
        if (paymentMethod is "mobile_money" or "card")
        {
            if (paymentMethod == "card" && provider != PaymentGatewayProvider.Paystack)
                return new(ChargeStatus.Failed, transactionRef, "Hosted card checkout requires Paystack as the active third-party provider.");
            if (paymentMethod == "mobile_money")
            {
                if (string.IsNullOrWhiteSpace(subscription.TenantPaymentPhone)
                    || string.IsNullOrWhiteSpace(subscription.TenantPaymentNetwork))
                    return new(ChargeStatus.Failed, transactionRef, "The saved mobile-money account is incomplete.");
                var partners = await gateway.GetPartnersAsync("GH0233", false, ct);
                if (!partners.Any(item => string.Equals(item.Code, subscription.TenantPaymentNetwork, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(item.AccountType, "momo", StringComparison.OrdinalIgnoreCase)))
                    return new(ChargeStatus.Failed, transactionRef, "The saved mobile-money partner is not available from the active third-party provider.");
            }
            if (paymentMethod == "card" && string.IsNullOrWhiteSpace(subscription.TenantPaymentEmail))
                return new(ChargeStatus.Failed, transactionRef, "The saved card checkout email is missing.");

            var details = new PaymentCollectionDetails(
                paymentMethod == "mobile_money" ? subscription.TenantPaymentNetwork! : string.Empty,
                paymentMethod == "mobile_money" ? subscription.TenantPaymentPhone! : string.Empty,
                Email: subscription.TenantPaymentEmail,
                Narration: $"Platform subscription invoice {invoice.Id:N}",
                TransactionId: transactionRef,
                Channel: paymentMethod == "card" ? "card" : "mobile_money",
                CallbackUrl: paymentMethod == "card" ? subscription.TenantPaymentReturnUrl : null);
            try
            {
                invoice.PaymentReference = transactionRef;
                invoice.Provider = providerName;
                invoice.GatewayConfigId = thirdPartyConfig.Id;
                invoice.PaymentMethod = paymentMethod;
                invoice.UpdatedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);

                var result = await gateway.CreatePaymentIntentAsync(
                    invoice.Amount, invoice.Currency, subscription.TenantId, invoice.Id, details, ct);
                if (!result.Success)
                    return new(ChargeStatus.Failed, transactionRef, result.Error ?? "The provider rejected the payment request.");
                return new(ChargeStatus.Pending, result.ProviderPaymentIntentId ?? transactionRef,
                    "Payment submitted. The invoice remains pending until Platform Admin reconciles receipt.",
                    result.ProviderPaymentIntentId, result.ClientSecret);
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Error initiating subscription collection for invoice {InvoiceId}", invoice.Id);
                return new(ChargeStatus.Pending, transactionRef,
                    "The provider could not confirm the payment request. Platform Admin reconciliation is required.");
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "Payment provider timed out for subscription invoice {InvoiceId}", invoice.Id);
                return new(ChargeStatus.Pending, transactionRef,
                    "The provider did not confirm the payment request in time. Platform Admin reconciliation is required.");
            }
        }

        if (paymentMethod != "eganow" && subscription.TenantPaymentMethod != "third_party_payout")
            return new(ChargeStatus.Failed, transactionRef, "The saved subscription payment method is not supported.");
        if (settlementConfig is null || !HasPlatformBeneficiary(settlementConfig))
            return new(ChargeStatus.Failed, transactionRef, "Platform Admin must configure the platform subscription receiving beneficiary first.");
        if (paymentMethod == "eganow" && provider != PaymentGatewayProvider.Eganow
            && subscription.TenantPaymentMethod != "third_party_payout")
            return new(ChargeStatus.Failed, transactionRef, "The Eganow payment method requires Eganow to be the active third-party provider.");

        var balances = await gateway.GetAccountBalancesAsync(ct);
        if (balances is null)
            return new(ChargeStatus.Failed, null, $"Could not verify the tenant's {providerName} payout balance.");
        var availableBalance = balances.PayoutAvailableBalance ?? balances.PayoutBalance;
        if (!string.Equals(balances.PayoutCurrency, invoice.Currency, StringComparison.OrdinalIgnoreCase))
            return new(ChargeStatus.Failed, null,
                $"Subscription currency {invoice.Currency} does not match the {providerName} payout currency {balances.PayoutCurrency}.");
        if (availableBalance < invoice.Amount)
            return new(ChargeStatus.Failed, null,
                $"Insufficient {providerName} payout balance. Available: {availableBalance:0.00} {balances.PayoutCurrency}.");

        if (string.IsNullOrWhiteSpace(thirdPartyConfig.WebhookUrl))
            return new(ChargeStatus.Failed, null, "The active third-party provider has no payment callback URL.");

        var partnerCodeResult = await ResolveThirdPartyPayoutPartnerCodeAsync(
            settlementConfig, provider, gateway, ct);
        if (partnerCodeResult.Code is null)
            return new(ChargeStatus.Failed, null, partnerCodeResult.Error);

        string accountNumber;
        try
        {
            accountNumber = _payoutAccountProtector.Unprotect(settlementConfig.PayoutAccountNumberProtected!);
        }
        catch (CryptographicException ex)
        {
            _logger.LogError(ex, "Could not decrypt the platform subscription receiving account.");
            return new(ChargeStatus.Failed, null,
                "The saved platform receiving account cannot be decrypted. Re-enter it in platform billing settings.");
        }

        try
        {
            invoice.PaymentReference = transactionRef;
            invoice.Provider = providerName;
            invoice.GatewayConfigId = thirdPartyConfig.Id;
            invoice.PaymentMethod = subscription.TenantPaymentMethod == "third_party_payout"
                ? "third_party_payout"
                : paymentMethod;
            invoice.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);

            var result = await gateway.InitiatePayoutAsync(new GatewayPayoutRequest(
                transactionRef,
                partnerCodeResult.Code,
                settlementConfig.PayoutAccountType!,
                accountNumber,
                settlementConfig.PayoutAccountName!,
                invoice.Amount,
                invoice.Currency,
                $"Subscription invoice {invoice.Id:N}",
                thirdPartyConfig.WebhookUrl), ct);
            var status = result.Status?.ToLowerInvariant();
            if (!result.Success && status == "successful")
                return new(ChargeStatus.Pending, transactionRef,
                    "The provider response was inconsistent; payout confirmation is pending.",
                    result.ProviderReference);
            return status switch
            {
                "successful" => new(ChargeStatus.Pending, transactionRef,
                    "Payout submitted. The invoice remains pending until Platform Admin reconciles receipt.",
                    result.ProviderReference),
                "pending" or "authentication_in_progress" =>
                    new(ChargeStatus.Pending, transactionRef, result.Error, result.ProviderReference),
                "failed" or "expired" or "cancelled" =>
                    new(ChargeStatus.Failed, transactionRef, result.Error ?? "The payout was rejected by the provider.", result.ProviderReference),
                _ => new(ChargeStatus.Pending, transactionRef,
                    result.Error ?? "The provider returned an unrecognized payout status; confirmation is pending.",
                    result.ProviderReference)
            };
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Error paying subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Pending, transactionRef,
                "The provider could not confirm the payout request. Status reconciliation is pending.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Payment provider timed out for subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Pending, transactionRef,
                "The provider did not confirm the payout request in time. Status reconciliation is pending.");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Invalid payout response for subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Pending, transactionRef,
                "The provider returned an invalid payout response. Status reconciliation is pending.");
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Invalid third-party payout configuration for subscription invoice {InvoiceId}", invoice.Id);
            return new(ChargeStatus.Failed, transactionRef, "The third-party payout configuration is invalid.");
        }
    }

    private async Task<(string? Code, string? Error)> ResolveThirdPartyPayoutPartnerCodeAsync(
        PlatformSettlementConfig settlementConfig,
        PaymentGatewayProvider tenantProvider,
        IPaymentGateway tenantGateway,
        CancellationToken ct)
    {
        var tenantPartners = await tenantGateway.GetPartnersAsync("GH0233", true, ct);
        var matches = string.IsNullOrWhiteSpace(settlementConfig.PayoutPartnerName)
            ? []
            : tenantPartners.Where(partner =>
                string.Equals(partner.AccountType, settlementConfig.PayoutAccountType, StringComparison.OrdinalIgnoreCase)
                && string.Equals(partner.Name?.Trim(), settlementConfig.PayoutPartnerName?.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
        if (matches.Count == 1)
            return (matches[0].Code, null);
        if (matches.Count > 1)
            return (null, $"The platform beneficiary network '{settlementConfig.PayoutPartnerName}' is ambiguous for the tenant's {tenantProvider} payout provider.");

        if (string.IsNullOrWhiteSpace(settlementConfig.PayoutPartnerName))
        {
            var codeMatches = tenantPartners.Where(partner =>
                    string.Equals(partner.Code, settlementConfig.PayoutPartnerCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(partner.AccountType, settlementConfig.PayoutAccountType, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (codeMatches.Count == 1)
                return (codeMatches[0].Code, null);
        }

        return (null, $"The platform beneficiary network '{settlementConfig.PayoutPartnerName ?? settlementConfig.PayoutPartnerCode}' is not supported by the tenant's {tenantProvider} payout provider.");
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

    private Task<string> GenerateSubscriptionPayoutReferenceAsync(
        Guid planId, string purpose, PaymentGatewayProvider provider, CancellationToken ct) =>
        GenerateSubscriptionReferenceAsync(planId, purpose, provider, EganowTransactionDirection.Payout, ct);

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

    private Task<TenantPaymentGatewayConfig?> GetActiveThirdPartyGatewayConfigAsync(Guid tenantId, CancellationToken ct) =>
        _db.TenantPaymentGatewayConfigs.AsNoTracking()
            .Where(config => config.TenantId == tenantId
                && config.ConfigurationPurpose == "third_party"
                && config.IsThirdPartyPaymentActive)
            .OrderBy(config => config.ServiceLabel == "" ? 0 : 1)
            .ThenBy(config => config.ServiceLabel)
            .FirstOrDefaultAsync(ct);

    private async Task<TenantPaymentGatewayConfig?> GetActiveBusinessPaymentGatewayConfigAsync(
        Guid tenantId, CancellationToken ct)
    {
        var routingMode = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.PaymentRoutingMode)
            .FirstOrDefaultAsync(ct);
        return routingMode == "third_party"
            ? await GetActiveThirdPartyGatewayConfigAsync(tenantId, ct)
            : await _db.TenantPaymentGatewayConfigs.AsNoTracking()
                .Where(config => config.TenantId == tenantId
                    && config.ConfigurationPurpose == "collection" && config.IsActive)
                .OrderBy(config => config.ServiceLabel == "" ? 0 : 1)
                .ThenBy(config => config.ServiceLabel)
                .FirstOrDefaultAsync(ct);
    }

    private static bool IsCurrentSubscriptionConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: CurrentSubscriptionIndexName
        };

}
