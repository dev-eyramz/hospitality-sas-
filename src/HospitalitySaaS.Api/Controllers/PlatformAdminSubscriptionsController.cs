using HospitalitySaaS.Application.PlatformAdmin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Platform admin endpoints for managing subscription plans, tenant
/// subscriptions, and the platform's Eganow billing configuration.
/// These are used by the platform owner to manage the SaaS billing.
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/subscriptions")]
[Authorize(Policy = "PlatformAdminAccess")]
public class PlatformAdminSubscriptionsController : ControllerBase
{
    // ── Plans ──────────────────────────────────────────────────────

    /// <summary>List all available subscription plans.</summary>
    [HttpGet("plans")]
    public async Task<ActionResult<List<SubscriptionPlanDto>>> ListPlans(
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var plans = await service.ListPlansAsync(ct);
        return Ok(plans);
    }

    /// <summary>Create a new subscription plan.</summary>
    [HttpPost("plans")]
    public async Task<ActionResult<SubscriptionPlanDto>> CreatePlan(
        [FromBody] CreateSubscriptionPlanRequest request,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var (success, error, plan) = await service.CreatePlanAsync(request, ct);
        if (!success)
            return BadRequest(new { error });
        return Ok(plan);
    }

    // ── Tenant Subscriptions ───────────────────────────────────────

    /// <summary>List all tenant subscriptions (for platform admin dashboard).</summary>
    [HttpGet]
    public async Task<ActionResult<List<TenantSubscriptionDto>>> ListSubscriptions(
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var subscriptions = await service.ListSubscriptionsAsync(ct);
        return Ok(subscriptions);
    }

    /// <summary>Get a specific tenant's subscription.</summary>
    [HttpGet("tenants/{tenantId:guid}")]
    public async Task<ActionResult<TenantSubscriptionDto>> GetTenantSubscription(
        Guid tenantId,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var subscription = await service.GetSubscriptionAsync(tenantId, ct);
        if (subscription is null)
            return NotFound(new { error = "No active subscription for this tenant" });
        return Ok(subscription);
    }

    /// <summary>Cancel a tenant's subscription.</summary>
    [HttpPost("{subscriptionId:guid}/cancel")]
    public async Task<ActionResult> CancelSubscription(
        Guid subscriptionId,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var (success, error) = await service.CancelSubscriptionAsync(subscriptionId, ct);
        if (!success)
            return BadRequest(new { error });
        return Ok(new { message = "Subscription cancelled" });
    }

    /// <summary>Manually trigger a subscription renewal.</summary>
    [HttpPost("{subscriptionId:guid}/renew")]
    public async Task<ActionResult> RenewSubscription(
        Guid subscriptionId,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var (success, error) = await service.ProcessRenewalAsync(subscriptionId, ct);
        if (!success)
            return BadRequest(new { error });
        return Ok(new { message = "Renewal processed" });
    }

    // ── Invoices ───────────────────────────────────────────────────

    /// <summary>List all invoices, optionally filtered by tenant.</summary>
    [HttpGet("invoices")]
    public async Task<ActionResult<List<SubscriptionInvoiceDto>>> ListInvoices(
        [FromQuery] Guid? tenantId,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var invoices = await service.ListInvoicesAsync(tenantId, ct);
        return Ok(invoices);
    }

    // ── Platform Billing Config ────────────────────────────────────

    /// <summary>Get the platform's Eganow billing configuration.</summary>
    [HttpGet("billing-config")]
    public async Task<ActionResult<PlatformBillingConfigDto>> GetBillingConfig(
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var config = await service.GetBillingConfigAsync(ct);
        if (config is null)
            return NotFound(new { error = "Platform billing not configured" });
        return Ok(config);
    }

