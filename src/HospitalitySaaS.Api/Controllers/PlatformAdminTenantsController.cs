using System.Security.Claims;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record UpdateTenantDto(string? Name, string? PlanTier, string? BillingEmail, string? VenueTypeDefault, int? MaxVenues, int? MaxStaff);
public record ChangeSubdomainDto(string Subdomain);
public record SetTenantStatusDto(string Status);
public record SetFeatureFlagDto(bool Enabled);

/// <summary>
/// The platform-owner back office: everything the audit's corrected
/// finding called out as missing — provisioning, configuring,
/// suspending, and monitoring tenants from the application itself
/// instead of hand-written SQL against the seed file.
///
/// [Authorize(Policy = "PlatformAdminAccess")] (registered in
/// Program.cs) requires a token with the "token_type"="platform_admin"
/// claim — a tenant user's Owner/Manager token, however privileged
/// within its own tenant, cannot satisfy this. This is the actual
/// security boundary for this controller, not [Authorize(Roles=...)]
/// (there is no tenant to scope a Roles check to here).
///
/// Every mutating action here is attributed to the calling admin via
/// CurrentAdminId and written to audit_logs by PlatformAdminAuditLogger
/// inside the service layer — see PlatformAdminTenantService's class
/// doc comment. CurrentAdminId throws if somehow called without a
/// valid NameIdentifier claim, which [Authorize(Policy = "PlatformAdminAccess")]
/// should make unreachable (that policy only accepts tokens
/// PlatformAdminAuthService issues, and those always carry one) —
/// failing loudly here is preferable to silently attributing an
/// action to Guid.Empty if that assumption is ever wrong.
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/tenants")]
[Authorize(Policy = "PlatformAdminAccess")]
public class PlatformAdminTenantsController : ControllerBase
{
    private readonly PlatformAdminTenantService _service;

    public PlatformAdminTenantsController(PlatformAdminTenantService service)
    {
        _service = service;
    }

    private Guid CurrentAdminId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("PlatformAdminOnly route reached without a NameIdentifier claim."));

    [HttpGet]
    public async Task<ActionResult<IEnumerable<TenantSummaryDto>>> List(CancellationToken ct)
        => Ok(await _service.ListAsync(ct));

    [HttpGet("onboarding-options")]
    public async Task<IActionResult> OnboardingOptions(
        [FromServices] PlatformSubscriptionService plans,
        [FromServices] AppDbContext db,
        CancellationToken ct)
    {
        var activePlans = await plans.ListPlansAsync(ct);
        var currencies = await db.IsoCurrencies.AsNoTracking()
            .OrderBy(currency => currency.Code)
            .Select(currency => new { currency.Code, currency.Name })
            .ToListAsync(ct);
        return Ok(new
        {
            venueTypes = Enum.GetNames<VenueType>(),
            plans = activePlans.Select(plan => new { plan.PlanKey, plan.DisplayName }),
            currencies,
            timeZones = TimeZoneInfo.GetSystemTimeZones()
                .Select(timeZone => timeZone.Id)
                .OrderBy(timeZone => timeZone)
        });
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<TenantDetailDto>> Get(Guid id, CancellationToken ct)
    {
        var tenant = await _service.GetAsync(id, ct);
        return tenant is null ? NotFound() : Ok(tenant);
    }

    /// <summary>
    /// The onboarding wizard from the audit: creates the tenant, its
    /// first venue, and an Owner login in one call. Returns the
    /// owner's email/password combo it was given so the platform
    /// admin can hand it off — a real deployment would email an
    /// invite + force a reset instead of a platform admin ever
    /// knowing the owner's password (out of scope this round, see
    /// "Password reset" in the audit's still-missing list).
    /// </summary>
    [HttpPost("onboard")]
    public async Task<IActionResult> Onboard([FromBody] OnboardTenantRequest request, CancellationToken ct)
    {
        var result = await _service.OnboardAsync(CurrentAdminId, request, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });

        return CreatedAtAction(nameof(Get), new { id = result.TenantId },
            new { tenantId = result.TenantId, ownerUserId = result.OwnerUserId, venueId = result.VenueId });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTenantDto dto, CancellationToken ct)
    {
        var updated = await _service.UpdateAsync(CurrentAdminId, id, new UpdateTenantRequest(dto.Name, dto.PlanTier, dto.BillingEmail, dto.VenueTypeDefault, dto.MaxVenues, dto.MaxStaff), ct);
        return updated ? Ok() : NotFound();
    }

    [HttpPut("{id:guid}/domain")]
    public async Task<IActionResult> ChangeSubdomain(Guid id, [FromBody] ChangeSubdomainDto dto, CancellationToken ct)
    {
        var (success, error) = await _service.ChangeSubdomainAsync(CurrentAdminId, id, dto.Subdomain, ct);
        if (!success)
            return error == "Tenant not found." ? NotFound() : Conflict(new { error });
        return Ok();
    }

    /// <summary>
    /// One generic status endpoint rather than four separate
    /// suspend/reactivate/offboard/maintenance actions — status is a
    /// flat enum-like string already validated against the same four
    /// values TenantResolutionMiddleware's lifecycle switch enforces
    /// (see 008_tenant_lifecycle_and_feature_flags.sql's CHECK
    /// constraint), so a single PUT keeps that list in exactly one
    /// place instead of four duplicated action methods drifting apart.
    /// </summary>
    [HttpPut("{id:guid}/status")]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] SetTenantStatusDto dto, CancellationToken ct)
    {
        try
        {
            var updated = await _service.SetStatusAsync(CurrentAdminId, id, dto.Status, ct);
            return updated ? Ok() : NotFound();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("{id:guid}/usage")]
    public async Task<IActionResult> GetUsage(Guid id, CancellationToken ct)
    {
        var usage = await _service.GetUsageAsync(id, ct);
        return usage is null ? NotFound() : Ok(usage);
    }

    [HttpGet("{id:guid}/feature-flags")]
    public async Task<ActionResult<IEnumerable<FeatureFlagDto>>> GetFeatureFlags(Guid id, CancellationToken ct)
        => Ok(await _service.GetFeatureFlagsAsync(id, ct));

    [HttpPut("{id:guid}/feature-flags/{featureKey}")]
    public async Task<IActionResult> SetFeatureFlag(Guid id, string featureKey, [FromBody] SetFeatureFlagDto dto, CancellationToken ct)
    {
        await _service.SetFeatureFlagAsync(CurrentAdminId, id, featureKey, dto.Enabled, ct);
        return Ok();
    }
}

/// <summary>
/// Read side of PlatformAdminAuditLogger — separate controller
/// because it's not scoped to one tenant (GET /tenants/{id}/... would
/// wrongly imply that), routed instead at api/v1/platform-admin/audit-log
/// with an optional tenantId query filter for "show me everything
/// that happened to this one tenant."
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/audit-log")]
[Authorize(Policy = "PlatformAdminAccess")]
public class PlatformAdminAuditLogController : ControllerBase
{
    private readonly PlatformAdminTenantService _service;

    public PlatformAdminAuditLogController(PlatformAdminTenantService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<PlatformAdminAuditEntryDto>>> Get(
        [FromQuery] Guid? tenantId, [FromQuery] int limit, CancellationToken ct)
        => Ok(await _service.GetAuditLogAsync(tenantId, limit == 0 ? 100 : limit, ct));
}
