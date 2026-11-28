using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record MarketplaceStorefrontDto(
    string Name,
    string Subdomain,
    string? VenueType,
    string? CountryCode,
    string CurrencyCode);

[ApiController]
[Route("api/v1/marketplace/storefronts")]
[AllowAnonymous]
public sealed class StorefrontMarketplaceController : ControllerBase
{
    private readonly AppDbContext _db;

    public StorefrontMarketplaceController(AppDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MarketplaceStorefrontDto>>> List(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var moduleId = await _db.PlatformModules.AsNoTracking()
            .Where(module => module.ModuleKey == "storefront_online_ordering" && module.IsActive)
            .Select(module => (Guid?)module.Id)
            .FirstOrDefaultAsync(ct);

        if (moduleId is null)
            return Ok(Array.Empty<MarketplaceStorefrontDto>());

        var addonTenantIds = await _db.TenantModuleSubscriptions.AsNoTracking()
            .Where(subscription =>
                subscription.ModuleId == moduleId.Value &&
                subscription.Status == "active" &&
                subscription.StartsAt <= now &&
                (subscription.EndsAt == null || subscription.EndsAt > now))
            .Select(subscription => subscription.TenantId)
            .Distinct()
            .ToListAsync(ct);

        var planTenantIds = await (
            from subscription in _db.TenantSubscriptions.AsNoTracking()
            join plan in _db.PlatformSubscriptionPlans.AsNoTracking()
                on subscription.PlanId equals plan.Id
            join entitlement in _db.PlatformPlanModuleEntitlements.AsNoTracking()
                on plan.Id equals entitlement.PlanId
            where subscription.Status == "active" &&
                  subscription.CurrentPeriodStart <= now &&
                  subscription.CurrentPeriodEnd > now &&
                  plan.IsActive &&
                  entitlement.ModuleId == moduleId.Value
            select subscription.TenantId)
            .Distinct()
            .ToListAsync(ct);

        var entitledTenantIds = addonTenantIds.Concat(planTenantIds).Distinct().ToArray();
        if (entitledTenantIds.Length == 0)
            return Ok(Array.Empty<MarketplaceStorefrontDto>());

        var storefronts = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Status == "active" && entitledTenantIds.Contains(tenant.Id))
            .OrderBy(tenant => tenant.Name)
            .Select(tenant => new MarketplaceStorefrontDto(
                tenant.Name,
                tenant.Subdomain,
                tenant.VenueTypeDefault,
                tenant.CountryCode,
                tenant.CurrencyCode))
            .ToListAsync(ct);

        return Ok(storefronts);
    }
}
