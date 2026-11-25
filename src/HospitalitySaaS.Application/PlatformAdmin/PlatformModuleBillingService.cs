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

public record PlatformBundleDto(
    Guid Id, string BundleKey, string DisplayName, string? Description,
    bool IsActive, int SortOrder, IReadOnlyList<string> ModuleKeys, IReadOnlyList<string> CommonAddonKeys);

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

public record UpsertPlanEntitlementsRequest(Guid PlanId, IReadOnlyList<string> ModuleKeys);
public record UpsertTenantModuleSubscriptionRequest(Guid TenantId, string ModuleKey, string? BillingCycle, decimal? Amount, string? Currency, string? Status, string? Source);
public record RecordUsageRequest(Guid TenantId, string MeterKey, decimal Quantity, DateTimeOffset? OccurredAt, string? SourceType, string? SourceId, DateTimeOffset? PeriodStart = null, DateTimeOffset? PeriodEnd = null);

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

    public async Task<List<PlatformBundleDto>> ListBundlesAsync(CancellationToken ct)
    {
        var bundles = await _db.PlatformBundles.OrderBy(b => b.SortOrder).ToListAsync(ct);
        var links = await _db.PlatformBundleModules.ToListAsync(ct);
        var modules = await _db.PlatformModules.ToDictionaryAsync(m => m.Id, m => m.ModuleKey, ct);
        return bundles.Select(b =>
        {
            var moduleKeys = links.Where(l => l.BundleId == b.Id && l.IncludedByDefault)
                .Select(l => modules.TryGetValue(l.ModuleId, out var k) ? k : null)
                .Where(k => k != null).Cast<string>().Distinct().OrderBy(k => k).ToList();
            var commonAddons = ParseStringArrayMetadata(b.Metadata, "common_addons");
            return new PlatformBundleDto(b.Id, b.BundleKey, b.DisplayName, b.Description, b.IsActive, b.SortOrder, moduleKeys, commonAddons);
        }).ToList();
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

    public async Task<(bool Success, string? Error)> UpsertPlanEntitlementsAsync(UpsertPlanEntitlementsRequest request, CancellationToken ct)
    {
        var plan = await _db.PlatformSubscriptionPlans.FirstOrDefaultAsync(p => p.Id == request.PlanId, ct);
        if (plan == null) return (false, "Plan not found");

        var requestedKeys = request.ModuleKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var modules = await _db.PlatformModules.Where(m => requestedKeys.Contains(m.ModuleKey)).ToListAsync(ct);
        var missing = requestedKeys.Except(modules.Select(m => m.ModuleKey), StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0) return (false, $"Unknown module keys: {string.Join(", ", missing)}");

        var existing = await _db.PlatformPlanModuleEntitlements.Where(e => e.PlanId == request.PlanId).ToListAsync(ct);
        _db.PlatformPlanModuleEntitlements.RemoveRange(existing);
        foreach (var module in modules)
        {
            _db.PlatformPlanModuleEntitlements.Add(new PlatformPlanModuleEntitlement
            {
                PlanId = request.PlanId,
                ModuleId = module.Id,
                EntitlementSource = "included",
                CreatedAt = DateTimeOffset.UtcNow
            });
        }
        await _db.SaveChangesAsync(ct);
        InvalidateAllEntitlementCache();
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
        var module = await _db.PlatformModules.FirstOrDefaultAsync(m => m.ModuleKey == request.ModuleKey.Trim(), ct);
        if (module == null) return (false, "Module not found");
        if (!await _db.Tenants.AnyAsync(t => t.Id == request.TenantId, ct)) return (false, "Tenant not found");

        var now = DateTimeOffset.UtcNow;
        var existing = await _db.TenantModuleSubscriptions.FirstOrDefaultAsync(s => s.TenantId == request.TenantId && s.ModuleId == module.Id, ct);
        var status = string.IsNullOrWhiteSpace(request.Status) ? "active" : request.Status.Trim().ToLowerInvariant();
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
        existing.BillingCycle = string.IsNullOrWhiteSpace(request.BillingCycle) ? existing.BillingCycle : request.BillingCycle.Trim().ToLowerInvariant();
        existing.Amount = request.Amount ?? (request.BillingCycle == "annual" ? module.DefaultAnnualPrice ?? 0 : module.DefaultMonthlyPrice ?? 0);
        existing.Currency = string.IsNullOrWhiteSpace(request.Currency) ? module.Currency : request.Currency.Trim().ToUpperInvariant();
        existing.EndsAt = status is "cancelled" or "expired" ? (existing.EndsAt ?? now) : existing.EndsAt;
        existing.CancelledAt = status == "cancelled" ? (existing.CancelledAt ?? now) : null;
        existing.UpdatedAt = now;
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

        if (sub?.PlanId != null)
        {
            var planModuleKeys = await _db.PlatformPlanModuleEntitlements.AsNoTracking()
                .Where(e => e.PlanId == sub.PlanId)
                .Join(_db.PlatformModules, e => e.ModuleId, m => m.Id, (e, m) => new { m.ModuleKey, m.DisplayName, m.Category, m.IsAddon, e.EntitlementSource })
                .ToListAsync(ct);

            if (planModuleKeys.Count == 0)
            {
                // Legacy plan with no explicit mappings: allow unless strict enforcement is configured.
                legacyAllowAll = !strict;
            }
            else
            {
                foreach (var m in planModuleKeys)
                    entitlements[m.ModuleKey] = new TenantEntitlementDto(m.ModuleKey, m.DisplayName, m.Category, m.IsAddon, m.EntitlementSource, "included");
            }
        }
        else
        {
            // No subscription record: legacy/ungated until explicit subscription is configured, unless strict.
            legacyAllowAll = !strict;
        }

        var tenantModules = await _db.TenantModuleSubscriptions.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Status == "active")
            .Include(s => s.Module)
            .ToListAsync(ct);
        foreach (var tm in tenantModules)
        {
            if (tm.Module == null || !tm.Module.IsActive) continue;
            entitlements[tm.Module.ModuleKey] = new TenantEntitlementDto(tm.Module.ModuleKey, tm.Module.DisplayName, tm.Module.Category, tm.Module.IsAddon, tm.Source, tm.Status);
        }

        var evaluation = new TenantEntitlementEvaluation(tenantId, sub?.Plan?.PlanKey, sub?.Status, legacyAllowAll, uiMode, strict, usageMode, publicBypass, entitlements);
        _cache.Set(cacheKey, evaluation, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = EntitlementCacheTtl,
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

    public async Task<List<PlatformSubscriptionInvoiceLine>> BuildInvoiceLinesAsync(PlatformSubscriptionInvoice invoice, TenantSubscription subscription, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var lines = new List<PlatformSubscriptionInvoiceLine>
        {
            new()
            {
                InvoiceId = invoice.Id,
                LineType = "base_plan",
                Description = $"Base plan ({subscription.BillingCycle})",
                Quantity = 1,
                UnitAmount = invoice.Amount,
                Amount = invoice.Amount,
                Currency = invoice.Currency,
                IsBillable = true,
                Metadata = "{}",
                CreatedAt = now
            }
        };

        var addons = await _db.TenantModuleSubscriptions.AsNoTracking()
            .Where(s => s.TenantId == invoice.TenantId && s.Status == "active" && s.Source == "addon")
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
        var periodStart = subscription.CurrentPeriodStart;
        var periodEnd = subscription.CurrentPeriodEnd;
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
