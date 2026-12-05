using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Notifications;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace HospitalitySaaS.Application.Auth;

public record InviteUserRequest(string Email, Guid? StaffMemberId = null);
public record InviteUserResult(bool Success, string? Error, Guid? UserId);
public record CreateManualUserRequest(
    string Email, string Password, Guid StaffMemberId, IReadOnlyCollection<string>? JobRoles);
public record CreateManualUserResult(bool Success, string? Error, Guid? UserId, bool Conflict = false);

public record LoginRequest(string Email, string Password, string? DeviceInfo, string? IpAddress);
/// <summary>
/// MfaRequired/MfaChallengeToken added for the MFA/2FA flow (see
/// MfaService and AuthService.VerifyMfaChallengeAsync below) —
/// declared as trailing OPTIONAL parameters specifically so every
/// pre-existing 5-argument `new LoginResult(...)` call site in this
/// file keeps compiling unchanged; only the MFA-aware call sites pass
/// them. When MfaRequired is true, Token/ExpiresAt/RefreshToken are
/// deliberately null — password was correct but the login is NOT yet
/// complete; callers must POST the MfaChallengeToken + a code to
/// /auth/mfa/verify-login to actually receive tokens.
/// </summary>
public record LoginResult(bool Success, string? Error, string? Token, DateTimeOffset? ExpiresAt, string? RefreshToken, bool MfaRequired = false, string? MfaChallengeToken = null);

public record RefreshResult(bool Success, string? Error, string? Token, DateTimeOffset? ExpiresAt, string? RefreshToken);
public record ChangeRoleResult(bool Success, string? Error);
public record SimpleResult(bool Success, string? Error);
public record SessionDto(Guid Id, string? DeviceInfo, string? CreatedIp, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, bool IsCurrent);