    /// <summary>Create or update the platform's Eganow billing configuration.</summary>
    [HttpPut("billing-config")]
    public async Task<ActionResult> UpsertBillingConfig(
        [FromBody] UpdatePlatformBillingConfigRequest request,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ApiUsername))
            return BadRequest(new { error = "ApiUsername is required" });
        if (string.IsNullOrWhiteSpace(request.ApiPassword))
            return BadRequest(new { error = "ApiPassword is required" });
        if (string.IsNullOrWhiteSpace(request.MerchantCode))
            return BadRequest(new { error = "MerchantCode is required" });

        var (success, error) = await service.UpsertBillingConfigAsync(request, ct);
        if (!success)
            return BadRequest(new { error });
        return Ok(new { message = "Billing configuration saved" });
    }

    // ── Module catalog / entitlements / usage ───────────────────────

    [HttpGet("modules")]
    public async Task<ActionResult<List<PlatformModuleDto>>> ListModules(
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok(await service.ListModulesAsync(ct));

    [HttpGet("bundles")]
    public async Task<ActionResult<List<PlatformBundleDto>>> ListBundles(
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok(await service.ListBundlesAsync(ct));

    [HttpGet("usage-meters")]
    public async Task<ActionResult<List<UsageMeterDto>>> ListUsageMeters(
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok(await service.ListUsageMetersAsync(ct));

    [HttpGet("plans/{planId:guid}/entitlements")]
    public async Task<ActionResult<List<string>>> GetPlanEntitlements(
        Guid planId, [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok(await service.GetPlanModuleKeysAsync(planId, ct));

    [HttpPut("plans/{planId:guid}/entitlements")]
    public async Task<ActionResult> UpsertPlanEntitlements(
        Guid planId, [FromBody] UpsertPlanEntitlementsRequest request,
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
    {
        var (success, error) = await service.UpsertPlanEntitlementsAsync(request with { PlanId = planId }, ct);
        if (!success) return BadRequest(new { error });
        return Ok(new { message = "Plan entitlements updated" });
    }

    [HttpGet("tenants/{tenantId:guid}/module-subscriptions")]
    public async Task<ActionResult<List<TenantModuleSubscriptionDto>>> ListTenantModuleSubscriptions(
        Guid tenantId, [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok(await service.ListTenantModuleSubscriptionsAsync(tenantId, ct));

    [HttpPut("tenants/{tenantId:guid}/module-subscriptions")]
    public async Task<ActionResult> UpsertTenantModuleSubscription(
        Guid tenantId, [FromBody] UpsertTenantModuleSubscriptionRequest request,
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
    {
        var (success, error) = await service.UpsertTenantModuleSubscriptionAsync(request with { TenantId = tenantId }, ct);
        if (!success) return BadRequest(new { error });
        return Ok(new { message = "Tenant module subscription updated" });
    }

    [HttpGet("tenants/{tenantId:guid}/entitlements")]
    public async Task<ActionResult> GetTenantEntitlements(
        Guid tenantId, [FromServices] PlatformModuleBillingService service, CancellationToken ct)
    {
        var eval = await service.EvaluateTenantEntitlementsAsync(tenantId, ct);
        var effective = await service.GetEffectiveEntitlementsAsync(tenantId, ct);
        return Ok(new { eval.TenantId, eval.PlanKey, eval.SubscriptionStatus, eval.LegacyAllowAll, eval.EntitlementUiMode, eval.StrictEnforcement, eval.UsageBillingMode, eval.PublicStorefrontBypass, entitlements = effective });
    }

    [HttpGet("tenants/{tenantId:guid}/usage")]
    public async Task<ActionResult<List<TenantUsageSummaryDto>>> GetTenantUsage(
        Guid tenantId, [FromQuery] DateTimeOffset? periodStart, [FromQuery] DateTimeOffset? periodEnd,
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok(await service.GetUsageSummaryAsync(tenantId, periodStart, periodEnd, ct));

    [HttpPost("tenants/{tenantId:guid}/usage")]
    public async Task<ActionResult> RecordUsage(
        Guid tenantId, [FromBody] RecordUsageRequest request,
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
    {
        var (success, error) = await service.RecordUsageAsync(request with { TenantId = tenantId }, ct);
        if (!success) return BadRequest(new { error });
        return Ok(new { message = "Usage recorded" });
    }
}
