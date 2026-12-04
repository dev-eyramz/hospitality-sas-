using System.ComponentModel.DataAnnotations;
using HospitalitySaaS.Application.Storefront;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HospitalitySaaS.Api.Controllers;

public record StorefrontForgotPasswordDto([property: Required, EmailAddress, StringLength(254)] string Email);
public record StorefrontResetPasswordDto(
    [property: Required, StringLength(200, MinimumLength = 16)] string Token,
    [property: Required, StringLength(200, MinimumLength = 8)] string NewPassword);
public record StorefrontVerifyEmailDto([property: Required, StringLength(200, MinimumLength = 16)] string Token);

/// <summary>
/// Anonymous account-recovery endpoints for the tenant storefront. Tenant
/// comes from the tenant subdomain or explicit tenant query on a shared
/// host (same rule as every /api/v1/storefront route). The "forgot" and
/// "resend" endpoints deliberately return the same 200 for unknown and
/// known emails.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/v1/storefront/account")]
public class StorefrontRecoveryController : ControllerBase
{
    private readonly CustomerRecoveryService _service;
    public StorefrontRecoveryController(CustomerRecoveryService service) { _service = service; }

    private const string Generic = "If an account exists for that email, we've sent a message to it.";

    [HttpPost("forgot-password")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Forgot(StorefrontForgotPasswordDto dto, CancellationToken ct)
    {
        await _service.RequestPasswordResetAsync(dto.Email, ct);
        return Ok(new { message = Generic });
    }

    [HttpPost("reset-password")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Reset(StorefrontResetPasswordDto dto, CancellationToken ct)
    {
        var r = await _service.ResetPasswordAsync(dto.Token, dto.NewPassword, ct);
        return r.Success ? Ok() : BadRequest(new { error = r.Error });
    }

    [HttpPost("resend-verification")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Resend(StorefrontForgotPasswordDto dto, CancellationToken ct)
    {
        await _service.ResendVerificationAsync(dto.Email, ct);
        return Ok(new { message = Generic });
    }

    [HttpPost("verify-email")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Verify(StorefrontVerifyEmailDto dto, CancellationToken ct)
    {
        var r = await _service.VerifyEmailAsync(dto.Token, ct);
        return r.Success ? Ok() : BadRequest(new { error = r.Error });
    }
}
