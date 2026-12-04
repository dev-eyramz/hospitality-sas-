using HospitalitySaaS.Api.Common;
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
    string CurrencyCode,
    string? StorefrontHost);

[ApiController]
[Route("api/v1/marketplace/storefronts")]
[AllowAnonymous]
public sealed class StorefrontMarketplaceController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly string? _storefrontBaseDomain;

    public StorefrontMarketplaceController(
        AppDbContext db,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        _db = db;
        _storefrontBaseDomain = NormalizeBaseDomain(configuration["Storefront:BaseDomain"])
            ?? (!environment.IsDevelopment()
                ? NormalizeBaseDomain(configuration.GetSection("Cors:StorefrontApexDomains").Get<string[]>()?.FirstOrDefault())
                : null);
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<MarketplaceStorefrontDto>>> List(
        [FromQuery] PageRequest page,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var moduleId = await _db.PlatformModules.AsNoTracking()
            .Where(module => module.ModuleKey == "storefront_online_ordering" && module.IsActive)
            .Select(module => (Guid?)module.Id)
            .FirstOrDefaultAsync(ct);

        if (moduleId is null)
            return Ok(new PagedResult<MarketplaceStorefrontDto>(Array.Empty<MarketplaceStorefrontDto>(), page.Page, page.PageSize, 0));

        var addonTenantIds = _db.TenantModuleSubscriptions.AsNoTracking()
            .Where(subscription =>
                subscription.ModuleId == moduleId.Value &&
                subscription.Status == "active" &&
                subscription.StartsAt <= now &&
                (subscription.EndsAt == null || subscription.EndsAt > now))
            .Select(subscription => subscription.TenantId);

        var planTenantIds =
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
            select subscription.TenantId;

        var entitledTenantIds = addonTenantIds.Union(planTenantIds);

        var storefronts = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Status == "active" && entitledTenantIds.Contains(tenant.Id))
            .OrderBy(tenant => tenant.Name)
            .ThenBy(tenant => tenant.Id)
            .Select(tenant => new MarketplaceStorefrontDto(
                tenant.Name,
                tenant.Subdomain,
                tenant.VenueTypeDefault,
                tenant.CountryCode,
                tenant.CurrencyCode,
                _storefrontBaseDomain == null
                    ? null
                    : tenant.Subdomain + "." + _storefrontBaseDomain))
            .ToPagedResultAsync(page, ct);

        return Ok(storefronts);
    }

    private static string? NormalizeBaseDomain(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var domain = value.Trim().TrimEnd('.');
        if (domain.Contains("://", StringComparison.Ordinal) ||
            domain.Contains('/') ||
            Uri.CheckHostName(domain) == UriHostNameType.Unknown)
            return null;
        return domain;
    }
}
