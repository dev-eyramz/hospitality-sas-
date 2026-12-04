using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Application.PlatformAdmin;

public record PlatformModuleDto(
    Guid Id, string ModuleKey, string DisplayName, string? Description,
    string Category, bool IsAddon, decimal? DefaultMonthlyPrice,
    decimal? DefaultAnnualPrice, string Currency, string? UsageUnit,
    bool IsActive, int SortOrder);
public record UpdatePlatformModulePricingRequest(
    decimal? MonthlyPrice, decimal? AnnualPrice, string Currency);

public record PlatformBundleDto(
    Guid Id, string BundleKey, string DisplayName, string? Description,
    bool IsActive, int SortOrder, IReadOnlyList<string> ModuleKeys, IReadOnlyList<string> CommonAddonKeys,
    IReadOnlyList<PlatformBundleModuleDto> Modules);

public record PlatformBundleModuleDto(
    string ModuleKey, string DisplayName, string? Description,
    bool IncludedByDefault, decimal? DefaultMonthlyPrice, decimal? DefaultAnnualPrice,
    string Currency, string Category);

public record BundleModuleSelection(string ModuleKey, bool IncludedByDefault);
public record UpsertBundleModulesRequest(string BundleKey, IReadOnlyList<BundleModuleSelection> Modules);

public record TenantEntitlementDto(
    string ModuleKey, string DisplayName, string Category,
    bool IsAddon, string Source, string Status);

public record TenantModuleSubscriptionDto(
    Guid Id, Guid TenantId, string ModuleKey, string ModuleName,
    string Status, string Source, string? BillingCycle,
    decimal Amount, string Currency, DateTimeOffset StartsAt, DateTimeOffset? EndsAt);

public record UsageMeterDto(
    Guid Id, string MeterKey, string DisplayName, string? ModuleKey,
    string Unit, string Aggregation, bool IsActive);

public record TenantUsageSummaryDto(
    string MeterKey, string DisplayName, string Unit, string Aggregation,
    string? ModuleKey, decimal Quantity, DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd);

public record UpsertPlanEntitlementsRequest(
    Guid PlanId, IReadOnlyList<string> ModuleKeys, IReadOnlyList<string>? BundleKeys = null);
public record UpsertTenantModuleSubscriptionRequest(Guid TenantId, string ModuleKey, string? BillingCycle, decimal? Amount, string? Currency, string? Status, string? Source);
public record RecordUsageRequest(Guid TenantId, string MeterKey, decimal Quantity, DateTimeOffset? OccurredAt, string? SourceType, string? SourceId, DateTimeOffset? PeriodStart = null, DateTimeOffset? PeriodEnd = null);
public record TenantAvailableAddonDto(
    string ModuleKey, string DisplayName, string? Description, decimal? MonthlyPrice,
    decimal? AnnualPrice, string Currency, string? UsageUnit);
public record TenantAddonRequestDto(
    Guid Id, Guid TenantId, string TenantName, string ModuleKey, string ModuleName,
    string? Reason, string Status, string? ReviewedBy, DateTimeOffset? ReviewedAt, DateTimeOffset CreatedAt);
public record TenantAddonCatalogDto(
    IReadOnlyList<TenantAvailableAddonDto> AvailableAddons,
    IReadOnlyList<TenantModuleSubscriptionDto> ActiveAddons,
    IReadOnlyList<TenantAddonRequestDto> Requests,
    IReadOnlyList<TenantAvailableAddonDto> RequestableModules);

public class PlatformModuleBillingService
{
    private static readonly TimeSpan EntitlementCacheTtl = TimeSpan.FromMinutes(2);
    private static CancellationTokenSource _entitlementCacheReset = new();
    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly ILogger<PlatformModuleBillingService> _logger;

    public static void InvalidateEntitlementCache()
    {
        var old = Interlocked.Exchange(ref _entitlementCacheReset, new CancellationTokenSource());
        try { old.Cancel(); old.Dispose(); } catch { /* best-effort */ }
    }

    public PlatformModuleBillingService(AppDbContext db, IMemoryCache cache, ILogger<PlatformModuleBillingService> logger)
    {
        _db = db;
        _cache = cache;
        _logger = logger;
    }

    public async Task<List<PlatformModuleDto>> ListModulesAsync(CancellationToken ct)
    {
        return await _db.PlatformModules
            .OrderBy(m => m.SortOrder).ThenBy(m => m.DisplayName)
            .Select(m => new PlatformModuleDto(m.Id, m.ModuleKey, m.DisplayName, m.Description, m.Category,
                m.IsAddon, m.DefaultMonthlyPrice, m.DefaultAnnualPrice, m.Currency, m.UsageUnit, m.IsActive, m.SortOrder))
            .ToListAsync(ct);
    }

    public async Task<(bool Success, string? Error)> UpdateModulePricingAsync(
        Guid moduleId, UpdatePlatformModulePricingRequest request, CancellationToken ct)
    {
        if (request.MonthlyPrice is < 0 || request.AnnualPrice is < 0)
            return (false, "Module prices cannot be negative.");

        var currency = request.Currency?.Trim().ToUpperInvariant() ?? string.Empty;
        if (currency.Length != 3 || currency.Any(character => character is < 'A' or > 'Z'))
            return (false, "Currency must be a three-letter ISO currency code.");

        var module = await _db.PlatformModules.FirstOrDefaultAsync(item => item.Id == moduleId, ct);
        if (module is null)
            return (false, "Module not found.");

        module.DefaultMonthlyPrice = request.MonthlyPrice;
        module.DefaultAnnualPrice = request.AnnualPrice;
        module.Currency = currency;
        module.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        InvalidateEntitlementCache();
        return (true, null);
    }

