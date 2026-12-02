using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Infrastructure.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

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
        var plans = await service.ListPlansAsync(ct, includeInactive: true);
        return Ok(plans);
    }

    /// <summary>Create a new subscription plan.</summary>
    [HttpPost("plans")]
    [Authorize(Policy = "PlatformAdminWrite")]
    public async Task<ActionResult<SubscriptionPlanDto>> CreatePlan(
        [FromBody] SaveSubscriptionPlanRequest request,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var (success, error, plan) = await service.CreatePlanAsync(request, ct);
        if (!success)
            return BadRequest(new { error });
        return Ok(plan);
    }

    [HttpPut("plans/{planId:guid}")]
    [Authorize(Policy = "PlatformAdminWrite")]
    public async Task<ActionResult<SubscriptionPlanDto>> UpdatePlan(
        Guid planId,
        [FromBody] SaveSubscriptionPlanRequest request,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var (success, error, plan) = await service.UpdatePlanAsync(planId, request, ct);
        if (!success)
            return error == "Plan not found." ? NotFound(new { error }) : BadRequest(new { error });
        return Ok(plan);
    }

    [HttpDelete("plans/{planId:guid}")]
    [Authorize(Policy = "PlatformAdminWrite")]
    public async Task<IActionResult> ArchivePlan(
        Guid planId,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var (success, error) = await service.ArchivePlanAsync(planId, ct);
        if (!success)
            return NotFound(new { error });
        return NoContent();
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
        var (success, error, pending, paymentUrl) = await service.ProcessRenewalAsync(subscriptionId, ct);
        if (pending)
            return Accepted(new { message = error, status = "pending", paymentUrl });
        if (!success)
            return BadRequest(new { error });
        return Ok(new { message = "Payment submitted for Platform Admin reconciliation.", paymentUrl });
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

    [HttpPost("invoices/{invoiceId:guid}/refresh")]
    public async Task<IActionResult> RefreshInvoiceStatus(
        Guid invoiceId,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var result = await service.RefreshInvoiceStatusAsync(invoiceId, ct);
        if (!result.Success)
            return BadRequest(new { error = result.Error, status = result.Status });
        return Ok(new { status = result.Status });
    }

    [HttpPost("invoices/{invoiceId:guid}/reconcile")]
    [Authorize(Policy = "PlatformAdminWrite")]
    public async Task<IActionResult> ReconcileInvoice(
        Guid invoiceId,
        [FromBody] ManualReconcileSubscriptionInvoiceRequest request,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var adminId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.Identity?.Name;
        if (string.IsNullOrWhiteSpace(adminId))
            return Unauthorized(new { error = "Authenticated Platform Admin identity is required." });
        var result = await service.ManuallyReconcileInvoiceAsync(
            invoiceId, adminId, request.ExternalReference, ct);
        if (!result.Success)
            return BadRequest(new { error = result.Error });
        return Ok(new { message = "Payment reconciled and subscription activated." });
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
    [Authorize(Policy = "PlatformAdminWrite")]
    public async Task<ActionResult> UpsertBillingConfig(
        [FromBody] UpdatePlatformBillingConfigRequest request,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ApiUsername))
            return BadRequest(new { error = "ApiUsername is required" });
        if (string.IsNullOrWhiteSpace(request.MerchantCode))
            return BadRequest(new { error = "MerchantCode is required" });

        var (success, error) = await service.UpsertBillingConfigAsync(request, ct);
        if (!success)
            return BadRequest(new { error });
        return Ok(new { message = "Billing configuration saved" });
    }

    [HttpGet("billing-config/beneficiary")]
    public async Task<ActionResult<PlatformSettlementConfigDto>> GetPlatformSettlementConfig(
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct) =>
        Ok(await service.GetPlatformSettlementConfigAsync(ct));

    [HttpPut("billing-config/beneficiary")]
    [Authorize(Policy = "PlatformAdminWrite")]
    public async Task<ActionResult> UpsertPlatformSettlementConfig(
        [FromBody] UpdatePlatformSettlementConfigRequest request,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var (success, error) = await service.UpsertPlatformSettlementConfigAsync(request, ct);
        if (!success)
            return BadRequest(new { error });
        return Ok(await service.GetPlatformSettlementConfigAsync(ct));
    }

    [HttpGet("billing-config/payout-partners")]
    public async Task<ActionResult<IReadOnlyList<EganowPartner>>> GetPlatformPayoutPartners(
        [FromServices] PlatformSubscriptionService service, CancellationToken ct)
        => Ok(await service.GetPlatformPayoutPartnersAsync(ct));

    [HttpGet("billing-config/settlement-balances")]
    public async Task<ActionResult<AccountBalances>> GetSettlementBalances(
        [FromServices] PlatformSubscriptionService service, CancellationToken ct)
    {
        var balances = await service.GetPlatformPaymentBalancesAsync(ct);
        return balances is null ? BadRequest(new { error = "Could not retrieve platform Eganow account balances." }) : Ok(balances);
    }

    [HttpGet("billing-config/payouts")]
    public async Task<ActionResult<List<PlatformPayoutDto>>> ListPlatformPayouts(
        [FromQuery] int limit, [FromServices] PlatformSubscriptionService service, CancellationToken ct)
        => Ok(await service.ListPlatformPayoutsAsync(limit == 0 ? 50 : limit, ct));

    [HttpGet("billing-config/transfers")]
    public async Task<ActionResult<List<PlatformTransferDto>>> ListPlatformTransfers(
        [FromQuery] int limit, [FromServices] PlatformSubscriptionService service, CancellationToken ct)
        => Ok(await service.ListPlatformTransfersAsync(limit == 0 ? 50 : limit, ct));

    [HttpPost("billing-config/transfer")]
    public async Task<IActionResult> TransferPlatformFunds(
        [FromBody] PlatformManualTransferRequest request, [FromServices] PlatformSubscriptionService service, CancellationToken ct)
    {
        var result = await service.TransferPlatformFundsAsync(request.Amount, ct);
        return result.Success ? Ok(result.Transfer) : Conflict(new { error = result.Error, transfer = result.Transfer });
    }

    [HttpPost("billing-config/payouts")]
    public async Task<IActionResult> InitiatePlatformPayout(
        [FromBody] PlatformManualPayoutRequest request, [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        var result = await service.InitiatePlatformPayoutAsync(request, "platform-admin", request.SourceInvoiceId, null, ct);
        return result.Success ? Ok(result.Payout) : Conflict(new { error = result.Error, payout = result.Payout });
    }

    [HttpPost("billing-config/payouts/{payoutId:guid}/refresh")]
    public async Task<IActionResult> RefreshPlatformPayout(
        Guid payoutId, [FromServices] PlatformSubscriptionService service, CancellationToken ct)
    {
        var result = await service.RefreshPlatformPayoutAsync(payoutId, ct);
        return result.Success ? Ok(result.Payout) : BadRequest(new { error = result.Error, payout = result.Payout });
    }

    // ── Module catalog / entitlements / usage ───────────────────────

    [HttpGet("modules")]
    public async Task<ActionResult<List<PlatformModuleDto>>> ListModules(
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok(await service.ListModulesAsync(ct));

    [HttpPut("modules/{moduleId:guid}/pricing")]
    [Authorize(Policy = "PlatformAdminWrite")]
    public async Task<IActionResult> UpdateModulePricing(
        Guid moduleId,
        [FromBody] UpdatePlatformModulePricingRequest request,
        [FromServices] PlatformModuleBillingService service,
        CancellationToken ct)
    {
        var (success, error) = await service.UpdateModulePricingAsync(moduleId, request, ct);
        if (!success)
            return error == "Module not found." ? NotFound(new { error }) : BadRequest(new { error });
        return Ok(new { message = "Module pricing updated." });
    }

    [HttpGet("bundles")]
    public async Task<ActionResult<List<PlatformBundleDto>>> ListBundles(
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok(await service.ListBundlesAsync(ct));

    [HttpPut("bundles/{bundleKey}/modules")]
    public async Task<ActionResult> UpsertBundleModules(
        string bundleKey, [FromBody] UpsertBundleModulesRequest request,
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
    {
        var (success, error) = await service.UpsertBundleModulesAsync(request with { BundleKey = bundleKey }, ct);
        if (!success) return BadRequest(new { error });
        return Ok(new { message = "Base bundle modules updated." });
    }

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

    [HttpGet("addon-requests")]
    public async Task<ActionResult<List<TenantAddonRequestDto>>> ListAddonRequests(
        [FromQuery] Guid? tenantId, [FromServices] PlatformModuleBillingService service, CancellationToken ct)
        => Ok(await service.ListTenantAddonRequestsAsync(tenantId, ct));

    [HttpPost("addon-requests/{requestId:guid}/review")]
    public async Task<ActionResult> ReviewAddonRequest(
        Guid requestId, [FromBody] ReviewTenantAddonRequest request,
        [FromServices] PlatformModuleBillingService service, CancellationToken ct)
    {
        var (success, error) = await service.ReviewTenantAddonRequestAsync(
            requestId, request.Approve, User.Identity?.Name, ct);
        if (!success) return BadRequest(new { error });
        return Ok(new { message = request.Approve ? "Add-on request approved." : "Add-on request declined." });
    }
}

public record ReviewTenantAddonRequest(bool Approve);
