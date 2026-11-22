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
[Authorize(Policy = "PlatformAdminOnly")]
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
}
