using System.ComponentModel.DataAnnotations;
using HospitalitySaaS.Application.PlatformAdmin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HospitalitySaaS.Api.Controllers;

public record BootstrapPlatformAdminDto(
    string Email,
    string Password,
    [property: Required, StringLength(256, MinimumLength = 32)] string BootstrapToken);
public record PlatformAdminLoginDto(string Email, string Password);
public sealed class PlatformAdminRefreshDto
{
    [Required, StringLength(128, MinimumLength = 32)]
    public string RefreshToken { get; init; } = string.Empty;
}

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

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login([FromBody] PlatformAdminLoginDto dto, CancellationToken ct)
    {
        var result = await _authService.LoginAsync(new PlatformAdminLoginRequest(dto.Email, dto.Password), ct);
        return result.Success
            ? Ok(new { token = result.Token, expiresAt = result.ExpiresAt, refreshToken = result.RefreshToken })
            : Unauthorized(new { error = result.Error });
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Refresh([FromBody] PlatformAdminRefreshDto dto, CancellationToken ct)
    {
        var result = await _authService.RefreshAsync(dto.RefreshToken, ct);
        return result.Success
            ? Ok(new { token = result.Token, expiresAt = result.ExpiresAt, refreshToken = result.RefreshToken })
            : Unauthorized(new { error = result.Error });
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout([FromBody] PlatformAdminRefreshDto dto, CancellationToken ct)
    {
        await _authService.LogoutAsync(dto.RefreshToken, ct);
        return Ok();
    }
}
