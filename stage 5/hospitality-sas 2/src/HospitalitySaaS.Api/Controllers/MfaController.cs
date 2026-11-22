using System.Security.Claims;
using HospitalitySaaS.Application.Auth;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record MfaConfirmDto(string Code);
public record MfaDisableDto(string CurrentPassword);
public record VerifyMfaLoginDto(string ChallengeToken, string Code, string? Subdomain);

/// <summary>
/// MFA/2FA — TOTP enrollment/verification, backup codes, and the
/// second step of an MFA-gated login. See MfaService's doc comment for
/// the pluggable-policy design (tenant_integration_configs,
/// integration_type='Mfa'). The verify-login action is
/// [EnableRateLimiting("mfa")] — a tighter policy than the general
/// "auth" one — specifically because a 6-digit TOTP code has a much
/// smaller keyspace than a password and is the realistic brute-force
/// target here; see Program.cs.
/// </summary>
[ApiController]
[Route("api/v1/auth/mfa")]
public class MfaController : ControllerBase
{
    private readonly MfaService _mfaService;
    private readonly AuthService _authService;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public MfaController(MfaService mfaService, AuthService authService, AppDbContext db, ITenantContext tenantContext)
    {
        _mfaService = mfaService;
        _authService = authService;
        _db = db;
        _tenantContext = tenantContext;
    }

    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("Authenticated route reached without a NameIdentifier claim."));

    [HttpGet("status")]
    [Authorize]
    public async Task<IActionResult> Status(CancellationToken ct) =>
        Ok(await _mfaService.GetStatusAsync(CurrentUserId, ct));

    [HttpGet("policy")]
    [Authorize]
    public async Task<IActionResult> Policy(CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest(new { error = "No tenant resolved for this request." });

        return Ok(await _mfaService.GetPolicyAsync(_tenantContext.TenantId.Value, ct));
    }

    /// <summary>
    /// Step 1 of enrollment — returns the Base32 secret and an
    /// otpauth:// provisioning URI for the caller's authenticator app.
    /// The credential is stored unverified; nothing here changes the
    /// caller's login behavior until Confirm succeeds below.
    /// </summary>
    [HttpPost("enroll/totp")]
    [Authorize]
    public async Task<IActionResult> EnrollTotp(CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest(new { error = "No tenant resolved for this request." });

        var user = await _db.Set<UserAccount>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == CurrentUserId, ct);
        if (user is null)
            return NotFound();

        var result = await _mfaService.EnrollTotpAsync(CurrentUserId, _tenantContext.TenantId.Value, user.Email, ct);
        return result.Success
            ? Ok(new { secret = result.Secret, provisioningUri = result.ProvisioningUri })
            : Conflict(new { error = result.Error });
    }

    /// <summary>
    /// Step 2 — proves the enrollment with a live code. On success,
    /// returns the 10 one-time backup codes exactly once; the client
    /// MUST show these to the user immediately (e.g. "download/print
    /// these codes") since they can never be retrieved again, only
    /// regenerated (which invalidates the old batch).
    /// </summary>
    [HttpPost("enroll/totp/confirm")]
    [Authorize]
    [EnableRateLimiting("mfa")]
    public async Task<IActionResult> ConfirmTotp([FromBody] MfaConfirmDto dto, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest(new { error = "No tenant resolved for this request." });

        var result = await _mfaService.ConfirmTotpEnrollmentAsync(CurrentUserId, _tenantContext.TenantId.Value, dto.Code, ct);
        return result.Success
            ? Ok(new { backupCodes = result.BackupCodes })
            : BadRequest(new { error = result.Error });
    }

    /// <summary>Requires the current password — see MfaService.DisableMfaAsync's doc comment.</summary>
    [HttpPost("disable")]
    [Authorize]
    public async Task<IActionResult> Disable([FromBody] MfaDisableDto dto, CancellationToken ct)
    {
        var user = await _db.Set<UserAccount>().FirstOrDefaultAsync(u => u.Id == CurrentUserId, ct);
        if (user is null)
            return NotFound();

        if (!BCrypt.Net.BCrypt.Verify(dto.CurrentPassword, user.PasswordHash))
            return Conflict(new { error = "Current password is incorrect." });

        var disabled = await _mfaService.DisableMfaAsync(CurrentUserId, ct);
        return disabled ? Ok() : NotFound(new { error = "MFA is not currently enabled." });
    }

    [HttpPost("backup-codes/regenerate")]
    [Authorize]
    public async Task<IActionResult> RegenerateBackupCodes(CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest(new { error = "No tenant resolved for this request." });

        var codes = await _mfaService.RegenerateBackupCodesAsync(CurrentUserId, _tenantContext.TenantId.Value, ct);
        return codes is null
            ? Conflict(new { error = "Enroll an MFA method before generating backup codes." })
            : Ok(new { backupCodes = codes });
    }

    /// <summary>
    /// Step 2 of an MFA-gated LOGIN (distinct from Confirm above,
    /// which completes enrollment) — unauthenticated by necessity, the
    /// same way /auth/login is; authorized instead by possession of the
    /// short-lived challenge token issued by AuthService.LoginAsync.
    /// </summary>
    [HttpPost("verify-login")]
    [AllowAnonymous]
    [EnableRateLimiting("mfa")]
    public async Task<IActionResult> VerifyLogin([FromBody] VerifyMfaLoginDto dto, CancellationToken ct)
    {
        var deviceInfo = Request.Headers.UserAgent.ToString();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

        var result = await _authService.VerifyMfaChallengeAsync(dto.ChallengeToken, dto.Code, deviceInfo, ip, ct);
        if (!result.Success)
            return Unauthorized(new { error = result.Error });

        return Ok(new { token = result.Token, expiresAt = result.ExpiresAt, refreshToken = result.RefreshToken });
    }
}
