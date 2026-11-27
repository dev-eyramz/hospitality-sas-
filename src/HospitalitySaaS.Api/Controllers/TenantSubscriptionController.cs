using System.Globalization;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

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

    [HttpGet("payment-partners")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetPaymentPartners(
        [FromServices] PlatformSubscriptionService service, CancellationToken ct)
    {
        var result = await service.GetCollectionPartnersAsync(ct);
        return result.Success ? Ok(result.Partners) : BadRequest(new { error = result.Error });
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
            return NoContent();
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

        if (!string.Equals(request.PaymentMethod, "mobile_money", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Subscription billing currently supports mobile-money payments." });
        if (string.IsNullOrWhiteSpace(request.PaymentPhone))
            return BadRequest(new { error = "Payment phone number is required" });
        if (string.IsNullOrWhiteSpace(request.PaymentNetwork))
            return BadRequest(new { error = "Select a mobile-money payment partner." });

        var result = await service.CreateSubscriptionAsync(requestWithTenant, ct);
        if (!result.Success)
        {
            if (result.Conflict)
                return Conflict(new { error = result.Error });
            return BadRequest(new { error = result.Error });
        }

        var response = new
        {
            message = result.Status == "pending"
                ? "Payment is pending provider confirmation."
                : "Subscription created successfully.",
            subscriptionId = result.SubscriptionId,
            status = result.Status
        };
        return result.Status == "pending" ? Accepted(response) : Ok(response);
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
        [FromServices] AppDbContext db,
        [FromServices] IConfiguration configuration,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var eval = await service.EvaluateTenantEntitlementsAsync(tenantContext.TenantId.Value, ct);
        var hasTemporaryOverride = await TemporaryModuleAccessOverride.AppliesToAsync(
            User, tenantContext.TenantId.Value, db, configuration, ct);
        var effective = hasTemporaryOverride
            ? (await service.ListModulesAsync(ct))
                .Where(module => module.IsActive)
                .Select(module => new TenantEntitlementDto(
                    module.ModuleKey, module.DisplayName, module.Category, module.IsAddon,
                    "temporary_account_override", "active"))
                .ToList()
            : await service.GetEffectiveEntitlementsAsync(tenantContext.TenantId.Value, ct);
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
    [HttpPost("{provider}")]
    public async Task<ActionResult> HandleProviderWebhook(
        string provider, [FromServices] PlatformSubscriptionService service, CancellationToken ct)
    {
        if (!Enum.TryParse<PaymentGatewayProvider>(provider, true, out var paymentProvider))
            return BadRequest(new { error = $"Unsupported payment provider '{provider}'." });

        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var payload = await reader.ReadToEndAsync(ct);
        var signature = paymentProvider switch
        {
            PaymentGatewayProvider.Paystack => Request.Headers["x-paystack-signature"].ToString(),
            PaymentGatewayProvider.Eganow => Request.Headers["x-Auth"].ToString(),
            _ => string.Empty
        };
        var result = await service.HandleProviderWebhookAsync(paymentProvider, payload, signature, ct);
        return result.Success
            ? Ok(new { received = true, handled = true, status = result.Status })
            : BadRequest(new { received = true, handled = false, error = result.Error });
    }

    /// <summary>
    /// Handle Eganow payment webhook callback.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult> HandleWebhook(
        [FromBody] EganowWebhookPayload payload,
        [FromServices] PlatformSubscriptionService service,
        CancellationToken ct)
    {
        if (!await service.IsEganowSubscriptionWebhookAuthenticatedAsync(Request.Headers["x-Auth"].ToString(), ct))
            return Unauthorized(new { error = "Invalid payment webhook credentials." });

        var amount = payload.Amount is { ValueKind: JsonValueKind.Number } number
            && number.TryGetDecimal(out var numericAmount)
                ? numericAmount
                : payload.Amount is { ValueKind: JsonValueKind.String } text
                    && decimal.TryParse(text.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out numericAmount)
                        ? numericAmount
                        : (decimal?)null;

        var status = (payload.TransactionStatus ?? payload.Status)?.Trim().ToLowerInvariant();
        if (status is not ("successful" or "02" or "failed" or "03" or "pending" or "01"
            or "authentication_in_progress" or "expired" or "cancelled"))
            return BadRequest(new { error = "Unrecognized payment status." });

        var (handled, error) = await service.HandlePaymentWebhookAsync(
            payload.TransactionId ?? payload.Reference ?? "", amount, status,
            payload.FailureReason ?? payload.Message, ct);

        if (!handled)
            return BadRequest(new { received = true, handled = false, error });

        return Ok(new { received = true, handled = true, status });
    }
}

public record EganowWebhookPayload(
    string? TransactionId,
    string? TransactionStatus,
    string? Reference,
    string? Status,
    string? Message,
    string? FailureReason,
    JsonElement? Amount,
    string? Msisdn);