    public async Task<List<PlatformBundleDto>> ListBundlesAsync(CancellationToken ct)
    {
        var bundles = await _db.PlatformBundles.AsNoTracking().Where(b => b.IsActive)
            .OrderBy(b => b.SortOrder).ToListAsync(ct);
        var links = await _db.PlatformBundleModules.AsNoTracking().ToListAsync(ct);
        var modules = await _db.PlatformModules.AsNoTracking().Where(m => m.IsActive)
            .ToDictionaryAsync(m => m.Id, ct);
        return bundles.Select(b =>
        {
            var bundleModules = links.Where(l => l.BundleId == b.Id && modules.ContainsKey(l.ModuleId))
                .Select(link =>
                {
                    var module = modules[link.ModuleId];
                    return new PlatformBundleModuleDto(
                        module.ModuleKey, module.DisplayName, module.Description, link.IncludedByDefault,
                        module.DefaultMonthlyPrice, module.DefaultAnnualPrice, module.Currency, module.Category);
                })
                .OrderBy(module => module.DisplayName)
                .ToList();
            var moduleKeys = bundleModules.Where(module => module.IncludedByDefault)
                .Select(module => module.ModuleKey).ToList();
            var addonKeys = bundleModules.Where(module => !module.IncludedByDefault)
                .Select(module => module.ModuleKey).ToList();
            return new PlatformBundleDto(
                b.Id, b.BundleKey, b.DisplayName, b.Description, b.IsActive, b.SortOrder,
                moduleKeys, addonKeys, bundleModules);
        }).ToList();
    }

