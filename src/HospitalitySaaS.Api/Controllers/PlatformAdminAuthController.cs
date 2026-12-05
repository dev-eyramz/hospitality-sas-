using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Api.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HospitalitySaaS.Api.Controllers;

public record BootstrapPlatformAdminDto(
    string Email,
    string Password,
    [param: Required, StringLength(256, MinimumLength = 32)] string BootstrapToken);
public record PlatformAdminLoginDto(string Email, string Password);

/// <summary>
/// Routed under api/v1/platform-admin/..., which
/// TenantResolutionMiddleware treats as tenant-exempt (see its
/// IsTenantExemptPath) — these requests never carry a subdomain and
/// never resolve a tenant. Bootstrap requires a one-time operator
/// secret configured outside source control; see PlatformAdminAuthService.
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/auth")]
public class PlatformAdminAuthController : ControllerBase
{
    private readonly PlatformAdminAuthService _authService;

    public PlatformAdminAuthController(PlatformAdminAuthService authService)
    {
        _authService = authService;
    }

    [HttpPost("bootstrap")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Bootstrap([FromBody] BootstrapPlatformAdminDto dto, CancellationToken ct)
    {
        var result = await _authService.BootstrapAsync(
            new BootstrapRequest(dto.Email, dto.Password, dto.BootstrapToken), ct);
        return result.Success ? Ok(new { id = result.AdminId }) : Conflict(new { error = result.Error });
    }

    [HttpGet("csrf")]
    [AllowAnonymous]
    public IActionResult Csrf()
    {
        Response.Headers["Cache-Control"] = "no-store";
        if (!Request.Cookies.ContainsKey(PlatformAdminSessionDefaults.CsrfCookieName))
        {
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');
            Response.Cookies.Append(
                PlatformAdminSessionDefaults.CsrfCookieName,
                token,
                new CookieOptions
                {
                    HttpOnly = false,
                    Secure = true,
                    SameSite = SameSiteMode.Strict,
                    Path = PlatformAdminSessionDefaults.CsrfCookiePath,
                    IsEssential = true
                });
        }

        return NoContent();
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login([FromBody] PlatformAdminLoginDto dto, CancellationToken ct)
    {
        var result = await _authService.LoginAsync(new PlatformAdminLoginRequest(dto.Email, dto.Password), ct);
        if (!result.Success || result.Session is null || result.SessionToken is null)
            return Unauthorized(new { error = result.Error });

        SetSessionCookie(result.SessionToken, result.Session.ExpiresAt);
        Response.Headers["Cache-Control"] = "no-store";
        return Ok(ToSessionResponse(result.Session));
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var rawSessionToken = Request.Cookies[PlatformAdminSessionDefaults.SessionCookieName];
        await _authService.LogoutAsync(rawSessionToken ?? string.Empty, ct);
        ClearSessionCookie();
        return Ok();
    }

    [HttpGet("session")]
    [AllowAnonymous]
    public IActionResult Session()
    {
        Response.Headers["Cache-Control"] = "no-store";
        if (User.Identity?.IsAuthenticated != true)
            return Ok(new { admin = (object?)null, expiresAt = (DateTimeOffset?)null });

        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var email = User.FindFirstValue(ClaimTypes.Email);
        var role = User.FindFirstValue("platform_admin_role");
        var expiresAtValue = User.FindFirstValue(PlatformAdminSessionDefaults.SessionExpiresAtClaim);
        if (!Guid.TryParse(id, out var adminId)
            || string.IsNullOrWhiteSpace(email)
            || string.IsNullOrWhiteSpace(role)
            || !long.TryParse(expiresAtValue, out var expiresAtSeconds))
            return Unauthorized();

        var session = new PlatformAdminSessionInfo(
            adminId,
            email,
            role,
            DateTimeOffset.FromUnixTimeSeconds(expiresAtSeconds));
        return Ok(ToSessionResponse(session));
    }

    private void SetSessionCookie(string sessionToken, DateTimeOffset expiresAt)
    {
        Response.Cookies.Append(
            PlatformAdminSessionDefaults.SessionCookieName,
            sessionToken,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Path = PlatformAdminSessionDefaults.SessionCookiePath,
                Expires = expiresAt,
                IsEssential = true
            });
    }

    private void ClearSessionCookie()
    {
        Response.Cookies.Delete(
            PlatformAdminSessionDefaults.SessionCookieName,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Path = PlatformAdminSessionDefaults.SessionCookiePath
            });
    }

    private static object ToSessionResponse(PlatformAdminSessionInfo session) => new
    {
        admin = new
        {
            id = session.AdminId,
            email = session.Email,
            role = session.Role,
            tokenType = "platform_admin"
        },
        expiresAt = session.ExpiresAt
    };
}
