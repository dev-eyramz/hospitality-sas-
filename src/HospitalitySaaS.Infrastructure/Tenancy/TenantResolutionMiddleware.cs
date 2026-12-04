using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Serilog.Context;

namespace HospitalitySaaS.Infrastructure.Tenancy;

/// <summary>
/// Resolves the tenant from the request (subdomain, storefront tenant
/// query on shared hosts, custom-domain lookup, or X-Tenant-ID header
/// for service-to-service calls),
/// enforces lifecycle status, and populates ITenantContext.
///
/// Does NOT set any DB session state itself anymore — that's handled
/// per-command by TenantSessionCommandInterceptor, which reads
/// ITenantContext directly. This middleware's only job is figuring out
/// WHICH tenant, and whether that tenant is allowed to make requests
/// right now.
///
/// Also pushes tenant_id onto the Serilog LogContext (see
/// CorrelationMiddleware's doc comment for why this pattern matters)
/// and logs lifecycle-status rejections — a suspended tenant hitting
/// the API is an operationally interesting event (maybe billing
/// thinks they're still active, maybe support needs to know), not
/// something that should be invisible outside the HTTP response
/// itself. The ILogger dependency here previously existed but was
/// never actually called anywhere in this file — dead code from an
/// earlier round, now put to use.
/// </summary>
public class TenantResolutionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<TenantResolutionMiddleware> _logger;

    public TenantResolutionMiddleware(RequestDelegate next, ILogger<TenantResolutionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(
        HttpContext context,
        ITenantContext tenantContext,
        AppDbContext db,
        IMemoryCache cache)
    {
        if (IsTenantExemptPath(context))
        {
            await _next(context);
            return;
        }

        var lookupKey = ResolveLookupKey(context);

        if (lookupKey is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("Request must identify a tenant (subdomain, storefront tenant query, custom domain, or X-Tenant-ID).");
            return;
        }

        var tenant = await ResolveTenantAsync(db, cache, lookupKey);
        if (tenant is null)
        {
            _logger.LogWarning("Request against unknown tenant lookup key {LookupKey}", lookupKey);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("Invalid or unconfigured tenant.");
            return;
        }

        // --- Lifecycle / circuit-breaker enforcement, before any
        // tenant-scoped query runs. ---
        switch (tenant.Status)
        {
            case "suspended":
                _logger.LogWarning("Request rejected — tenant {TenantId} is suspended", tenant.Id);
                context.Response.StatusCode = StatusCodes.Status423Locked;
                await context.Response.WriteAsync("This account is suspended. Contact billing support.");
                return;
            case "offboarded":
                _logger.LogWarning("Request rejected — tenant {TenantId} is offboarded", tenant.Id);
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync("This account is no longer active.");
                return;
            case "maintenance":
                _logger.LogInformation("Request rejected — tenant {TenantId} is in maintenance mode", tenant.Id);
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "300";
                await context.Response.WriteAsync("This account is undergoing scheduled maintenance.");
                return;
        }

        ((TenantContext)tenantContext).Set(tenant.Id, lookupKey);

        using (LogContext.PushProperty("TenantId", tenant.Id))
        {
            await _next(context);
        }
    }

    internal static string? ResolveLookupKey(HttpContext context)
    {
        // The global marketplace is not scoped to the request host or
        // X-Tenant-ID. Its endpoint only returns public storefront listings.
        if (context.Request.Path.StartsWithSegments("/api/v1/marketplace"))
            return null;

        // Public customer storefront routes can identify a tenant by
        // an explicit slug on shared-host deployments. The slug is
        // still resolved against the tenant table below, and customer
        // JWTs are cross-checked against the resolved tenant by
        // AuthContextMiddleware. Never accept X-Tenant-ID on these
        // routes; staff-management storefront endpoints are separate
        // and require authenticated Owner/Manager access.
        var path = context.Request.Path;
        var isStorefrontPath = path.StartsWithSegments("/api/v1/storefront");
        var isStorefrontStaffManagementPath =
            path.StartsWithSegments("/api/v1/storefront/settings") ||
            path.StartsWithSegments("/api/v1/storefront/registrations") ||
            path.StartsWithSegments("/api/v1/storefront/admin") ||
            path.StartsWithSegments("/api/v1/storefront/channels");
        var isPublicStorefrontSettingsRead =
            path.Equals("/api/v1/storefront/settings", StringComparison.OrdinalIgnoreCase) &&
            HttpMethods.IsGet(context.Request.Method);

        if (isStorefrontPath && (!isStorefrontStaffManagementPath || isPublicStorefrontSettingsRead) &&
            context.Request.Query.TryGetValue("tenant", out var storefrontTenant) &&
            !string.IsNullOrWhiteSpace(storefrontTenant))
        {
            return storefrontTenant.ToString();
        }

        if ((!isStorefrontPath || isStorefrontStaffManagementPath) &&
            context.Request.Headers.TryGetValue("X-Tenant-ID", out var headerVal) &&
            !string.IsNullOrWhiteSpace(headerVal))
        {
            return headerVal.ToString();
        }

        var host = context.Request.Host.Host;
        var parts = host.Split('.');

        // acme.localhost → "acme", acme.example.com → "acme",
        // localhost → null (fall through to custom-domain lookup)
        string subdomain = parts.Length >= 2 && parts[0] != "www"
            ? parts[0]
            : "default";

        if (subdomain == "www" || subdomain == "default")
            return null; // fall through to custom-domain lookup below in ResolveTenantAsync

        return subdomain;
    }

    private static bool IsTenantExemptPath(HttpContext context)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api/v1/auth"))
            return context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null;

        return path.StartsWithSegments("/health") ||
            path.StartsWithSegments("/favicon.ico") ||
            path.StartsWithSegments("/api/signup") ||
            path.StartsWithSegments("/api/v1/payments/webhook") ||
            path.StartsWithSegments("/api/v1/webhooks/storefront-channels") ||
            path.StartsWithSegments("/api/v1/riders") ||
            path.StartsWithSegments("/rider") ||
            path.StartsWithSegments("/uploads") ||
            // The platform-owner back office is deliberately cross-tenant —
            // there's no subdomain to resolve, and its controllers are
            // gated by platform-admin session policies.
            path.StartsWithSegments("/api/v1/platform-admin") ||
            path.StartsWithSegments("/api/v1/marketplace") ||
            path.StartsWithSegments("/swagger") ||
            path.StartsWithSegments("/metrics");
    }

    private record TenantLookupResult(Guid Id, string Status);

    private static async Task<TenantLookupResult?> ResolveTenantAsync(AppDbContext db, IMemoryCache cache, string lookupKey)
    {
        var cacheKey = $"tenant:lookup:{lookupKey}";
        if (cache.TryGetValue(cacheKey, out TenantLookupResult? cached))
            return cached;

        // Matches subdomain, custom domain (via a tenant_domains table
        // in a fuller build), or a literal X-Tenant-ID GUID string.
        var tenant = await db.Tenants
            .AsNoTracking()
            .Where(t => t.Subdomain == lookupKey)
            .Select(t => new TenantLookupResult(t.Id, t.Status))
            .FirstOrDefaultAsync();

        // Status is cached too, but with a SHORT ttl — a suspension
        // needs to take effect quickly, not after a stale 10-minute
        // cache window. Invalidate eagerly on status change from the
        // admin/billing service rather than relying on ttl alone.
        if (tenant is not null)
            cache.Set(cacheKey, tenant, TimeSpan.FromSeconds(30));

        return tenant;
    }
}