/// <summary>
/// SIGNING KEY NOTE: reads from configuration ("Jwt:SigningKey"); set it
/// through a secret store or environment variable, never a committed
/// appsettings file. Using HMAC-SHA256 (symmetric) rather than RS256
/// (asymmetric) because there's a single API service validating its
/// own tokens right now; if this ever splits into multiple services
/// that need to validate tokens without sharing the signing secret,
/// switch to RS256 with the API holding the private key and other
/// services holding only the public key.
///
/// REFRESH TOKENS: implemented — see 042_refresh_tokens_and_password_reset.sql
/// and RefreshAsync below. Rotation-on-use: every refresh both issues
/// a new access token AND a new refresh token, revoking the one just
/// presented. A revoked token presented again is treated as evidence
/// of theft (the legitimate holder already rotated past it) and
/// revokes the user's ENTIRE refresh-token chain, not just that one
/// request — forces a full re-login everywhere, which is the correct
/// response to "someone else has a copy of this token."
/// </summary>
public class AuthService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IConfiguration _config;
    private readonly IEmailSenderFactory _emailSenderFactory;
    private readonly TenantSessionCommandInterceptor _interceptor;
    // MFA/2FA — see LoginAsync's post-password-check gate and
    // VerifyMfaChallengeAsync below. MfaService has no dependency back
    // on AuthService, so this is a safe one-directional DI edge.
    private readonly MfaService _mfaService;
    // BCrypt password hashing — see class doc comment for why bcrypt
    // over ASP.NET Identity's PasswordHasher (user-requested switch).

    public AuthService(
        AppDbContext db,
        ITenantContext tenantContext,
        IConfiguration config,
        IEmailSenderFactory emailSenderFactory,
        TenantSessionCommandInterceptor interceptor,
        MfaService mfaService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _config = config;
        _emailSenderFactory = emailSenderFactory;
        _interceptor = interceptor;
        _mfaService = mfaService;
    }

    public async Task<InviteUserResult> InviteUserAsync(InviteUserRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new InviteUserResult(false, "No tenant resolved for this request.", null);
        if (!TryGetPasswordResetUrlBase(out _))
            return new InviteUserResult(false, "Password reset URL is not configured for this deployment.", null);

        var tenantId = _tenantContext.TenantId.Value;
        var email = request.Email.Trim();
        if (string.IsNullOrWhiteSpace(email))
            return new InviteUserResult(false, "An email address is required.", null);

        if (await _db.PlatformAdmins.AsNoTracking()
                .AnyAsync(admin => admin.Email.ToLower() == email.ToLower(), ct))
            return new InviteUserResult(false, "Platform-admin accounts cannot be invited as tenant users.", null);

        if (await _db.Set<UserAccount>().AsNoTracking()
                .AnyAsync(user => user.TenantId == tenantId && user.Email.ToLower() == email.ToLower(), ct))
            return new InviteUserResult(false, "An account with this email already exists.", null);

        if (request.StaffMemberId is Guid staffMemberId)
        {
            var staffMemberExists = await _db.StaffMembers.AsNoTracking()
                .AnyAsync(staff => staff.TenantId == tenantId && staff.Id == staffMemberId, ct);
            if (!staffMemberExists)
                return new InviteUserResult(false, "The selected staff member does not exist in this tenant.", null);

            var accountExists = await _db.Set<UserAccount>().AsNoTracking()
                .AnyAsync(user => user.TenantId == tenantId && user.StaffMemberId == staffMemberId, ct);
            if (accountExists)
                return new InviteUserResult(false, "The selected staff member already has a login account.", null);
        }

        var user = new UserAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            StaffMemberId = request.StaffMemberId,
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))),
            Role = UserRole.Staff,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        user.JobRoleAssignments.Add(new UserAccountJobRole
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            JobRole = TenantJobRole.GeneralStaff.ToString()
        });

        _db.Set<UserAccount>().Add(user);
        await SaveChangesWithTenantSessionAsync(ct);
        var emailResult = await SendPasswordResetEmailAsync(
            user,
            "You've been invited to HospitalityOS",
            "Your tenant owner invited you to join HospitalityOS. Set your password using this one-time link",
            ct);
        if (!emailResult.Success)
        {
            var resetTokens = await _db.Set<PasswordResetToken>()
                .Where(token => token.UserId == user.Id)
                .ToListAsync(ct);
            _db.Set<PasswordResetToken>().RemoveRange(resetTokens);
            _db.Set<UserAccount>().Remove(user);
            await SaveChangesWithTenantSessionAsync(ct);
            return new InviteUserResult(false, "Invitation email could not be delivered. Check email configuration and try again.", null);
        }

        return new InviteUserResult(true, null, user.Id);
    }

    public async Task<CreateManualUserResult> CreateManualUserForStaffAsync(
        CreateManualUserRequest request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return new CreateManualUserResult(false, "No tenant resolved for this request.", null, true);

        if (string.IsNullOrWhiteSpace(request.Email))
            return new CreateManualUserResult(false, "An email address is required.", null);
        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 12)
            return new CreateManualUserResult(false, "The initial password must be at least 12 characters.", null);

        var jobRoles = request.JobRoles?
            .Where(role => !string.IsNullOrWhiteSpace(role))
            .Select(role => role.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        if (jobRoles.Length == 0)
            jobRoles = [TenantJobRole.GeneralStaff.ToString()];
        if (jobRoles.Contains("Manager", StringComparer.Ordinal))
            return new CreateManualUserResult(false, "Manager is assigned through the account role, not a job role.", null);

        var email = request.Email.Trim();
        if (await _db.PlatformAdmins.AsNoTracking()
                .AnyAsync(admin => admin.Email.ToLower() == email.ToLower(), ct)
            || await _db.Set<UserAccount>().AsNoTracking()
                .AnyAsync(user => user.TenantId == tenantId && user.Email.ToLower() == email.ToLower(), ct))
            return new CreateManualUserResult(false, "An account with this email already exists.", null, true);

        var staff = await _db.StaffMembers.FirstOrDefaultAsync(
            member => member.TenantId == tenantId && member.Id == request.StaffMemberId, ct);
        if (staff is null)
            return new CreateManualUserResult(false, "The selected staff member does not exist in this tenant.", null, true);
        if (await _db.Set<UserAccount>().AsNoTracking()
                .AnyAsync(user => user.TenantId == tenantId && user.StaffMemberId == staff.Id, ct))
            return new CreateManualUserResult(false, "The selected staff member already has a login account.", null, true);

        var customRoleKeys = jobRoles.Where(role =>
            !Enum.TryParse<TenantJobRole>(role, false, out var builtInRole) || !Enum.IsDefined(builtInRole)).ToArray();
        if (customRoleKeys.Length > 0
            && await _db.TenantCustomJobRoles
                .CountAsync(role => role.TenantId == tenantId && customRoleKeys.Contains(role.RoleKey), ct)
                != customRoleKeys.Length)
            return new CreateManualUserResult(false, "One or more selected job roles are no longer available.", null);

        var now = DateTimeOffset.UtcNow;
        var user = new UserAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            StaffMemberId = staff.Id,
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password),
            Role = UserRole.Staff,
            IsActive = true,
            IsEmailVerified = true,
            EmailVerifiedAt = now,
            CreatedAt = now
        };
        foreach (var jobRole in jobRoles)
        {
            user.JobRoleAssignments.Add(new UserAccountJobRole
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                UserAccountId = user.Id,
                JobRole = jobRole
            });
        }

        _db.Set<UserAccount>().Add(user);
        await SaveChangesWithTenantSessionAsync(ct);
        return new CreateManualUserResult(true, null, user.Id);
    }

    /// <summary>
    /// The ONLY path to changing a user's role — callers must already
    /// be authenticated as Owner (enforced by
    /// [Authorize(Roles = "Owner")] on the controller action, not
    /// re-checked here since this service has no HttpContext access;
    /// never call this from anywhere that hasn't already enforced
    /// that).
    /// </summary>
    public async Task<ChangeRoleResult> ChangeRoleAsync(Guid userId, UserRole newRole, CancellationToken ct)
    {
        var user = await _db.Set<UserAccount>()
            .Where(account => !_db.PlatformAdmins.Any(admin =>
                admin.Email.ToLower() == account.Email.ToLower()))
            .FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return new ChangeRoleResult(false, "User not found.");

        user.Role = newRole;
        if (newRole == UserRole.Staff &&
            !await _db.Set<UserAccountJobRole>().AnyAsync(role => role.UserAccountId == userId, ct))
        {
            _db.Set<UserAccountJobRole>().Add(new UserAccountJobRole
            {
                Id = Guid.NewGuid(),
                TenantId = user.TenantId,
                UserAccountId = user.Id,
                JobRole = TenantJobRole.GeneralStaff.ToString()
            });
        }
        await SaveChangesWithTenantSessionAsync(ct);
        return new ChangeRoleResult(true, null);
    }

    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new LoginResult(false, "No tenant resolved for this request.", null, null, null);

        var tenantId = _tenantContext.TenantId.Value;

        var user = await _db.Set<UserAccount>()
            .FirstOrDefaultAsync(u => u.TenantId == tenantId && u.Email == request.Email && u.IsActive, ct);

        // Deliberately the SAME generic error whether the email wasn't
        // found or the password was wrong — distinguishing the two
        // tells an attacker which emails have accounts on this tenant.
        const string genericError = "Invalid email or password.";

        if (user is null)
            return new LoginResult(false, genericError, null, null, null);

        if (!BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
            return new LoginResult(false, genericError, null, null, null);

        // Rehash if the work factor has been increased since this hash
        // was created — bcrypt embeds the cost in the hash string, so
        // we can detect outdated hashes and silently upgrade.
        if (BCrypt.Net.BCrypt.PasswordNeedsRehash(user.PasswordHash, 12))
        {
            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);
        }

        // --- MFA/2FA gate ---
        // Password was correct, but if this user has a verified MFA
        // credential enrolled, that alone is NOT a completed login.
        // Issue a short-lived challenge instead of tokens; the client
        // must then call VerifyMfaChallengeAsync (via
        // POST /auth/mfa/verify-login) with a live code to actually
        // receive an access/refresh token pair. LastLoginAt is
        // deliberately NOT touched here — it's only updated once a
        // login actually completes (see IssueTokensForCompletedLoginAsync),
        // so it accurately reflects the last time someone finished
        // logging in, not merely typed the right password.
        var hasMfaEnrolled = await _db.Set<UserMfaCredential>().AsNoTracking()
            .AnyAsync(c => c.UserId == user.Id && c.IsVerified, ct);

        if (hasMfaEnrolled)
        {
            var challengeToken = await CreateMfaLoginChallengeAsync(user, request.DeviceInfo, request.IpAddress, ct);
            return new LoginResult(true, null, null, null, null, MfaRequired: true, MfaChallengeToken: challengeToken);
        }

        return await IssueTokensForCompletedLoginAsync(user, request.DeviceInfo, request.IpAddress, ct);
    }

    /// <summary>
    /// Extracted from the original inline LoginAsync body so
    /// VerifyMfaChallengeAsync (the "second half" of an MFA-gated
    /// login) can issue the same token pair through the same RLS-safe
    /// path without duplicating the transaction workaround — see the
    /// comment inside for why a plain SaveChangesAsync isn't trusted
    /// here.
    /// </summary>
    private async Task<LoginResult> IssueTokensForCompletedLoginAsync(UserAccount user, string? deviceInfo, string? ipAddress, CancellationToken ct)
    {
        user.LastLoginAt = DateTimeOffset.UtcNow;

        var (token, expiresAt) = await IssueAccessTokenAsync(user, ct);
        var refreshToken = await IssueRefreshTokenAsync(user, deviceInfo, ipAddress, ct);

        // The TenantSessionCommandInterceptor prepends SET LOCAL to every
        // command, which works for single-statement queries (SELECT, single
        // UPDATE) but breaks RLS on multi-statement SaveChanges batches
        // (INSERT + UPDATE) via Npgsql's extended query protocol: PostgreSQL
        // plans all statements before executing any, so the RLS policy on
        // the UPDATE sees the GUC as unset.
        //
        // Fix: open an explicit transaction, set session variables directly
        // on the raw connection (guaranteed to execute before SaveChanges),
        // then tell the interceptor to skip its prepend for SaveChanges.
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            // Set ALL session variables the interceptor would normally set,
            // directly on the underlying connection — no interception.
            var conn = _db.Database.GetDbConnection();
            using (var cmd = conn.CreateCommand())
            {
                var sb = new System.Text.StringBuilder();
                sb.Append($"SET LOCAL app.current_tenant_id = '{_tenantContext.TenantId:D}';\n");
                // Audit GUCs — match what the interceptor sets so the audit
                // trigger on user_accounts sees the correct values.
                sb.Append($"SET LOCAL app.correlation_id = '{Guid.NewGuid():D}';\n");
                sb.Append($"SET LOCAL app.request_id = '{Guid.NewGuid():D}';\n");
                cmd.CommandText = sb.ToString();
                await cmd.ExecuteNonQueryAsync(ct);
            }

            // Prevent the interceptor from prepending its own SET LOCAL to
            // the SaveChanges batch — we've already set them above.
            _interceptor.SkipPrependForNextCommand();
            await _db.SaveChangesAsync(ct);

            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }

        return new LoginResult(true, null, token, expiresAt, refreshToken.RawToken);
    }

    /// <summary>
    /// Issues the opaque mfa_login_challenges token — see that
    /// table's doc comment in 055_mfa_and_oauth.sql for why it's its
    /// own narrowly-scoped token type. 5-minute TTL: long enough for a
    /// user to open their authenticator app, short enough that a
    /// stale/abandoned challenge isn't a lingering attack surface.
    /// </summary>
    private async Task<string> CreateMfaLoginChallengeAsync(UserAccount user, string? deviceInfo, string? ipAddress, CancellationToken ct)
    {
        var rawChallenge = GenerateUrlSafeToken();

        _db.Set<MfaLoginChallenge>().Add(new MfaLoginChallenge
        {
            Id = Guid.NewGuid(),
            TenantId = user.TenantId,
            UserId = user.Id,
            ChallengeHash = HashToken(rawChallenge),
            DeviceInfo = deviceInfo,
            CreatedIp = ipAddress,
            AttemptCount = 0,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
            CreatedAt = DateTimeOffset.UtcNow
        });
        await SaveChangesWithTenantSessionAsync(ct);

        return rawChallenge;
    }

    /// <summary>
    /// The "second half" of an MFA-gated login. Accepts either a live
    /// TOTP code or a one-time backup code (see
    /// MfaService.VerifyUserCodeAsync) — the caller doesn't need to
    /// specify which, both are checked. Rate-limited at the API layer
    /// via the "mfa" named policy (see Program.cs) AND throttled here
    /// via AttemptCount (5 tries per challenge) — defense in depth
    /// against brute-forcing a 6-digit code, which is only ~1,000,000
    /// possibilities and would otherwise be crackable well within a
    /// 5-minute challenge window at any real request rate.
    /// </summary>
    public async Task<LoginResult> VerifyMfaChallengeAsync(string rawChallengeToken, string code, string? deviceInfo, string? ipAddress, CancellationToken ct)
    {
        const string genericError = "Invalid or expired code.";

        var challengeHash = HashToken(rawChallengeToken);
        var challenge = await _db.Set<MfaLoginChallenge>()
            .FirstOrDefaultAsync(c => c.ChallengeHash == challengeHash && c.ConsumedAt == null, ct);

        if (challenge is null || challenge.ExpiresAt <= DateTimeOffset.UtcNow)
            return new LoginResult(false, genericError, null, null, null);

        if (challenge.AttemptCount >= 5)
        {
            challenge.ConsumedAt = DateTimeOffset.UtcNow; // burn the challenge — force a fresh login attempt after too many wrong codes
            await SaveChangesWithTenantSessionAsync(ct);
            return new LoginResult(false, "Too many attempts. Please log in again.", null, null, null);
        }

        var codeValid = await _mfaService.VerifyUserCodeAsync(challenge.UserId, code, ct);
        if (!codeValid)
        {
            challenge.AttemptCount++;
            await SaveChangesWithTenantSessionAsync(ct);
            return new LoginResult(false, genericError, null, null, null);
        }

        var user = await _db.Set<UserAccount>().FirstOrDefaultAsync(u => u.Id == challenge.UserId && u.IsActive, ct);
        if (user is null)
            return new LoginResult(false, genericError, null, null, null);

        challenge.ConsumedAt = DateTimeOffset.UtcNow;
        await SaveChangesWithTenantSessionAsync(ct);

        return await IssueTokensForCompletedLoginAsync(user, deviceInfo ?? challenge.DeviceInfo, ipAddress ?? challenge.CreatedIp, ct);
    }

    /// <summary>
    /// Shared "issue tokens, honoring MFA" entry point used by
    /// OAuthLoginService once IT has already established the caller's
    /// verified identity (a signed Google/Apple id_token stands in for
    /// "password was correct" — see OAuthLoginService.LoginAsync). A
    /// user who has TOTP enrolled still gets MFA-challenged after an
    /// OAuth login, same as after a password login — enrolling MFA is
    /// a decision the ACCOUNT owner made and an OAuth login shouldn't
    /// silently bypass it just because a different identity check
    /// happened first.
    /// </summary>
    public async Task<LoginResult> IssueTokensHonoringMfaAsync(UserAccount user, string? deviceInfo, string? ipAddress, CancellationToken ct)
    {
        var hasMfaEnrolled = await _db.Set<UserMfaCredential>().AsNoTracking()
            .AnyAsync(c => c.UserId == user.Id && c.IsVerified, ct);

        if (hasMfaEnrolled)
        {
            var challengeToken = await CreateMfaLoginChallengeAsync(user, deviceInfo, ipAddress, ct);
            return new LoginResult(true, null, null, null, null, MfaRequired: true, MfaChallengeToken: challengeToken);
        }

        return await IssueTokensForCompletedLoginAsync(user, deviceInfo, ipAddress, ct);
    }

    /// <summary>
    /// Rotation-on-use — see class doc comment. Every call here either
    /// fully succeeds (new access + refresh token pair, old refresh
    /// token revoked) or fully fails; there's no partial state where a
    /// caller ends up with a new access token but the old refresh
    /// token still valid.
    /// </summary>
    public async Task<RefreshResult> RefreshAsync(string rawRefreshToken, string? deviceInfo, string? ipAddress, CancellationToken ct)
    {
        const string genericError = "Invalid or expired refresh token. Please log in again.";

        var tokenHash = HashToken(rawRefreshToken);
        var existing = await _db.Set<RefreshToken>().FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);
        if (existing is null)
            return new RefreshResult(false, genericError, null, null, null);

        if (existing.RevokedAt is not null)
        {
            // THEFT SIGNAL: this exact token was already rotated past
            // once (by whoever legitimately held it next). Someone
            // else presenting it now means a copy leaked at some
            // point. Revoke every other active token for this user —
            // full re-login everywhere — rather than just denying this
            // one request.
            await RevokeAllSessionsAsync(existing.UserId, ct);
            return new RefreshResult(false, genericError, null, null, null);
        }

        if (existing.ExpiresAt <= DateTimeOffset.UtcNow)
            return new RefreshResult(false, genericError, null, null, null);

        var user = await _db.Set<UserAccount>().FirstOrDefaultAsync(u => u.Id == existing.UserId && u.IsActive, ct);
        if (user is null)
            return new RefreshResult(false, genericError, null, null, null);

        var newRawToken = await IssueRefreshTokenAsync(user, deviceInfo, ipAddress, ct);

        existing.RevokedAt = DateTimeOffset.UtcNow;
        existing.ReplacedByTokenId = newRawToken.TokenId;

        var (accessToken, expiresAt) = await IssueAccessTokenAsync(user, ct);

        await SaveChangesWithTenantSessionAsync(ct);

        return new RefreshResult(true, null, accessToken, expiresAt, newRawToken.RawToken);
    }

    /// <summary>
    /// Revokes exactly the one refresh token presented — not
    /// authenticated by an access token (a user's access token could
    /// well have expired by the time they get around to logging out
    /// intentionally on another tab), authorized instead by possession
    /// of the refresh token itself, the same trust model OAuth token
    /// revocation endpoints use. Idempotent and never distinguishes
    /// "already revoked" from "never existed" in its response — no
    /// information leak either way.
    /// </summary>
    public async Task<SimpleResult> LogoutAsync(string rawRefreshToken, CancellationToken ct)
    {
        var tokenHash = HashToken(rawRefreshToken);
        var existing = await _db.Set<RefreshToken>().FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);
        if (existing is not null && existing.RevokedAt is null)
        {
            existing.RevokedAt = DateTimeOffset.UtcNow;
            await SaveChangesWithTenantSessionAsync(ct);
        }

        return new SimpleResult(true, null);
    }

    /// <summary>
    /// Requires the CURRENT password, not just an authenticated
    /// session — a stolen-but-still-valid access token (e.g. from a
    /// shared/public computer) shouldn't be enough on its own to lock
    /// the real owner out by changing their password. Revokes every
    /// refresh token for the user afterward: an attacker who had a
    /// still-valid session before the password changed should not get
    /// to keep it after.
    /// </summary>
    public async Task<SimpleResult> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, CancellationToken ct)
    {
        var user = await _db.Set<UserAccount>().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return new SimpleResult(false, "User not found.");

        if (!BCrypt.Net.BCrypt.Verify(currentPassword, user.PasswordHash))
            return new SimpleResult(false, "Current password is incorrect.");

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
        await SaveChangesWithTenantSessionAsync(ct);

        await RevokeAllSessionsAsync(userId, ct);

        return new SimpleResult(true, null);
    }

    /// <summary>
    /// ALWAYS returns success, whether or not the email matches a real
    /// account — distinguishing the two would let a caller enumerate
    /// which emails have accounts on this tenant (same reasoning as
    /// LoginAsync's generic error). The actual token is only generated
    /// and emailed when a matching active account exists; a
    /// non-matching email just... does nothing, silently, and this
    /// still reports success.
    ///
    /// A failed email SEND is also swallowed into the same success
    /// response for the same reason — surfacing "we found your account
    /// but the email failed" is itself information the response
    /// shouldn't leak. It's logged (see SmtpEmailSender) for whoever's
    /// actually watching the logs to catch a broken mail pipeline.
    /// </summary>
    public async Task<SimpleResult> ForgotPasswordAsync(string email, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new SimpleResult(true, null); // same "always succeeds" posture even here

        var tenantId = _tenantContext.TenantId.Value;
        var user = await _db.Set<UserAccount>().AsNoTracking()
            .FirstOrDefaultAsync(u => u.TenantId == tenantId && u.Email == email && u.IsActive, ct);

        if (user is not null)
            await SendPasswordResetEmailAsync(
                user,
                "Reset your password",
                "Someone requested a password reset for your account. If this was you, use this one-time link",
                ct);

        return new SimpleResult(true, null);
    }

    private async Task<EmailSendResult> SendPasswordResetEmailAsync(UserAccount user, string subject, string message, CancellationToken ct)
    {
        if (!TryGetPasswordResetUrlBase(out var urlBase))
            throw new InvalidOperationException("Auth:PasswordResetUrlBase must be configured as an absolute HTTPS URL (loopback HTTP is allowed for local development).");

        var rawToken = GenerateUrlSafeToken();
        var expiryMinutes = int.TryParse(_config["Auth:PasswordResetExpiryMinutes"], out var minutes) ? minutes : 30;

        _db.Set<PasswordResetToken>().Add(new PasswordResetToken
        {
            Id = Guid.NewGuid(),
            TenantId = user.TenantId,
            UserId = user.Id,
            TokenHash = HashToken(rawToken),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(expiryMinutes),
            CreatedAt = DateTimeOffset.UtcNow
        });
        await SaveChangesWithTenantSessionAsync(ct);

        var separator = urlBase.Contains('?')
            ? (urlBase.EndsWith('?') || urlBase.EndsWith('&') ? string.Empty : "&")
            : "?";
        var resetLink = $"{urlBase}{separator}token={Uri.EscapeDataString(rawToken)}";
        var subdomain = _tenantContext.Subdomain;
        if (!string.IsNullOrWhiteSpace(subdomain))
            resetLink += $"&subdomain={Uri.EscapeDataString(subdomain)}";
        var emailSender = await _emailSenderFactory.GetSenderAsync(ct);
        return await emailSender.SendAsync(
            user.Email,
            subject,
            $"{message} within {expiryMinutes} minutes:\n\n{resetLink}",
            ct);
    }

    private bool TryGetPasswordResetUrlBase(out string urlBase)
    {
        urlBase = _config["Auth:PasswordResetUrlBase"] ?? string.Empty;
        if (!Uri.TryCreate(urlBase, UriKind.Absolute, out var uri) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        return uri.Scheme == Uri.UriSchemeHttps ||
               (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
    }

    /// <summary>
    /// Single-use — a token that's already had UsedAt set, or has
    /// expired, is rejected exactly the same as one that never existed
    /// (generic error, no distinction). Revokes every refresh token
    /// for the user afterward, same reasoning as ChangePasswordAsync.
    /// </summary>
    public async Task<SimpleResult> ResetPasswordAsync(string rawToken, string newPassword, CancellationToken ct)
    {
        const string genericError = "Invalid or expired reset token.";

        var tokenHash = HashToken(rawToken);
        var resetToken = await _db.Set<PasswordResetToken>()
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash && t.UsedAt == null && t.ExpiresAt > DateTimeOffset.UtcNow, ct);
        if (resetToken is null)
            return new SimpleResult(false, genericError);

        var user = await _db.Set<UserAccount>().FirstOrDefaultAsync(u => u.Id == resetToken.UserId, ct);
        if (user is null)
            return new SimpleResult(false, genericError);

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
        user.IsEmailVerified = true;
        user.EmailVerifiedAt = DateTimeOffset.UtcNow;
        resetToken.UsedAt = DateTimeOffset.UtcNow;
        await SaveChangesWithTenantSessionAsync(ct);

        await RevokeAllSessionsAsync(user.Id, ct);

        return new SimpleResult(true, null);
    }

    /// <summary>
    /// Same "always succeeds, whether or not the email matched an
    /// active unverified account" anti-enumeration posture as
    /// ForgotPasswordAsync — see that method's doc comment, identical
    /// reasoning applies here.
    /// </summary>
    public async Task<SimpleResult> ResendVerificationAsync(string email, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new SimpleResult(true, null);

        var tenantId = _tenantContext.TenantId.Value;
        var user = await _db.Set<UserAccount>().AsNoTracking()
            .FirstOrDefaultAsync(u => u.TenantId == tenantId && u.Email == email && u.IsActive && !u.IsEmailVerified, ct);

        if (user is not null)
            await SendVerificationEmailAsync(user, ct);

        return new SimpleResult(true, null);
    }

    /// <summary>
    /// Single-use, same shape as ResetPasswordAsync. Does NOT log the
    /// user in or issue tokens — verifying an email is orthogonal to
    /// authentication (see 047_email_verification.sql's "advisory,
    /// not a login gate" note); this only flips the flag.
    /// </summary>
    public async Task<SimpleResult> VerifyEmailAsync(string rawToken, CancellationToken ct)
    {
        const string genericError = "Invalid or expired verification token.";

        var tokenHash = HashToken(rawToken);
        var verificationToken = await _db.Set<EmailVerificationToken>()
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash && t.UsedAt == null && t.ExpiresAt > DateTimeOffset.UtcNow, ct);
        if (verificationToken is null)
            return new SimpleResult(false, genericError);

        var user = await _db.Set<UserAccount>().FirstOrDefaultAsync(u => u.Id == verificationToken.UserId, ct);
        if (user is null)
            return new SimpleResult(false, genericError);

        user.IsEmailVerified = true;
        user.EmailVerifiedAt = DateTimeOffset.UtcNow;
        verificationToken.UsedAt = DateTimeOffset.UtcNow;
        await SaveChangesWithTenantSessionAsync(ct);

        return new SimpleResult(true, null);
    }

    private async Task SendVerificationEmailAsync(UserAccount user, CancellationToken ct)
    {
        var rawToken = GenerateUrlSafeToken();
        var expiryHours = int.TryParse(_config["Auth:EmailVerificationExpiryHours"], out var h) ? h : 24;

        _db.Set<EmailVerificationToken>().Add(new EmailVerificationToken
        {
            Id = Guid.NewGuid(),
            TenantId = user.TenantId,
            UserId = user.Id,
            TokenHash = HashToken(rawToken),
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(expiryHours),
            CreatedAt = DateTimeOffset.UtcNow
        });
        await SaveChangesWithTenantSessionAsync(ct);

        var urlBase = _config["Auth:EmailVerificationUrlBase"] ?? "https://app.example.com/verify-email";
        var verifyLink = $"{urlBase}?token={Uri.EscapeDataString(rawToken)}";

        // Failure is swallowed (not returned to the caller) for the
        // same reason as ForgotPasswordAsync's send — see that
        // method's doc comment.
        var emailSender = await _emailSenderFactory.GetSenderAsync(ct);
        await emailSender.SendAsync(
            user.Email,
            "Verify your email",
            $"Welcome! Verify your email within {expiryHours} hours by visiting:\n\n{verifyLink}",
            ct);
    }

    /// <summary>
    /// "Sessions" here means active refresh tokens, not literal HTTP
    /// sessions (this API is stateless/JWT-based) — each one
    /// represents one device/browser that's stayed logged in past its
    /// original access-token expiry via refresh. currentRefreshTokenHash
    /// is passed through so the caller's own DTO can flag which entry
    /// is "this session" without ever exposing the raw token needed to
    /// compute that match.
    /// </summary>
    public async Task<List<SessionDto>> ListSessionsAsync(Guid userId, string? currentRawRefreshToken, CancellationToken ct)
    {
        var currentHash = currentRawRefreshToken is null ? null : HashToken(currentRawRefreshToken);

        return await _db.Set<RefreshToken>().AsNoTracking()
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > DateTimeOffset.UtcNow)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new SessionDto(t.Id, t.DeviceInfo, t.CreatedIp, t.CreatedAt, t.ExpiresAt, t.TokenHash == currentHash))
            .ToListAsync(ct);
    }

    /// <summary>
    /// userId scoping is the authorization check — a caller can only
    /// ever revoke their OWN sessions, enforced by the WHERE clause
    /// itself (not a separate check-then-act), so there's no window
    /// where "found it" and "it's mine" are different steps that could
    /// be raced.
    /// </summary>
    public async Task<bool> RevokeSessionAsync(Guid userId, Guid sessionId, CancellationToken ct)
    {
        var token = await _db.Set<RefreshToken>()
            .FirstOrDefaultAsync(t => t.Id == sessionId && t.UserId == userId, ct);
        if (token is null)
            return false;

        if (token.RevokedAt is null)
        {
            token.RevokedAt = DateTimeOffset.UtcNow;
            await SaveChangesWithTenantSessionAsync(ct);
        }

        return true;
    }

    private async Task RevokeAllSessionsAsync(Guid userId, CancellationToken ct)
    {
        await _db.Set<RefreshToken>()
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(t => t.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow), ct);
    }

    private async Task<(string RawToken, Guid TokenId)> IssueRefreshTokenAsync(UserAccount user, string? deviceInfo, string? ipAddress, CancellationToken ct)
    {
        var rawToken = GenerateUrlSafeToken();
        var expiryDays = int.TryParse(_config["Jwt:RefreshTokenExpiryDays"], out var d) ? d : 30;
        var tokenId = Guid.NewGuid();

        _db.Set<RefreshToken>().Add(new RefreshToken
        {
            Id = tokenId,
            TenantId = user.TenantId,
            UserId = user.Id,
            TokenHash = HashToken(rawToken),
            DeviceInfo = deviceInfo,
            CreatedIp = ipAddress,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(expiryDays),
            CreatedAt = DateTimeOffset.UtcNow
        });

        // Deliberately no SaveChangesAsync here — caller (LoginAsync /
        // RefreshAsync) batches this into its own single SaveChangesAsync
        // alongside the other changes in that request (LastLoginAt, the
        // revoked-old-token update), so a partial-write mid-login can't
        // leave a refresh token persisted without its matching access
        // token having been successfully issued, or vice versa. The id
        // is generated up front (not read back post-save) specifically
        // so callers can reference it — e.g. RefreshAsync's
        // ReplacedByTokenId — before that shared save happens.
        await Task.CompletedTask;
        return (rawToken, tokenId);
    }

    private static string GenerateUrlSafeToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32); // 256 bits — not brute-forceable
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    private async Task SaveChangesWithTenantSessionAsync(CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        if (_db.ChangeTracker.HasChanges())
        {
            await _interceptor.SetLocalSessionVariablesAsync(_db.Database.GetDbConnection(), ct);
            _interceptor.SkipPrependForNextCommand();
            await _db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    private async Task<(string Token, DateTimeOffset ExpiresAt)> IssueAccessTokenAsync(
        UserAccount user, CancellationToken ct)
    {
        var jobRoles = await _db.Set<UserAccountJobRole>().AsNoTracking()
            .Where(role => role.UserAccountId == user.Id)
            .Select(role => role.JobRole)
            .ToListAsync(ct);
        return IssueAccessToken(user, jobRoles);
    }

    private (string Token, DateTimeOffset ExpiresAt) IssueAccessToken(
        UserAccount user, IReadOnlyCollection<string> jobRoles)
    {
        var signingKey = _config["Jwt:SigningKey"]
            ?? throw new InvalidOperationException("Jwt:SigningKey is not configured.");
        var issuer = _config["Jwt:Issuer"] ?? "hospitality-saas";
        var audience = _config["Jwt:Audience"] ?? "hospitality-saas";
        var expiryMinutes = int.TryParse(_config["Jwt:ExpiryMinutes"], out var m) ? m : 60;

        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(expiryMinutes);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new("tenant_id", user.TenantId.ToString()),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        claims.AddRange(jobRoles.Select(role => new Claim("job_role", role)));

        // Lets endpoints verify "is this caller actually the staff
        // member they're claiming to act as" — see
        // StaffIdentityAuthorization in the API project. Omitted
        // entirely (not an empty string) when there's no linked staff
        // record, so a missing claim unambiguously means "not linked,"
        // not "linked to nothing."
        if (user.StaffMemberId is not null)
            claims.Add(new Claim("staff_member_id", user.StaffMemberId.Value.ToString()));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}