    public async Task<(bool Success, string? Error)> UpsertBundleModulesAsync(
        UpsertBundleModulesRequest request, CancellationToken ct)
    {
        var bundleKey = request.BundleKey.Trim().ToLowerInvariant();
        var bundle = await _db.PlatformBundles.FirstOrDefaultAsync(
            item => item.BundleKey == bundleKey && item.IsActive, ct);
        if (bundle is null) return (false, "Active base bundle not found.");

        var activeModules = await _db.PlatformModules.Where(module => module.IsActive).ToListAsync(ct);
        var modulesByKey = activeModules.ToDictionary(module => module.ModuleKey, StringComparer.OrdinalIgnoreCase);
        var selections = request.Modules
            .Where(item => !string.IsNullOrWhiteSpace(item.ModuleKey))
            .GroupBy(item => item.ModuleKey.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .ToList();
        var requestedKeys = selections.Select(item => item.ModuleKey.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknown = requestedKeys.Where(key => !modulesByKey.ContainsKey(key)).ToList();
        if (unknown.Count > 0) return (false, $"Unknown module keys: {string.Join(", ", unknown)}");

        var missing = modulesByKey.Keys.Where(key => !requestedKeys.Contains(key)).ToList();
        if (missing.Count > 0)
            return (false, $"Every active module must be classified for this base: {string.Join(", ", missing)}");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var existing = await _db.PlatformBundleModules.Where(link => link.BundleId == bundle.Id).ToListAsync(ct);
        var existingByModuleId = existing.ToDictionary(link => link.ModuleId);
        var now = DateTimeOffset.UtcNow;
        var selectedModuleIds = selections.Select(selection => modulesByKey[selection.ModuleKey.Trim()].Id).ToHashSet();
        _db.PlatformBundleModules.RemoveRange(existing.Where(link => !selectedModuleIds.Contains(link.ModuleId)));
        foreach (var selection in selections)
        {
            var moduleId = modulesByKey[selection.ModuleKey.Trim()].Id;
            if (!existingByModuleId.TryGetValue(moduleId, out var link))
            {
                link = new PlatformBundleModule
                {
                    BundleId = bundle.Id,
                    ModuleId = moduleId,
                    CreatedAt = now
                };
                _db.PlatformBundleModules.Add(link);
            }
            link.IncludedByDefault = selection.IncludedByDefault;
        }

        await _db.SaveChangesAsync(ct);
        await RefreshPlansForBundleAsync(bundle.Id, ct);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        InvalidateEntitlementCache();
        return (true, null);
    }

    public async Task<List<UsageMeterDto>> ListUsageMetersAsync(CancellationToken ct)
    {
        return await _db.PlatformUsageMeterDefinitions.OrderBy(m => m.MeterKey)
            .Select(m => new UsageMeterDto(m.Id, m.MeterKey, m.DisplayName, m.ModuleKey, m.Unit, m.Aggregation, m.IsActive))
            .ToListAsync(ct);
    }

    public async Task<List<string>> GetPlanModuleKeysAsync(Guid planId, CancellationToken ct)
    {
        return await _db.PlatformPlanModuleEntitlements
            .Where(e => e.PlanId == planId)
            .Join(_db.PlatformModules, e => e.ModuleId, m => m.Id, (_, m) => m.ModuleKey)
            .Distinct().OrderBy(k => k).ToListAsync(ct);
    }

    public async Task<List<string>> GetPlanBundleKeysAsync(Guid planId, CancellationToken ct)
    {
        return await _db.PlatformPlanBundles
            .Where(link => link.PlanId == planId)
            .Join(_db.PlatformBundles, link => link.BundleId, bundle => bundle.Id, (_, bundle) => bundle.BundleKey)
            .Distinct().OrderBy(key => key).ToListAsync(ct);
    }

    public async Task<(bool Success, string? Error)> UpsertPlanEntitlementsAsync(UpsertPlanEntitlementsRequest request, CancellationToken ct)
    {
        var plan = await _db.PlatformSubscriptionPlans.FirstOrDefaultAsync(p => p.Id == request.PlanId, ct);
        if (plan == null) return (false, "Plan not found");

        var requestedKeys = request.ModuleKeys.Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var modules = await _db.PlatformModules.Where(m => m.IsActive && requestedKeys.Contains(m.ModuleKey)).ToListAsync(ct);
        var missing = requestedKeys.Except(modules.Select(m => m.ModuleKey), StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0) return (false, $"Unknown module keys: {string.Join(", ", missing)}");

        List<Guid> bundleIds;
        if (request.BundleKeys is not null)
        {
            var requestedBundleKeys = request.BundleKeys.Where(key => !string.IsNullOrWhiteSpace(key))
                .Select(key => key.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (requestedBundleKeys.Count == 0)
                return (false, "Select at least one base bundle for this package.");
            var bundles = await _db.PlatformBundles
                .Where(bundle => bundle.IsActive && requestedBundleKeys.Contains(bundle.BundleKey))
                .ToListAsync(ct);
            var missingBundles = requestedBundleKeys.Except(bundles.Select(bundle => bundle.BundleKey),
                StringComparer.OrdinalIgnoreCase).ToList();
            if (missingBundles.Count > 0)
                return (false, $"Unknown or inactive base bundles: {string.Join(", ", missingBundles)}");

            bundleIds = bundles.Select(bundle => bundle.Id).ToList();
            var existingBundles = await _db.PlatformPlanBundles.Where(link => link.PlanId == request.PlanId).ToListAsync(ct);
            var existingByBundleId = existingBundles.ToDictionary(link => link.BundleId);
            var selectedBundleIds = bundleIds.ToHashSet();
            _db.PlatformPlanBundles.RemoveRange(existingBundles.Where(link => !selectedBundleIds.Contains(link.BundleId)));
            foreach (var bundleId in bundleIds)
            {
                if (!existingByBundleId.ContainsKey(bundleId))
                    _db.PlatformPlanBundles.Add(new PlatformPlanBundle
                    {
                        PlanId = request.PlanId,
                        BundleId = bundleId,
                        CreatedAt = DateTimeOffset.UtcNow
                    });
            }
        }

        else
            bundleIds = await _db.PlatformPlanBundles.Where(link => link.PlanId == request.PlanId)
                .Select(link => link.BundleId).ToListAsync(ct);

        var bundleDefaultModuleIds = await _db.PlatformBundleModules
            .Where(link => bundleIds.Contains(link.BundleId) && link.IncludedByDefault)
            .Select(link => link.ModuleId).Distinct().ToListAsync(ct);
        var includedModuleIds = modules.Select(module => module.Id).Union(bundleDefaultModuleIds).Distinct().ToList();

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var existing = await _db.PlatformPlanModuleEntitlements.Where(e => e.PlanId == request.PlanId).ToListAsync(ct);
        var existingByModuleId = existing.ToDictionary(item => item.ModuleId);
        var includedModuleSet = includedModuleIds.ToHashSet();
        _db.PlatformPlanModuleEntitlements.RemoveRange(existing.Where(item => !includedModuleSet.Contains(item.ModuleId)));
        var now = DateTimeOffset.UtcNow;
        foreach (var moduleId in includedModuleIds)
        {
            var isBundleDefault = bundleDefaultModuleIds.Contains(moduleId);
            var source = isBundleDefault ? "bundle_default" : "included";
            if (existingByModuleId.TryGetValue(moduleId, out var entitlement))
            {
                entitlement.EntitlementSource = source;
            }
            else
            {
                _db.PlatformPlanModuleEntitlements.Add(new PlatformPlanModuleEntitlement
                {
                    PlanId = request.PlanId,
                    ModuleId = moduleId,
                    EntitlementSource = source,
                    CreatedAt = now
                });
            }
        }
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        InvalidateEntitlementCache();
        return (true, null);
    }

    public async Task<List<TenantModuleSubscriptionDto>> ListTenantModuleSubscriptionsAsync(Guid tenantId, CancellationToken ct)
    {
        return await _db.TenantModuleSubscriptions
            .Where(s => s.TenantId == tenantId)
            .Include(s => s.Module)
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new TenantModuleSubscriptionDto(s.Id, s.TenantId, s.Module!.ModuleKey, s.Module.DisplayName,
                s.Status, s.Source, s.BillingCycle, s.Amount, s.Currency, s.StartsAt, s.EndsAt))
            .ToListAsync(ct);
    }

    public async Task<(bool Success, string? Error)> UpsertTenantModuleSubscriptionAsync(UpsertTenantModuleSubscriptionRequest request, CancellationToken ct)
    {
        var module = await _db.PlatformModules.FirstOrDefaultAsync(
            m => m.ModuleKey == request.ModuleKey.Trim() && m.IsActive, ct);
        if (module == null) return (false, "Active module not found");
        if (!await _db.Tenants.AnyAsync(t => t.Id == request.TenantId, ct)) return (false, "Tenant not found");
        if (request.Amount is < 0) return (false, "Add-on amount must be zero or greater.");

        var tenantSubscription = await _db.TenantSubscriptions
            .Where(item => item.TenantId == request.TenantId && item.Status == "active")
            .OrderByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(ct);
        var billingCycle = string.IsNullOrWhiteSpace(request.BillingCycle)
            ? tenantSubscription?.BillingCycle ?? "monthly"
            : request.BillingCycle.Trim().ToLowerInvariant();
        var currency = string.IsNullOrWhiteSpace(request.Currency)
            ? module.Currency
            : request.Currency.Trim().ToUpperInvariant();
        if (tenantSubscription is not null
            && !string.Equals(currency, tenantSubscription.Currency, StringComparison.OrdinalIgnoreCase))
            return (false, $"Add-on currency ({currency}) must match the package currency ({tenantSubscription.Currency}).");
        if (billingCycle is not ("monthly" or "annual"))
            return (false, "A monthly or annual billing cycle is required for an add-on.");
        var status = string.IsNullOrWhiteSpace(request.Status) ? "active" : request.Status.Trim().ToLowerInvariant();
        if (status is not ("active" or "cancelled" or "expired"))
            return (false, "Add-on status must be active, cancelled, or expired.");
        if (tenantSubscription is not null
            && !string.Equals(billingCycle, tenantSubscription.BillingCycle, StringComparison.OrdinalIgnoreCase))
            return (false, "Add-ons must use the tenant package's billing cycle.");
        var configuredPrice = billingCycle == "annual" ? module.DefaultAnnualPrice : module.DefaultMonthlyPrice;
        if (request.Amount is null && configuredPrice is null)
            return (false, $"{(billingCycle == "annual" ? "Annual" : "Monthly")} pricing is not configured for {module.DisplayName}.");

        var now = DateTimeOffset.UtcNow;
        var existing = await _db.TenantModuleSubscriptions.FirstOrDefaultAsync(s => s.TenantId == request.TenantId && s.ModuleId == module.Id, ct);
        if (existing == null)
        {
            existing = new TenantModuleSubscription
            {
                TenantId = request.TenantId,
                ModuleId = module.Id,
                CreatedAt = now,
                StartsAt = now,
            };
            _db.TenantModuleSubscriptions.Add(existing);
        }
        existing.Status = status;
        existing.Source = string.IsNullOrWhiteSpace(request.Source) ? "addon" : request.Source.Trim().ToLowerInvariant();
        existing.BillingCycle = billingCycle;
        existing.Amount = request.Amount ?? configuredPrice!.Value;
        existing.Currency = currency;
        if (status == "active")
        {
            existing.StartsAt = existing.Source == "addon" && tenantSubscription is not null
                ? tenantSubscription.CurrentPeriodEnd
                : now;
            existing.EndsAt = null;
            existing.CancelledAt = null;
        }
        else
        {
            existing.EndsAt = existing.EndsAt ?? now;
            existing.CancelledAt = status == "cancelled" ? existing.CancelledAt ?? now : null;
        }
        existing.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        _cache.Remove(CacheKey(request.TenantId));
        return (true, null);
    }

    public async Task<TenantAddonCatalogDto?> GetTenantAddonCatalogAsync(Guid tenantId, CancellationToken ct)
    {
        var subscription = await _db.TenantSubscriptions.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.Status == "active")
            .OrderByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(ct);
        if (subscription is null) return null;

        var bundleIds = await _db.PlatformPlanBundles.AsNoTracking()
            .Where(link => link.PlanId == subscription.PlanId)
            .Select(link => link.BundleId)
            .ToListAsync(ct);
        var includedModuleIds = await _db.PlatformPlanModuleEntitlements.AsNoTracking()
            .Where(entitlement => entitlement.PlanId == subscription.PlanId)
            .Select(entitlement => entitlement.ModuleId)
            .ToListAsync(ct);
        var activeAddons = await _db.TenantModuleSubscriptions.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.Status == "active" && item.Source == "addon")
            .Include(item => item.Module)
            .OrderBy(item => item.Module!.DisplayName)
            .Select(item => new TenantModuleSubscriptionDto(
                item.Id, item.TenantId, item.Module!.ModuleKey, item.Module.DisplayName,
                item.Status, item.Source, item.BillingCycle, item.Amount, item.Currency, item.StartsAt, item.EndsAt))
            .ToListAsync(ct);
        var assignedModuleKeys = (await _db.TenantModuleSubscriptions.AsNoTracking()
                .Where(item => item.TenantId == tenantId && item.Status == "active")
                .Join(_db.PlatformModules, item => item.ModuleId, module => module.Id, (_, module) => module.ModuleKey)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pendingRequestModuleIds = await _db.TenantModuleAddonRequests.AsNoTracking()
            .Where(request => request.TenantId == tenantId && request.Status == "pending")
            .Join(_db.PlatformModules, request => request.ModuleId, module => module.Id, (_, module) => module.ModuleKey)
            .ToListAsync(ct);
        var pendingKeys = pendingRequestModuleIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var includedKeys = await _db.PlatformModules.AsNoTracking()
            .Where(module => includedModuleIds.Contains(module.Id))
            .Select(module => module.ModuleKey)
            .ToListAsync(ct);
        var includedKeysSet = includedKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var offeredAddonIds = await _db.PlatformBundleModules.AsNoTracking()
            .Where(link => bundleIds.Contains(link.BundleId) && !link.IncludedByDefault)
            .Select(link => link.ModuleId)
            .Distinct()
            .ToListAsync(ct);
        var availableModules = await _db.PlatformModules.AsNoTracking()
            .Where(module => module.IsActive && offeredAddonIds.Contains(module.Id))
            .OrderBy(module => module.DisplayName)
            .ToListAsync(ct);
        var availableAddons = availableModules
            .Where(module => !includedKeysSet.Contains(module.ModuleKey)
                && !assignedModuleKeys.Contains(module.ModuleKey))
            .Select(ToTenantAvailableAddonDto)
            .ToList();
        var availableKeys = availableModules.Select(module => module.ModuleKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var requestableModules = await _db.PlatformModules.AsNoTracking()
            .Where(module => module.IsActive
                && !includedModuleIds.Contains(module.Id)
                && !offeredAddonIds.Contains(module.Id))
            .OrderBy(module => module.DisplayName)
            .ToListAsync(ct);
        var requestable = requestableModules
            .Where(module => !assignedModuleKeys.Contains(module.ModuleKey)
                && !pendingKeys.Contains(module.ModuleKey)
                && !availableKeys.Contains(module.ModuleKey))
            .Select(ToTenantAvailableAddonDto)
            .ToList();
        var requests = await ListTenantAddonRequestsAsync(tenantId, ct);

        return new TenantAddonCatalogDto(availableAddons, activeAddons, requests, requestable);
    }

    public async Task<(bool Success, string? Error)> AddTenantAddonAsync(
        Guid tenantId, string moduleKey, CancellationToken ct)
    {
        var module = await _db.PlatformModules.FirstOrDefaultAsync(
            item => item.ModuleKey == moduleKey.Trim() && item.IsActive, ct);
        if (module is null) return (false, "Active module not found.");

        var subscription = await _db.TenantSubscriptions
            .Where(item => item.TenantId == tenantId && item.Status == "active")
            .OrderByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(ct);
        if (subscription is null) return (false, "An active subscription is required to add an add-on.");
        if (subscription.PendingPlanId.HasValue)
            return (false, "Add-ons cannot be changed while a package change is scheduled.");

        var included = await _db.PlatformPlanModuleEntitlements.AnyAsync(
            item => item.PlanId == subscription.PlanId && item.ModuleId == module.Id, ct);
        if (included) return (false, "This module is already included in the tenant's package.");

        var bundleIds = await _db.PlatformPlanBundles.Where(link => link.PlanId == subscription.PlanId)
            .Select(link => link.BundleId).ToListAsync(ct);
        var isOfferedAddon = await _db.PlatformBundleModules.AnyAsync(
            link => bundleIds.Contains(link.BundleId) && link.ModuleId == module.Id && !link.IncludedByDefault, ct);
        if (!isOfferedAddon)
            return (false, "This module is not available as a self-service add-on for the tenant's package. Submit an add-on request instead.");

        var activationError = await ActivateTenantAddonAsync(tenantId, module, subscription, ct);
        if (activationError is not null) return (false, activationError);
        await _db.SaveChangesAsync(ct);
        _cache.Remove(CacheKey(tenantId));
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> RequestTenantAddonAsync(
        Guid tenantId, string moduleKey, string? reason, CancellationToken ct)
    {
        var module = await _db.PlatformModules.FirstOrDefaultAsync(
            item => item.ModuleKey == moduleKey.Trim() && item.IsActive, ct);
        if (module is null) return (false, "Active module not found.");
        var subscription = await _db.TenantSubscriptions
            .Where(item => item.TenantId == tenantId && item.Status == "active")
            .OrderByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(ct);
        if (subscription is null) return (false, "An active subscription is required to request an add-on.");
        if (subscription.PendingPlanId.HasValue)
            return (false, "Add-on requests are unavailable while a package change is scheduled.");

        var included = await _db.PlatformPlanModuleEntitlements.AnyAsync(
            item => item.PlanId == subscription.PlanId && item.ModuleId == module.Id, ct);
        if (included) return (false, "This module is already included in the tenant's package.");
        var activeAddon = await _db.TenantModuleSubscriptions.AnyAsync(
            item => item.TenantId == tenantId && item.ModuleId == module.Id && item.Status == "active", ct);
        if (activeAddon) return (false, "This add-on is already active.");

        var bundleIds = await _db.PlatformPlanBundles.Where(link => link.PlanId == subscription.PlanId)
            .Select(link => link.BundleId).ToListAsync(ct);
        var isOfferedAddon = await _db.PlatformBundleModules.AnyAsync(
            link => bundleIds.Contains(link.BundleId) && link.ModuleId == module.Id && !link.IncludedByDefault, ct);
        if (isOfferedAddon)
            return (false, "This module is available as a self-service add-on.");

        var existingRequest = await _db.TenantModuleAddonRequests.FirstOrDefaultAsync(
            request => request.TenantId == tenantId && request.ModuleId == module.Id && request.Status == "pending", ct);
        if (existingRequest is not null) return (false, "An add-on request for this module is already pending.");

        var now = DateTimeOffset.UtcNow;
        _db.TenantModuleAddonRequests.Add(new TenantModuleAddonRequest
        {
            TenantId = tenantId,
            ModuleId = module.Id,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            Status = "pending",
            CreatedAt = now,
            UpdatedAt = now
        });
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<List<TenantAddonRequestDto>> ListTenantAddonRequestsAsync(
        Guid? tenantId, CancellationToken ct)
    {
        var query = _db.TenantModuleAddonRequests.AsNoTracking()
            .Join(_db.Tenants, request => request.TenantId, tenant => tenant.Id, (request, tenant) => new { request, tenant })
            .Join(_db.PlatformModules, item => item.request.ModuleId, module => module.Id, (item, module) => new { item.request, item.tenant, module });
        if (tenantId.HasValue)
            query = query.Where(item => item.request.TenantId == tenantId.Value);

        return await query.OrderByDescending(item => item.request.CreatedAt)
            .Select(item => new TenantAddonRequestDto(
                item.request.Id, item.request.TenantId, item.tenant.Name,
                item.module.ModuleKey, item.module.DisplayName,
                item.request.Reason, item.request.Status, item.request.ReviewedBy,
                item.request.ReviewedAt, item.request.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<(bool Success, string? Error)> ReviewTenantAddonRequestAsync(
        Guid requestId, bool approve, string? reviewer, CancellationToken ct)
    {
        var request = await _db.TenantModuleAddonRequests
            .Include(item => item.Module)
            .FirstOrDefaultAsync(item => item.Id == requestId, ct);
        if (request is null) return (false, "Add-on request not found.");
        if (request.Status != "pending") return (false, "Add-on request has already been reviewed.");

        if (approve)
        {
            var subscription = await _db.TenantSubscriptions
                .Where(item => item.TenantId == request.TenantId && item.Status == "active")
                .OrderByDescending(item => item.CreatedAt)
                .FirstOrDefaultAsync(ct);
            if (subscription is null) return (false, "The tenant no longer has an active subscription.");
            if (request.Module is null || !request.Module.IsActive)
                return (false, "The requested module is no longer active.");
            var included = await _db.PlatformPlanModuleEntitlements.AnyAsync(
                entitlement => entitlement.PlanId == subscription.PlanId
                    && entitlement.ModuleId == request.ModuleId, ct);
            if (included)
                return (false, "This module is now included in the tenant's package and is not billed as an add-on.");
            var activationError = await ActivateTenantAddonAsync(request.TenantId, request.Module, subscription, ct);
            if (activationError is not null) return (false, activationError);
        }

        var now = DateTimeOffset.UtcNow;
        request.Status = approve ? "approved" : "rejected";
        request.ReviewedBy = string.IsNullOrWhiteSpace(reviewer) ? null : reviewer.Trim();
        request.ReviewedAt = now;
        request.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        _cache.Remove(CacheKey(request.TenantId));
        return (true, null);
    }

    public async Task<(bool Strict, string UiMode, string UsageMode, bool PublicBypass)> GetEntitlementPolicyAsync(CancellationToken ct)
    {
        var cfg = await _db.PlatformBillingConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.ConfigKey == "eganow_platform", ct);
        return (
            cfg?.StrictModuleEntitlementEnforcement ?? false,
            string.Equals(cfg?.EntitlementUiMode, "lock", StringComparison.OrdinalIgnoreCase) ? "lock" : "hide",
            "tracked_only", // bill_overage reserved; usage remains tracked/not auto-charged
            cfg?.PublicStorefrontBypass ?? true);
    }

    public async Task<TenantEntitlementEvaluation> EvaluateTenantEntitlementsAsync(Guid tenantId, CancellationToken ct)
    {
        var cacheKey = CacheKey(tenantId);
        if (_cache.TryGetValue<TenantEntitlementEvaluation>(cacheKey, out var cached) && cached != null)
            return cached;

        var cfg = await _db.PlatformBillingConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.ConfigKey == "eganow_platform", ct);
        var strict = cfg?.StrictModuleEntitlementEnforcement ?? false;
        var uiMode = string.Equals(cfg?.EntitlementUiMode, "lock", StringComparison.OrdinalIgnoreCase) ? "lock" : "hide";
        var usageMode = string.Equals(cfg?.UsageBillingMode, "bill_overage", StringComparison.OrdinalIgnoreCase) ? "tracked_only" : "tracked_only";
        var publicBypass = cfg?.PublicStorefrontBypass ?? true;

        var sub = await _db.TenantSubscriptions.AsNoTracking()
            .Include(s => s.Plan)
            .Where(s => s.TenantId == tenantId)
            .OrderByDescending(s => s.Status == "active").ThenByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(ct);

        var entitlements = new Dictionary<string, TenantEntitlementDto>(StringComparer.OrdinalIgnoreCase);
        bool legacyAllowAll = false;
        var entitlementTime = DateTimeOffset.UtcNow;
        var paidActiveSubscription = sub is not null && sub.HasPaidActivePeriodAt(entitlementTime)
            ? sub
            : null;
        var entitledSubscription = sub is not null && sub.HasEntitledPeriodAt(entitlementTime)
            ? sub
            : null;

        if (entitledSubscription is not null)
        {
            var planModuleKeys = await _db.PlatformPlanModuleEntitlements.AsNoTracking()
                .Where(e => e.PlanId == entitledSubscription.PlanId)
                .Join(_db.PlatformModules, e => e.ModuleId, m => m.Id, (e, m) => new { m.ModuleKey, m.DisplayName, m.Category, m.IsAddon, e.EntitlementSource })
                .ToListAsync(ct);

            if (planModuleKeys.Count == 0)
            {
                // Legacy plan with no explicit mappings: allow unless strict enforcement is configured.
                legacyAllowAll = paidActiveSubscription is not null && !strict;
            }
            else
            {
                foreach (var m in planModuleKeys)
                    entitlements[m.ModuleKey] = new TenantEntitlementDto(m.ModuleKey, m.DisplayName, m.Category, m.IsAddon, m.EntitlementSource, "included");
            }
        }

        if (paidActiveSubscription is not null)
        {
            var tenantModules = await _db.TenantModuleSubscriptions.AsNoTracking()
                .Where(s => s.TenantId == tenantId && s.Status == "active"
                    && s.StartsAt <= entitlementTime && (s.EndsAt == null || s.EndsAt > entitlementTime))
                .Include(s => s.Module)
                .ToListAsync(ct);
            foreach (var tm in tenantModules)
            {
                if (tm.Module == null || !tm.Module.IsActive) continue;
                entitlements[tm.Module.ModuleKey] = new TenantEntitlementDto(tm.Module.ModuleKey, tm.Module.DisplayName, tm.Module.Category, tm.Module.IsAddon, tm.Source, tm.Status);
            }
        }

        var evaluation = new TenantEntitlementEvaluation(tenantId, sub?.Plan?.PlanKey, sub?.Status, legacyAllowAll, uiMode, strict, usageMode, publicBypass, entitlements);
        var cacheExpiresAt = entitlementTime.Add(EntitlementCacheTtl);
        if (entitledSubscription is not null
            && !entitledSubscription.HasFreePlanAccessAt(entitlementTime)
            && entitledSubscription.CurrentPeriodEnd < cacheExpiresAt)
            cacheExpiresAt = entitledSubscription.CurrentPeriodEnd;
        _cache.Set(cacheKey, evaluation, new MemoryCacheEntryOptions
        {
            AbsoluteExpiration = cacheExpiresAt,
            ExpirationTokens = { new Microsoft.Extensions.Primitives.CancellationChangeToken(_entitlementCacheReset.Token) }
        });
        return evaluation;
    }

    public async Task<bool> HasModuleAccessAsync(Guid tenantId, string moduleKey, CancellationToken ct)
    {
        var eval = await EvaluateTenantEntitlementsAsync(tenantId, ct);
        if (eval.LegacyAllowAll) return true;
        return eval.Entitlements.ContainsKey(moduleKey);
    }

    public async Task<IReadOnlyList<TenantEntitlementDto>> GetEffectiveEntitlementsAsync(Guid tenantId, CancellationToken ct)
    {
        var eval = await EvaluateTenantEntitlementsAsync(tenantId, ct);
        if (eval.LegacyAllowAll)
        {
            return await _db.PlatformModules.AsNoTracking().Where(m => m.IsActive)
                .OrderBy(m => m.SortOrder)
                .Select(m => new TenantEntitlementDto(m.ModuleKey, m.DisplayName, m.Category, m.IsAddon, "legacy_unscoped", "active"))
                .ToListAsync(ct);
        }
        return eval.Entitlements.Values.OrderBy(e => e.Category).ThenBy(e => e.DisplayName).ToList();
    }

    public async Task<(bool Success, string? Error)> RecordUsageAsync(RecordUsageRequest request, CancellationToken ct)
    {
        var meter = await _db.PlatformUsageMeterDefinitions.AsNoTracking().FirstOrDefaultAsync(m => m.MeterKey == request.MeterKey && m.IsActive, ct);
        if (meter == null) return (false, "Usage meter not found");
        if (!await _db.Tenants.AnyAsync(t => t.Id == request.TenantId, ct)) return (false, "Tenant not found");
        if (request.Quantity < 0) return (false, "Quantity must be zero or greater");

        var occurred = request.OccurredAt ?? DateTimeOffset.UtcNow;
        var periodStart = request.PeriodStart ?? new DateTimeOffset(occurred.Year, occurred.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var periodEnd = request.PeriodEnd ?? periodStart.AddMonths(1);
        var now = DateTimeOffset.UtcNow;

        _db.TenantUsageRecords.Add(new TenantUsageRecord
        {
            TenantId = request.TenantId,
            MeterKey = request.MeterKey,
            Quantity = request.Quantity,
            OccurredAt = occurred,
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            SourceType = request.SourceType,
            SourceId = request.SourceId,
            Metadata = "{}",
            CreatedAt = now
        });

        var aggregate = await _db.TenantUsagePeriodAggregates.FirstOrDefaultAsync(a =>
            a.TenantId == request.TenantId && a.MeterKey == request.MeterKey && a.PeriodStart == periodStart && a.PeriodEnd == periodEnd, ct);
        if (aggregate == null)
        {
            aggregate = new TenantUsagePeriodAggregate
            {
                TenantId = request.TenantId,
                MeterKey = request.MeterKey,
                PeriodStart = periodStart,
                PeriodEnd = periodEnd,
                Quantity = 0,
                UpdatedAt = now
            };
            _db.TenantUsagePeriodAggregates.Add(aggregate);
        }

        aggregate.Quantity = meter.Aggregation.ToLowerInvariant() switch
        {
            "max" => Math.Max(aggregate.Quantity, request.Quantity),
            "latest" => request.Quantity,
            "count" => aggregate.Quantity + 1,
            _ => aggregate.Quantity + request.Quantity
        };
        aggregate.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<List<TenantUsageSummaryDto>> GetUsageSummaryAsync(Guid tenantId, DateTimeOffset? periodStart, DateTimeOffset? periodEnd, CancellationToken ct)
    {
        var start = periodStart ?? new DateTimeOffset(DateTimeOffset.UtcNow.Year, DateTimeOffset.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var end = periodEnd ?? start.AddMonths(1);
        var meters = await _db.PlatformUsageMeterDefinitions.AsNoTracking().Where(m => m.IsActive).ToDictionaryAsync(m => m.MeterKey, ct);
        var aggregates = await _db.TenantUsagePeriodAggregates.AsNoTracking()
            .Where(a => a.TenantId == tenantId && a.PeriodStart == start && a.PeriodEnd == end)
            .ToListAsync(ct);

        var byMeter = aggregates.ToDictionary(a => a.MeterKey, StringComparer.OrdinalIgnoreCase);
        var result = new List<TenantUsageSummaryDto>();
        foreach (var meter in meters.Values.OrderBy(m => m.MeterKey))
        {
            byMeter.TryGetValue(meter.MeterKey, out var agg);
            result.Add(new TenantUsageSummaryDto(meter.MeterKey, meter.DisplayName, meter.Unit, meter.Aggregation, meter.ModuleKey, agg?.Quantity ?? 0, start, end));
        }
        return result;
    }

    public async Task<List<PlatformSubscriptionInvoiceLine>> BuildInvoiceLinesAsync(
        PlatformSubscriptionInvoice invoice,
        TenantSubscription subscription,
        CancellationToken ct,
        PlatformSubscriptionPlan? planOverride = null,
        string? billingCycleOverride = null,
        DateTimeOffset? periodStartOverride = null)
    {
        var now = DateTimeOffset.UtcNow;
        var billingCycle = billingCycleOverride ?? subscription.BillingCycle;
        var periodStart = invoice.Purpose == "renewal"
            ? periodStartOverride ?? subscription.CurrentPeriodEnd
            : subscription.CurrentPeriodStart;
        var periodEnd = invoice.Purpose == "renewal"
            ? billingCycle == "annual"
                ? periodStart.AddYears(1)
                : periodStart.AddMonths(1)
            : subscription.CurrentPeriodEnd;
        var plan = planOverride ?? await _db.PlatformSubscriptionPlans.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == subscription.PlanId, ct);
        var listedBaseAmount = plan is null
            ? subscription.Amount
            : billingCycle == "annual"
                ? plan.AnnualPrice ?? throw new InvalidOperationException("The subscription plan has no configured annual price.")
                : plan.MonthlyPrice ?? throw new InvalidOperationException("The subscription plan has no configured monthly price.");
        var baseAmount = plan is null
            ? listedBaseAmount
            : PlatformSubscriptionService.ApplyPlanDiscount(plan, listedBaseAmount);
        var lines = new List<PlatformSubscriptionInvoiceLine>
        {
            new()
            {
                InvoiceId = invoice.Id,
                LineType = "base_plan",
                Description = $"{plan?.DisplayName ?? "Base package"} ({billingCycle})"
                    + (plan?.DiscountType is "percentage" or "fixed" ? $" · {plan.DiscountValue} {plan.DiscountType} discount" : string.Empty),
                Quantity = 1,
                UnitAmount = baseAmount,
                Amount = baseAmount,
                Currency = invoice.Currency,
                IsBillable = true,
                Metadata = System.Text.Json.JsonSerializer.Serialize(new
                {
                    listedPrice = listedBaseAmount,
                    discountType = plan?.DiscountType ?? "none",
                    discountValue = plan?.DiscountValue
                }),
                CreatedAt = now
            }
        };

        var addons = await _db.TenantModuleSubscriptions.AsNoTracking()
            .Where(s => s.TenantId == invoice.TenantId && s.Status == "active" && s.Source == "addon"
                && s.Currency == invoice.Currency
                && s.StartsAt < periodEnd
                && (s.EndsAt == null || s.EndsAt > periodStart))
            .Include(s => s.Module)
            .ToListAsync(ct);
        foreach (var addon in addons)
        {
            var billable = addon.Amount > 0;
            lines.Add(new PlatformSubscriptionInvoiceLine
            {
                InvoiceId = invoice.Id,
                LineType = "addon",
                ModuleKey = addon.Module?.ModuleKey,
                Description = $"Add-on: {addon.Module?.DisplayName ?? addon.ModuleId.ToString()}",
                Quantity = 1,
                UnitAmount = addon.Amount,
                Amount = billable ? addon.Amount : 0,
                Currency = addon.Currency,
                IsBillable = billable,
                Metadata = "{\"trackedOnly\": " + (billable ? "false" : "true") + "}",
                CreatedAt = now
            });
        }

        // Usage is tracked/reported but not auto-charged in this pass.
        var usage = await GetUsageSummaryAsync(invoice.TenantId, periodStart, periodEnd, ct);
        foreach (var meter in usage.Where(u => u.Quantity > 0))
        {
            lines.Add(new PlatformSubscriptionInvoiceLine
            {
                InvoiceId = invoice.Id,
                LineType = "usage",
                ModuleKey = meter.ModuleKey,
                MeterKey = meter.MeterKey,
                Description = $"Usage: {meter.DisplayName} ({meter.Quantity} {meter.Unit})",
                Quantity = meter.Quantity,
                UnitAmount = 0,
                Amount = 0,
                Currency = invoice.Currency,
                IsBillable = false,
                Metadata = "{\"aggregation\":\"" + meter.Aggregation + "\"}",
                CreatedAt = now
            });
        }

        return lines;
    }

    public async Task<decimal> GetBillableAddonTotalAsync(
        Guid tenantId, DateTimeOffset periodStart, DateTimeOffset periodEnd, string currency, CancellationToken ct)
    {
        return await _db.TenantModuleSubscriptions.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.Status == "active" && item.Source == "addon"
                && item.Currency == currency && item.StartsAt < periodEnd
                && (item.EndsAt == null || item.EndsAt > periodStart))
            .SumAsync(item => item.Amount, ct);
    }

    private async Task RefreshPlansForBundleAsync(Guid bundleId, CancellationToken ct)
    {
        var planIds = await _db.PlatformPlanBundles.AsNoTracking()
            .Where(link => link.BundleId == bundleId)
            .Select(link => link.PlanId)
            .ToListAsync(ct);
        foreach (var planId in planIds)
        {
            var linkedBundleIds = await _db.PlatformPlanBundles.AsNoTracking()
                .Where(link => link.PlanId == planId)
                .Select(link => link.BundleId)
                .ToListAsync(ct);
            var defaultModuleIds = await _db.PlatformBundleModules.AsNoTracking()
                .Where(link => linkedBundleIds.Contains(link.BundleId) && link.IncludedByDefault)
                .Select(link => link.ModuleId)
                .Distinct()
                .ToListAsync(ct);
            var entitlements = await _db.PlatformPlanModuleEntitlements
                .Where(item => item.PlanId == planId)
                .ToListAsync(ct);
            var existingDefaults = entitlements.Where(item => item.EntitlementSource == "bundle_default").ToList();
            var manualModuleIds = entitlements
                .Where(item => item.EntitlementSource != "bundle_default")
                .Select(item => item.ModuleId)
                .ToHashSet();
            var defaultModuleSet = defaultModuleIds.ToHashSet();
            _db.PlatformPlanModuleEntitlements.RemoveRange(existingDefaults
                .Where(item => !defaultModuleSet.Contains(item.ModuleId)));
            var existingDefaultIds = existingDefaults
                .Where(item => defaultModuleSet.Contains(item.ModuleId))
                .Select(item => item.ModuleId)
                .ToHashSet();
            foreach (var moduleId in defaultModuleIds.Where(id =>
                         !manualModuleIds.Contains(id) && !existingDefaultIds.Contains(id)))
            {
                _db.PlatformPlanModuleEntitlements.Add(new PlatformPlanModuleEntitlement
                {
                    PlanId = planId,
                    ModuleId = moduleId,
                    EntitlementSource = "bundle_default",
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }
        }
    }

    private async Task<string?> ActivateTenantAddonAsync(
        Guid tenantId, PlatformModule module, TenantSubscription subscription, CancellationToken ct)
    {
        if (!string.Equals(module.Currency, subscription.Currency, StringComparison.OrdinalIgnoreCase))
            return $"The add-on currency ({module.Currency}) must match the package currency ({subscription.Currency}).";

        var annual = string.Equals(subscription.BillingCycle, "annual", StringComparison.OrdinalIgnoreCase);
        var configuredPrice = annual ? module.DefaultAnnualPrice : module.DefaultMonthlyPrice;
        if (configuredPrice is null)
            return $"{(annual ? "Annual" : "Monthly")} pricing is not configured for {module.DisplayName}.";

        var now = DateTimeOffset.UtcNow;
        var existing = await _db.TenantModuleSubscriptions.FirstOrDefaultAsync(
            item => item.TenantId == tenantId && item.ModuleId == module.Id, ct);
        if (existing is null)
        {
            existing = new TenantModuleSubscription
            {
                TenantId = tenantId,
                ModuleId = module.Id,
                CreatedAt = now
            };
            _db.TenantModuleSubscriptions.Add(existing);
        }
        existing.Status = "active";
        existing.Source = "addon";
        existing.BillingCycle = subscription.BillingCycle;
        existing.Amount = configuredPrice.Value;
        existing.Currency = module.Currency;
        existing.StartsAt = subscription.CurrentPeriodEnd;
        existing.EndsAt = null;
        existing.CancelledAt = null;
        existing.UpdatedAt = now;
        return null;
    }

    private static TenantAvailableAddonDto ToTenantAvailableAddonDto(PlatformModule module) =>
        new(module.ModuleKey, module.DisplayName, module.Description,
            module.DefaultMonthlyPrice, module.DefaultAnnualPrice, module.Currency, module.UsageUnit);

    private static string CacheKey(Guid tenantId) => $"tenant-entitlements:{tenantId}";
    private void InvalidateAllEntitlementCache()
    {
        // IMemoryCache has no enumerate; entitlement cache has short TTL.
        // Individual tenant keys are removed on tenant module updates.
    }

    private static IReadOnlyList<string> ParseStringArrayMetadata(string? metadata, string property)
    {
        if (string.IsNullOrWhiteSpace(metadata)) return [];
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(metadata);
            if (!doc.RootElement.TryGetProperty(property, out var arr) || arr.ValueKind != System.Text.Json.JsonValueKind.Array) return [];
            return arr.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String)
                .Select(e => e.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).Cast<string>().ToList();
        }
        catch { return []; }
    }
}

public record TenantEntitlementEvaluation(
    Guid TenantId,
    string? PlanKey,
    string? SubscriptionStatus,
    bool LegacyAllowAll,
    string EntitlementUiMode,
    bool StrictEnforcement,
    string UsageBillingMode,
    bool PublicStorefrontBypass,
    IReadOnlyDictionary<string, TenantEntitlementDto> Entitlements);
