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
/// these to view their subscription, pay through the platform gateway,
/// and see their invoice history.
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
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var result = await service.GetSubscriptionPaymentOptionsAsync(tenantContext.TenantId.Value, ct);
        return result.Success ? Ok(result.Options) : BadRequest(new { error = result.Error });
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

    /// <summary>Subscribe to a plan using the platform payment provider.</summary>
    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<ActionResult> Subscribe(
        [FromBody] CreateSubscriptionRequest request,
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        [FromServices] IConfiguration configuration,
        [FromServices] IWebHostEnvironment environment,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });

        string? paymentReturnUrl = null;
        if (string.Equals(request.PaymentMethod, "card", StringComparison.OrdinalIgnoreCase))
        {
            var origin = Request.Headers.Origin.ToString();
            if (!TryBuildTrustedSubscriptionReturnUrl(origin, configuration, environment, out paymentReturnUrl))
                return BadRequest(new { error = "Card checkout requires a trusted application origin. Reload the subscription page and try again." });
        }

        var requestWithTenant = request with
        {
            TenantId = tenantContext.TenantId.Value,
            PaymentReturnUrl = paymentReturnUrl
        };

        var result = await service.CreateSubscriptionAsync(requestWithTenant, ct);
        if (!result.Success)
        {
            if (result.Conflict)
                return Conflict(new { error = result.Error });
            return BadRequest(new { error = result.Error });
        }

        var response = new
        {
            message = result.Error ?? (result.Status == "pending"
                ? "Payment is awaiting platform provider confirmation."
                : "Subscription created successfully."),
            subscriptionId = result.SubscriptionId,
            status = result.Status,
            paymentUrl = result.PaymentUrl
        };
        return result.Status == "pending" ? Accepted(response) : Ok(response);
    }

    [HttpPut("auto-renew")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> SetAutoRenew(
        [FromBody] SetSubscriptionAutoRenewRequest request,
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var result = await service.SetAutoRenewAsync(tenantContext.TenantId.Value, request.AutoRenew, ct);
        return result.Success
            ? Ok(new { message = request.AutoRenew ? "Automatic renewal enabled." : "Automatic renewal disabled." })
            : BadRequest(new { error = result.Error });
    }

    [HttpPut("plan-change")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> SchedulePlanChange(
        [FromBody] ScheduleSubscriptionPlanChangeRequest request,
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var result = await service.SchedulePlanChangeAsync(
            tenantContext.TenantId.Value, request.PlanId, request.BillingCycle, ct);
        return result.Success
            ? Ok(new { message = result.Error })
            : BadRequest(new { error = result.Error });
    }

    [HttpDelete("plan-change")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CancelPlanChange(
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var result = await service.CancelPlanChangeAsync(tenantContext.TenantId.Value, ct);
        return result.Success
            ? Ok(new { message = result.Error })
            : BadRequest(new { error = result.Error });
    }

    [HttpPut("cancellation")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> SetCancellation(
        [FromBody] SetSubscriptionCancellationRequest request,
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var result = await service.SetCancellationAtPeriodEndAsync(
            tenantContext.TenantId.Value, request.CancelAtPeriodEnd, ct);
        return result.Success
            ? Ok(new { message = result.Error })
            : BadRequest(new { error = result.Error });
    }

    [HttpPost("renew")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Renew(
        [FromBody] RenewSubscriptionPaymentRequest request,
        [FromServices] PlatformSubscriptionService service,
        [FromServices] ITenantContext tenantContext,
        [FromServices] IConfiguration configuration,
        [FromServices] IWebHostEnvironment environment,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });

        string? paymentReturnUrl = null;
        if (string.Equals(request.PaymentMethod, "card", StringComparison.OrdinalIgnoreCase))
        {
            var origin = Request.Headers.Origin.ToString();
            if (!TryBuildTrustedSubscriptionReturnUrl(origin, configuration, environment, out paymentReturnUrl))
                return BadRequest(new { error = "Card checkout requires a trusted application origin. Reload the subscription page and try again." });
        }

        var result = await service.ProcessTenantRenewalAsync(
            tenantContext.TenantId.Value, request with { PaymentReturnUrl = paymentReturnUrl }, ct);
        if (!result.Success)
            return BadRequest(new { error = result.Error });
        return result.Pending
            ? Accepted(new { message = result.Error ?? "Subscription payment is awaiting platform provider confirmation.", status = "pending", paymentUrl = result.PaymentUrl })
            : Ok(new { message = result.Error ?? "Subscription renewed.", paymentUrl = result.PaymentUrl });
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

    [HttpGet("addons")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<ActionResult<TenantAddonCatalogDto>> GetAddons(
        [FromServices] PlatformModuleBillingService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var catalog = await service.GetTenantAddonCatalogAsync(tenantContext.TenantId.Value, ct);
        return Ok(catalog ?? new TenantAddonCatalogDto([], [], [], []));
    }

    [HttpPost("addons/{moduleKey}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> AddAddon(
        string moduleKey,
        [FromServices] PlatformModuleBillingService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var (success, error) = await service.AddTenantAddonAsync(tenantContext.TenantId.Value, moduleKey, ct);
        return success ? Ok(new { message = "Add-on scheduled for the next billing period." })
            : BadRequest(new { error });
    }

    [HttpPost("addon-requests")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RequestAddon(
        [FromBody] CreateTenantAddonRequest request,
        [FromServices] PlatformModuleBillingService service,
        [FromServices] ITenantContext tenantContext,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is null)
            return Unauthorized(new { error = "Tenant context required" });
        var (success, error) = await service.RequestTenantAddonAsync(
            tenantContext.TenantId.Value, request.ModuleKey, request.Reason, ct);
        return success ? Accepted(new { message = "Add-on request sent to the platform administrator." })
            : BadRequest(new { error });
    }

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

    private static bool TryBuildTrustedSubscriptionReturnUrl(
        string origin, IConfiguration configuration, IWebHostEnvironment environment,
        out string? returnUrl)
    {
        returnUrl = null;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || uri.AbsolutePath != "/"
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        var authority = uri.GetLeftPart(UriPartial.Authority);
        var allowedOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        var isConfiguredOrigin = allowedOrigins.Contains(authority, StringComparer.OrdinalIgnoreCase);
        var isDevelopmentLocalOrigin = environment.IsDevelopment()
            && uri.Scheme == Uri.UriSchemeHttp
            && (uri.Host == "localhost" || uri.Host == "127.0.0.1");
        var apexDomains = configuration.GetSection("Cors:StorefrontApexDomains").Get<string[]>()
            ?? (environment.IsDevelopment() ? ["hospitality-sas.local"] : ["hospitality-sas.com"]);
        var isTrustedApex = uri.Scheme == Uri.UriSchemeHttps
            && apexDomains.Any(apex => string.Equals(uri.Host, apex, StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith("." + apex, StringComparison.OrdinalIgnoreCase));

        if (!isConfiguredOrigin && !isDevelopmentLocalOrigin && !isTrustedApex)
            return false;

        returnUrl = $"{authority}/settings/billing";
        return true;
    }
}

public record CreateTenantAddonRequest(string ModuleKey, string? Reason);
public record SetSubscriptionAutoRenewRequest(bool AutoRenew);
public record ScheduleSubscriptionPlanChangeRequest(Guid PlanId, string BillingCycle);
public record SetSubscriptionCancellationRequest(bool CancelAtPeriodEnd);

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
