using HospitalitySaaS.Application.PlatformAdmin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

public record BootstrapPlatformAdminDto(string Email, string Password);
public record PlatformAdminLoginDto(string Email, string Password);

/// <summary>
/// Routed under api/v1/platform-admin/..., which
/// TenantResolutionMiddleware treats as tenant-exempt (see its
/// IsTenantExemptPath) — these requests never carry a subdomain and
/// never resolve a tenant. Unauthenticated by necessity, same as
/// AuthController's register/login — see PlatformAdminAuthService's
/// doc comment for how privilege escalation is guarded here.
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
    public async Task<IActionResult> Bootstrap([FromBody] BootstrapPlatformAdminDto dto, CancellationToken ct)
    {
        var result = await _authService.BootstrapAsync(new BootstrapRequest(dto.Email, dto.Password), ct);
        return result.Success ? Ok(new { id = result.AdminId }) : Conflict(new { error = result.Error });
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] PlatformAdminLoginDto dto, CancellationToken ct)
    {
        var result = await _authService.LoginAsync(new PlatformAdminLoginRequest(dto.Email, dto.Password), ct);
        return result.Success ? Ok(new { token = result.Token, expiresAt = result.ExpiresAt }) : Unauthorized(new { error = result.Error });
    }
}
