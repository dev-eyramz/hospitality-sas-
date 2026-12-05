using System.Security.Claims;
using System.ComponentModel.DataAnnotations;
using HospitalitySaaS.Application.Auth;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public record InviteUserDto([param: Required, EmailAddress, StringLength(254)] string Email, Guid? StaffMemberId);
public record CreateManualUserDto(
    [param: Required, EmailAddress, StringLength(254)] string Email,
    [param: Required, StringLength(128, MinimumLength = 12)] string Password,
    Guid StaffMemberId,
    IReadOnlyCollection<string>? JobRoles);
public record LoginDto(string Email, string Password, string? Subdomain);
public record RefreshDto(string RefreshToken);
public record LogoutDto(string RefreshToken);
public record ChangePasswordDto(string CurrentPassword, string NewPassword);
public record ForgotPasswordDto(string Email, string? Subdomain);
public record ResetPasswordDto(
    [param: Required, StringLength(200, MinimumLength = 32)] string Token,
    [param: Required, StringLength(128, MinimumLength = 12)] string NewPassword,
    string? Subdomain);
public record VerifyEmailDto(string Token, string? Subdomain);
public record ChangeRoleDto(string NewRole);
public record UpdateUserAccountDto(string? Email, string? Role);
public record UpdateUserJobRolesDto(IReadOnlyCollection<string> JobRoles);
public record LinkUserStaffMemberDto(Guid? StaffMemberId);

