using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Tenant-facing endpoints for subscription management. Tenants use
/// these to view their subscription, subscribe to a plan, and see
/// their invoice history.
/// </summary>
[ApiController]
[Route("api/v1/subscription")]
[Authorize]
public class TenantSubscriptionController : ControllerBase
{
    /// <summary>Get available subscription plans.</summary>
    [HttpGet("plans")]
    public async Task<ActionResult<List<SubscriptionPlanDto>>> ListPlans(
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var plans = await service.ListPlansAsync(ct);
        return Ok(plans);
    }

    /// <summary>Get the current tenant's subscription.</summary>
    [HttpGet]
    public async Task<ActionResult<TenantSubscriptionDto>> GetMySubscription(
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });

        var subscription = await service.GetSubscriptionAsync(tenantContext.TenantId.Value, ct);
        if (subscription is null)
            return NotFound(new { error = "No active subscription", hasSubscription = false });
        return Ok(subscription);
    }

    /// <summary>Subscribe to a plan. Charges the first payment via Eganow.</summary>
    [HttpPost]
    public async Task<ActionResult> Subscribe(
        [FromBody] CreateSubscriptionRequest request,
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });

        // Override tenant ID with the resolved tenant
        var requestWithTenant = request with { TenantId = tenantContext.TenantId.Value };

        if (string.IsNullOrWhiteSpace(request.PaymentMethod))
            return BadRequest(new { error = "Payment method is required (e.g., 'mobile_money')" });
        if (string.IsNullOrWhiteSpace(request.PaymentPhone))
            return BadRequest(new { error = "Payment phone number is required" });

        var (success, error, subscriptionId) = await service.CreateSubscriptionAsync(requestWithTenant, ct);
        if (!success)
            return BadRequest(new { error });

        return Ok(new
        {
            message = "Subscription created successfully",
            subscriptionId,
            status = "active"
        });
    }

    /// <summary>Get the current tenant's invoice history.</summary>
    [HttpGet("invoices")]
    public async Task<ActionResult<List<SubscriptionInvoiceDto>>> GetMyInvoices(
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });

        var invoices = await service.ListInvoicesAsync(tenantContext.TenantId.Value, ct);
        return Ok(invoices);
    }

    /// <summary>Get effective module entitlements for the current tenant.</summary>
    [HttpGet("entitlements")]
    public async Task<ActionResult> GetMyEntitlements(
        [FromServices] PlatformModuleBillingService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var eval = await service.EvaluateTenantEntitlementsAsync(tenantContext.TenantId.Value, ct);
        var effective = await service.GetEffectiveEntitlementsAsync(tenantContext.TenantId.Value, ct);
        return Ok(new { eval.TenantId, eval.PlanKey, eval.SubscriptionStatus, eval.LegacyAllowAll, eval.EntitlementUiMode, eval.StrictEnforcement, eval.UsageBillingMode, eval.PublicStorefrontBypass, entitlements = effective });
    }

    /// <summary>List active module catalog for tenant-facing billing UI.</summary>
    [HttpGet("modules")]
    public async Task<ActionResult<List<PlatformModuleDto>>> ListModules(
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok((await service.ListModulesAsync(ct)).Where(m => m.IsActive).ToList());

    /// <summary>Get current tenant usage summary for the requested/current period.</summary>
    [HttpGet("usage")]
    public async Task<ActionResult<List<TenantUsageSummaryDto>>> GetMyUsage(
        [FromQuery] DateTimeOffset? periodStart, [FromQuery] DateTimeOffset? periodEnd,
        [FromServices] PlatformModuleBillingService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        return Ok(await service.GetUsageSummaryAsync(tenantContext.TenantId.Value, periodStart, periodEnd, ct));
    }
}

/// <summary>
/// Webhook endpoint for Eganow payment callbacks. This is called by
/// Eganow when a subscription payment is completed or fails.
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/subscriptions/webhook")]
[AllowAnonymous]
public class SubscriptionWebhookController : ControllerBase
{
    /// <summary>
    /// Handle Eganow payment webhook callback.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult> HandleWebhook(
        [FromBody] EganowWebhookPayload payload,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        // Eganow sends payment status updates
        // Status: "successful" / "02" = success, "failed" / "03" = failure
        var success = payload.Status == "successful" || payload.Status == "02";
        var failureReason = success ? null : payload.Message ?? "Payment failed";

        var (handled, error) = await service.HandlePaymentWebhookAsync(
            payload.Reference ?? "", success, failureReason, ct);

        if (!handled)
        {
            // Log but return 200 to prevent retries for unknown transactions
            return Ok(new { received = true, handled = false, error });
        }

        return Ok(new { received = true, handled = true });
    }
}

public record EganowWebhookPayload(
    string? Reference,
    string? Status,
    string? Message,
    string? Amount,
    string? Msisdn);
