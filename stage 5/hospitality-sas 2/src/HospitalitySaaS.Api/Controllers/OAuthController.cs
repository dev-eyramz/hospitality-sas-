using System.Security.Claims;
using HospitalitySaaS.Application.Auth;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record OAuthAuthorizeUrlDto(string RedirectUri, string? Subdomain);
public record OAuthCallbackDto(string Code, string State, string? Subdomain);

/// <summary>
/// OAuth/SSO — "Sign in with Google" and "Sign in with Apple," both
/// pluggable per-tenant (see OAuthProviderFactory). Same anonymous
/// + subdomain-in-body tenant resolution pattern as AuthController's
/// login/register (see TryResolveTenantAsync) for the pre-authentication
/// endpoints below, since neither a Host-header-based subdomain nor a
/// JWT is guaranteed to be present yet.
///
/// [EnableRateLimiting("oauth")] on the callback — same reasoning as
/// AuthController's "auth" policy on password login: this is an
/// unauthenticated endpoint that ultimately mints tokens, exactly the
/// kind of endpoint a credential-stuffing-adjacent attacker would
/// target (in this case, forging/guessing `code`/`state` pairs), even
/// though the underlying provider exchange makes that specific attack
/// impractical — belt and suspenders.
/// </summary>
[ApiController]
[Route("api/v1/auth/oauth")]
public class OAuthController : ControllerBase
{
    private readonly OAuthLoginService _oauthService;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public OAuthController(OAuthLoginService oauthService, AppDbContext db, ITenantContext tenantContext)
    {
        _oauthService = oauthService;
        _db = db;
        _tenantContext = tenantContext;
    }

    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("Authenticated route reached without a NameIdentifier claim."));

    private async Task<bool> TryResolveTenantAsync(string? subdomain, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not null)
            return true; // already resolved via Host header / X-Tenant-ID — see class doc comment

        if (string.IsNullOrWhiteSpace(subdomain))
            return false;

        var tenant = await _db.Tenants.AsNoTracking()
            .Where(t => t.Subdomain == subdomain && t.Status == "active")
            .Select(t => new { t.Id, t.Subdomain })
            .FirstOrDefaultAsync(ct);

        if (tenant is null)
            return false;

        ((TenantContext)_tenantContext).Set(tenant.Id, tenant.Subdomain);
        return true;
    }

    /// <summary>Step 1: get the URL to redirect the browser to for provider (google|apple).</summary>
    [HttpPost("{provider}/authorize-url")]
    [AllowAnonymous]
    [EnableRateLimiting("oauth")]
    public async Task<IActionResult> AuthorizeUrl(string provider, [FromBody] OAuthAuthorizeUrlDto dto, CancellationToken ct)
    {
        if (!await TryResolveTenantAsync(dto.Subdomain, ct))
            return BadRequest(new { error = "Invalid or missing tenant subdomain." });

        var result = await _oauthService.BuildAuthorizeUrlAsync(provider, dto.RedirectUri, purpose: "Login", linkingUserId: null, ct);
        return result.Success ? Ok(new { url = result.Url, state = result.State }) : BadRequest(new { error = result.Error });
    }

    /// <summary>Step 2: exchange the provider's callback code for tokens (creating an account on first login).</summary>
    [HttpPost("{provider}/callback")]
    [AllowAnonymous]
    [EnableRateLimiting("oauth")]
    public async Task<IActionResult> Callback(string provider, [FromBody] OAuthCallbackDto dto, CancellationToken ct)
    {
        if (!await TryResolveTenantAsync(dto.Subdomain, ct))
            return BadRequest(new { error = "Invalid or missing tenant subdomain." });

        var deviceInfo = Request.Headers.UserAgent.ToString();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

        var result = await _oauthService.HandleLoginCallbackAsync(provider, dto.Code, dto.State, deviceInfo, ip, ct);
        if (!result.Success)
            return Unauthorized(new { error = result.Error });

        if (result.MfaRequired)
            return Ok(new { mfaRequired = true, mfaChallengeToken = result.MfaChallengeToken });

        return Ok(new { token = result.Token, expiresAt = result.ExpiresAt, refreshToken = result.RefreshToken });
    }

    /// <summary>Get an authorize URL for LINKING a provider to the currently-authenticated account.</summary>
    [HttpPost("{provider}/link/authorize-url")]
    [Authorize]
    public async Task<IActionResult> LinkAuthorizeUrl(string provider, [FromBody] OAuthAuthorizeUrlDto dto, CancellationToken ct)
    {
        var result = await _oauthService.BuildAuthorizeUrlAsync(provider, dto.RedirectUri, purpose: "Link", linkingUserId: CurrentUserId, ct);
        return result.Success ? Ok(new { url = result.Url, state = result.State }) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{provider}/link/callback")]
    [Authorize]
    public async Task<IActionResult> LinkCallback(string provider, [FromBody] OAuthCallbackDto dto, CancellationToken ct)
    {
        var (success, error) = await _oauthService.HandleLinkCallbackAsync(CurrentUserId, provider, dto.Code, dto.State, ct);
        return success ? Ok() : Conflict(new { error });
    }

    [HttpGet("accounts")]
    [Authorize]
    public async Task<IActionResult> ListLinkedAccounts(CancellationToken ct) =>
        Ok(await _oauthService.ListLinkedAccountsAsync(CurrentUserId, ct));

    [HttpDelete("accounts/{id:guid}")]
    [Authorize]
    public async Task<IActionResult> Unlink(Guid id, CancellationToken ct)
    {
        var unlinked = await _oauthService.UnlinkAsync(CurrentUserId, id, ct);
        return unlinked ? Ok() : NotFound();
    }
}