/// <summary>
/// [EnableRateLimiting("auth")] on every unauthenticated action below
/// (register, login, refresh, forgot-password, reset-password) — see
/// Program.cs's "auth" rate limiter policy. These are exactly the
/// endpoints a credential-stuffing or enumeration attack would hit;
/// authenticated actions (change-password, logout, sessions) aren't
/// limited the same way since a valid session is already required.
/// </summary>
[ApiController]
[Route("api/v1/auth")]
public class AuthController : ControllerBase
{
    private static readonly HashSet<string> ProfilePhotoContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/png",
        "image/webp",
        "image/gif"
    };

    private readonly AuthService _authService;
    private readonly AppDbContext _db;
    private readonly FileUploadService _fileUploadService;
    private readonly TenantStorageQuotaService _storageQuota;
    private readonly ITenantContext _tenantContext;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;

    public AuthController(
        AuthService authService,
        AppDbContext db,
        FileUploadService fileUploadService,
        TenantStorageQuotaService storageQuota,
        ITenantContext tenantContext,
        TenantSessionCommandInterceptor sessionInterceptor)
    {
        _authService = authService;
        _db = db;
        _fileUploadService = fileUploadService;
        _storageQuota = storageQuota;
        _tenantContext = tenantContext;
        _sessionInterceptor = sessionInterceptor;
    }

    /// <summary>
    /// Resolves the tenant from the subdomain provided in the request body
    /// and sets ITenantContext so downstream services (AuthService) can use it.
    /// Returns true if resolved successfully, false if not (response already written).
    /// </summary>
    private async Task<bool> TryResolveTenantAsync(string? subdomain, CancellationToken ct)
    {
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

    /// <summary>Anonymous account creation is disabled; owners may delegate staff invitations through tenant permissions.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public IActionResult Register()
    {
        return StatusCode(StatusCodes.Status403Forbidden, new
        {
            error = "Self-service registration is disabled. Ask your tenant owner for an invitation."
        });
    }

    [HttpPost("users")]
    [Authorize]
    public async Task<IActionResult> InviteUser([FromBody] InviteUserDto dto, CancellationToken ct)
    {
        var result = await _authService.InviteUserAsync(
            new InviteUserRequest(dto.Email, dto.StaffMemberId), ct);
        return result.Success
            ? StatusCode(StatusCodes.Status201Created, new { id = result.UserId, invitationSent = true })
            : Conflict(new { error = result.Error });
    }

    [HttpPost("users/manual")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> CreateManualUser([FromBody] CreateManualUserDto dto, CancellationToken ct)
    {
        if (dto.StaffMemberId == Guid.Empty)
            return BadRequest(new { error = "A staff member is required." });

        var result = await _authService.CreateManualUserForStaffAsync(
            new CreateManualUserRequest(dto.Email, dto.Password, dto.StaffMemberId, dto.JobRoles), ct);
        if (!result.Success)
            return result.Conflict
                ? Conflict(new { error = result.Error })
                : BadRequest(new { error = result.Error });

        return StatusCode(StatusCodes.Status201Created, new { id = result.UserId });
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login([FromBody] LoginDto dto, CancellationToken ct)
    {
        if (!await TryResolveTenantAsync(dto.Subdomain, ct))
            return BadRequest(new { error = "Invalid or missing tenant subdomain." });

        var deviceInfo = Request.Headers.UserAgent.ToString();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

        var result = await _authService.LoginAsync(new LoginRequest(dto.Email, dto.Password, deviceInfo, ip), ct);

        if (!result.Success)
            return Unauthorized(new { error = result.Error });

        // MFA/2FA gate — see AuthService.LoginAsync's doc comment.
        // Password was correct but the login isn't complete; the
        // client must call POST /auth/mfa/verify-login next.
        if (result.MfaRequired)
            return Ok(new { mfaRequired = true, mfaChallengeToken = result.MfaChallengeToken });

        return Ok(new { token = result.Token, expiresAt = result.ExpiresAt, refreshToken = result.RefreshToken });
    }

    /// <summary>
    /// Exchanges a still-valid refresh token for a new access token AND
    /// a new refresh token — the client must discard the old refresh
    /// token and store the new one; presenting the old one again after
    /// this call succeeds is treated as token theft (see
    /// AuthService.RefreshAsync's doc comment) and revokes every
    /// session the user has.
    /// </summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Refresh([FromBody] RefreshDto dto, CancellationToken ct)
    {
        var deviceInfo = Request.Headers.UserAgent.ToString();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

        var result = await _authService.RefreshAsync(dto.RefreshToken, deviceInfo, ip, ct);
        if (!result.Success)
            return Unauthorized(new { error = result.Error });

        return Ok(new { token = result.Token, expiresAt = result.ExpiresAt, refreshToken = result.RefreshToken });
    }

    /// <summary>
    /// Authorized by possession of the refresh token itself, not by a
    /// still-valid access token — see AuthService.LogoutAsync's doc
    /// comment. Always returns 200, whether or not the token was
    /// found/already revoked.
    /// </summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout([FromBody] LogoutDto dto, CancellationToken ct)
    {
        await _authService.LogoutAsync(dto.RefreshToken, ct);
        return Ok();
    }

    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordDto dto, CancellationToken ct)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out var userId))
            return Unauthorized();

        var result = await _authService.ChangePasswordAsync(userId, dto.CurrentPassword, dto.NewPassword, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    /// <summary>
    /// Always 200 regardless of whether the email matched an account —
    /// see AuthService.ForgotPasswordAsync's doc comment on why. Rate
    /// limited on top of that same-response-either-way protection,
    /// since a fast enough attacker could otherwise still infer
    /// something from response timing across many attempts.
    /// </summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto, CancellationToken ct)
    {
        if (!await TryResolveTenantAsync(dto.Subdomain, ct))
            return BadRequest(new { error = "Invalid or missing tenant subdomain." });

        await _authService.ForgotPasswordAsync(dto.Email, ct);
        return Ok();
    }

    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto, CancellationToken ct)
    {
        if (!await TryResolveTenantAsync(dto.Subdomain, ct))
            return BadRequest(new { error = "Invalid or missing tenant subdomain." });

        var result = await _authService.ResetPasswordAsync(dto.Token, dto.NewPassword, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> VerifyEmail([FromBody] VerifyEmailDto dto, CancellationToken ct)
    {
        if (!await TryResolveTenantAsync(dto.Subdomain, ct))
            return BadRequest(new { error = "Invalid or missing tenant subdomain." });

        var result = await _authService.VerifyEmailAsync(dto.Token, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    /// <summary>
    /// Always 200 regardless of whether the email matched an
    /// unverified account — same anti-enumeration posture as
    /// ForgotPassword above.
    /// </summary>
    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResendVerification([FromBody] ForgotPasswordDto dto, CancellationToken ct)
    {
        if (!await TryResolveTenantAsync(dto.Subdomain, ct))
            return BadRequest(new { error = "Invalid or missing tenant subdomain." });

        await _authService.ResendVerificationAsync(dto.Email, ct);
        return Ok();
    }

    /// <summary>
    /// "Sessions" = active refresh tokens — see
    /// AuthService.ListSessionsAsync's doc comment. Reads the caller's
    /// OWN current refresh token from the request body (optional) only
    /// to flag which row in the response is "this session"; it isn't
    /// required and nothing breaks if it's omitted, the caller just
    /// won't get the IsCurrent flag.
    /// </summary>
    [HttpGet("sessions")]
    [Authorize]
    public async Task<IActionResult> ListSessions([FromQuery] string? currentRefreshToken, CancellationToken ct)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out var userId))
            return Unauthorized();

        var sessions = await _authService.ListSessionsAsync(userId, currentRefreshToken, ct);
        return Ok(sessions);
    }

    [HttpDelete("sessions/{id:guid}")]
    [Authorize]
    public async Task<IActionResult> RevokeSession(Guid id, CancellationToken ct)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out var userId))
            return Unauthorized();

        var revoked = await _authService.RevokeSessionAsync(userId, id, ct);
        return revoked ? Ok() : NotFound();
    }

    /// <summary>
    /// The only way a user's role changes. Restricted to Owner —
    /// nobody, including a Manager, can grant themselves or anyone
    /// else Owner or Manager. AuthContextMiddleware has already
    /// confirmed this caller's token belongs to this tenant before
    /// this action runs.
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out var userId))
            return Unauthorized();

        var user = await _db.Set<UserAccount>().AsNoTracking()
            .Include(u => u.JobRoleAssignments)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return NotFound();

        return Ok(new
        {
            user.Id,
            user.Email,
            Role = user.Role.ToString(),
            user.IsActive,
            user.IsEmailVerified,
            user.StaffMemberId,
            ProfilePhotoUrl = user.ProfilePhotoUrl,
            user.LastLoginAt,
            user.CreatedAt,
            JobRoles = user.JobRoleAssignments.Select(role => role.JobRole).OrderBy(role => role).ToArray()
        });
    }

    [HttpPost("me/photo")]
    [Authorize]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadMyProfilePhoto([FromForm] IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "No file was uploaded." });
        if (!ProfilePhotoContentTypes.Contains(file.ContentType))
            return BadRequest(new { error = "Profile photos must be JPEG, PNG, WebP, or GIF images." });

        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out var userId))
            return Unauthorized();

        var user = await _db.Set<UserAccount>().FirstOrDefaultAsync(account => account.Id == userId, ct);
        if (user is null)
            return NotFound();

        await using var stream = file.OpenReadStream();
        var result = await _fileUploadService.UploadAsync(
            userId, file.FileName, file.ContentType, file.Length, stream, ct);
        if (!result.Success)
            return result.QuotaExceeded
                ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.Error })
                : BadRequest(new { error = result.Error });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(user.TenantId, ct);
        user.ProfilePhotoUrl = result.Url;
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Ok(new { profilePhotoUrl = user.ProfilePhotoUrl });
    }

    [HttpPost("users/{id:guid}/role")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> ChangeRole(Guid id, [FromBody] ChangeRoleDto dto, CancellationToken ct)
    {
        if (!Enum.TryParse<UserRole>(dto.NewRole, false, out var newRole) || !Enum.IsDefined(newRole))
            return BadRequest(new { error = "The requested account role is invalid." });
        var result = await _authService.ChangeRoleAsync(id, newRole, ct);
        return result.Success ? Ok() : NotFound(new { error = result.Error });
    }

    [HttpGet("users")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListUsers(CancellationToken ct)
    {
        var users = await TenantUserAccounts.AsNoTracking()
            .Include(user => user.JobRoleAssignments)
            .OrderByDescending(u => u.CreatedAt)
            .ToListAsync(ct);

        return Ok(users.Select(u => new
            {
                u.Id, u.Email, Role = u.Role.ToString(), u.IsActive,
                u.StaffMemberId, ProfilePhotoUrl = u.ProfilePhotoUrl, u.LastLoginAt, u.CreatedAt,
                JobRoles = u.JobRoleAssignments.Select(role => role.JobRole).OrderBy(role => role).ToArray()
            }));
    }

    [HttpGet("users/{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> GetUser(Guid id, CancellationToken ct)
    {
        var user = await TenantUserAccounts.AsNoTracking()
            .Include(account => account.JobRoleAssignments)
            .FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
            return NotFound();

        return Ok(new
        {
            user.Id, user.Email, Role = user.Role.ToString(), user.IsActive,
            user.StaffMemberId, ProfilePhotoUrl = user.ProfilePhotoUrl, user.LastLoginAt, user.CreatedAt,
            JobRoles = user.JobRoleAssignments.Select(role => role.JobRole).OrderBy(role => role).ToArray()
        });
    }

    [HttpPut("users/{id:guid}")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> UpdateUser(Guid id, [FromBody] UpdateUserAccountDto dto, CancellationToken ct)
    {
        var user = await TenantUserAccounts.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
            return NotFound();

        if (dto.Email is not null)
        {
            var email = dto.Email.Trim();
            if (await _db.PlatformAdmins.AsNoTracking()
                    .AnyAsync(admin => admin.Email.ToLower() == email.ToLower(), ct))
                return Conflict(new { error = "Platform-admin accounts cannot be assigned as tenant users." });
            user.Email = email;
        }
        if (dto.Role is not null)
        {
            if (!Enum.TryParse<UserRole>(dto.Role, false, out var role) || !Enum.IsDefined(role))
                return BadRequest(new { error = "The requested account role is invalid." });
            user.Role = role;
            if (user.Role == UserRole.Staff &&
                !await _db.Set<UserAccountJobRole>().AnyAsync(role => role.UserAccountId == id, ct))
            {
                _db.Set<UserAccountJobRole>().Add(new UserAccountJobRole
                {
                    Id = Guid.NewGuid(),
                    TenantId = user.TenantId,
                    UserAccountId = user.Id,
                    JobRole = TenantJobRole.GeneralStaff.ToString()
                });
            }
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await SaveChangesWithTenantSessionAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok();
    }

    [HttpPut("users/{id:guid}/staff-member")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> LinkStaffMember(
        Guid id, [FromBody] LinkUserStaffMemberDto dto, CancellationToken ct)
    {
        var user = await TenantUserAccounts.FirstOrDefaultAsync(account => account.Id == id, ct);
        if (user is null)
            return NotFound();

        if (dto.StaffMemberId is Guid staffMemberId)
        {
            var staffExists = await _db.StaffMembers.AnyAsync(
                staff => staff.TenantId == user.TenantId && staff.Id == staffMemberId, ct);
            if (!staffExists)
                return BadRequest(new { error = "The selected staff profile does not belong to this tenant." });

            var alreadyLinked = await TenantUserAccounts.AnyAsync(
                account => account.Id != user.Id && account.StaffMemberId == staffMemberId, ct);
            if (alreadyLinked)
                return Conflict(new { error = "That staff profile is already linked to another user account." });
        }

        user.StaffMemberId = dto.StaffMemberId;
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await SaveChangesWithTenantSessionAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok();
    }

    [HttpPut("users/{id:guid}/job-roles")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> UpdateJobRoles(Guid id, [FromBody] UpdateUserJobRolesDto dto, CancellationToken ct)
    {
        var user = await TenantUserAccounts.FirstOrDefaultAsync(account => account.Id == id, ct);
        if (user is null)
            return NotFound();
        if (dto.JobRoles is null)
            return BadRequest(new { error = "Provide a job-role list." });

        var requestedJobRoles = dto.JobRoles
            .Where(role => !string.IsNullOrWhiteSpace(role))
            .Select(role => role.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var customRoleKeys = requestedJobRoles.Where(role =>
            !Enum.TryParse<TenantJobRole>(role, false, out var builtIn) || !Enum.IsDefined(builtIn)).ToArray();
        if (customRoleKeys.Length > 0)
        {
            var customRoleKeyList = customRoleKeys.ToList();
            var validCustomRoleKeys = await _db.TenantCustomJobRoles
                .Where(role => role.TenantId == user.TenantId && customRoleKeyList.Contains(role.RoleKey))
                .Select(role => role.RoleKey)
                .ToListAsync(ct);
            if (validCustomRoleKeys.Count != customRoleKeys.Length)
                return BadRequest(new { error = "One or more job roles are invalid." });
        }

        var jobRoles = requestedJobRoles;
        if (user.Role == UserRole.Staff && jobRoles.Length == 0)
            return BadRequest(new { error = "Staff accounts must have at least one assigned job role." });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _db.Set<UserAccountJobRole>()
            .Where(role => role.UserAccountId == id)
            .ExecuteDeleteAsync(ct);
        foreach (var jobRole in jobRoles)
        {
            _db.Set<UserAccountJobRole>().Add(new UserAccountJobRole
            {
                Id = Guid.NewGuid(),
                TenantId = user.TenantId,
                UserAccountId = user.Id,
                JobRole = jobRole
            });
        }
        await SaveChangesWithTenantSessionAsync(ct);
        await transaction.CommitAsync(ct);

        return Ok(new { jobRoles = jobRoles.OrderBy(role => role, StringComparer.Ordinal).ToArray() });
    }

    private async Task SaveChangesWithTenantSessionAsync(CancellationToken ct)
    {
        if (_db.ChangeTracker.HasChanges())
        {
            await _sessionInterceptor.SetLocalSessionVariablesAsync(_db.Database.GetDbConnection(), ct);
            _sessionInterceptor.SkipPrependForNextCommand();
        }
        await _db.SaveChangesAsync(ct);
    }

    private IQueryable<UserAccount> TenantUserAccounts =>
        _db.Set<UserAccount>().Where(account =>
            !_db.PlatformAdmins.Any(admin => admin.Email.ToLower() == account.Email.ToLower()));

    [HttpDelete("users/{id:guid}")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> DeactivateUser(Guid id, CancellationToken ct)
    {
        var user = await TenantUserAccounts.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
            return NotFound();

        user.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }
}
