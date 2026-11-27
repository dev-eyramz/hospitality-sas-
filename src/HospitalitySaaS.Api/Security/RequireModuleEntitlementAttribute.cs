using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HospitalitySaaS.Api.Security;

/// <summary>
/// Hard entitlement gate for module-scoped tenant endpoints.
/// Platform-admin requests and requests without a tenant context are not blocked here.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequireModuleEntitlementAttribute : Attribute, IAsyncAuthorizationFilter
{
    public string ModuleKey { get; }

    public RequireModuleEntitlementAttribute(string moduleKey)
    {
        ModuleKey = moduleKey;
    }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var httpContext = context.HttpContext;
        var ct = httpContext.RequestAborted;
        var svc = httpContext.RequestServices.GetService(typeof(PlatformModuleBillingService)) as PlatformModuleBillingService;
        var hasAllowAnonymous = context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any();
        if (hasAllowAnonymous)
        {
            // Default: public/anonymous storefront bypass stays enabled. If explicitly disabled in platform config,
            // only authenticated tenant requests are entitlement-gated; anonymous requests still pass through.
            if (svc == null) return;
            var policy = await svc.GetEntitlementPolicyAsync(ct);
            if (policy.PublicBypass || httpContext.User?.Identity?.IsAuthenticated != true) return;
        }

        if (httpContext.User?.Identity?.IsAuthenticated != true)
            return;

        // Platform admins manage catalog/config; they are not tenant-entitlement gated.
        if (httpContext.User.IsInRole("PlatformAdmin") || httpContext.User.HasClaim("platform_admin", "true"))
            return;

        var tenantContext = httpContext.RequestServices.GetService(typeof(ITenantContext)) as ITenantContext;
        var tenantId = tenantContext?.TenantId;
        if (tenantId == null)
            return;

        var db = httpContext.RequestServices.GetService(typeof(AppDbContext)) as AppDbContext;
        var configuration = httpContext.RequestServices.GetService(typeof(IConfiguration)) as IConfiguration;
        if (db is not null && configuration is not null
            && await TemporaryModuleAccessOverride.AppliesToAsync(
                httpContext.User, tenantId.Value, db, configuration, ct))
            return;

        if (svc == null)
        {
            context.Result = new ObjectResult(new { error = "Entitlement service unavailable" }) { StatusCode = 503 };
            return;
        }

        bool allowed;
        try
        {
            allowed = await svc.HasModuleAccessAsync(tenantId.Value, ModuleKey, ct);
        }
        catch (Exception)
        {
            context.Result = new ObjectResult(new { error = "Unable to evaluate module entitlement" }) { StatusCode = 503 };
            return;
        }

        if (allowed) return;

        context.Result = new ObjectResult(new
        {
            error = "Module not included in your subscription",
            code = "module_entitlement_required",
            moduleKey = ModuleKey
        })
        {
            StatusCode = StatusCodes.Status403Forbidden
        };
    }
}
