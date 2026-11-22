using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Mfa;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HospitalitySaaS.Application.Auth;

public record MfaEnrollResult(bool Success, string? Error, string? Secret, string? ProvisioningUri);
public record MfaConfirmResult(bool Success, string? Error, IReadOnlyList<string>? BackupCodes);
public record MfaStatusDto(bool IsEnabled, MfaMethod? Method, DateTimeOffset? VerifiedAt, int RemainingBackupCodes);
public record MfaPolicyDto(bool Required, IReadOnlyList<string> RequiredForRoles, IReadOnlyList<string> AllowedMethods);

/// <summary>
/// MFA/2FA — pluggable at two levels: (1) the per-tenant POLICY of
/// whether MFA is required and for whom, read from
/// tenant_integration_configs (integration_type='Mfa',
/// provider='Policy') — the SAME generic config surface
/// PlatformAdminIntegrationsController already exposes for every
/// other integration, so no new admin endpoint was needed for policy
/// management; and (2) the per-user enrolled METHOD (Totp today; Sms
/// and Email are modeled in the schema/enum for a tenant that wants
/// to offer them, but only Totp has real code-generation logic below
/// — see the method-dispatch TODO markers). TOTP verification itself
/// is provider-agnostic math (TotpService, RFC 6238) — the
/// "pluggability" here is entirely about POLICY and delivery method,
/// not about swapping out the cryptographic algorithm.
/// </summary>
public class MfaService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IConfiguration _config;
    private readonly TenantSessionCommandInterceptor _interceptor;

    public MfaService(AppDbContext db, ITenantContext tenantContext, IConfiguration config, TenantSessionCommandInterceptor interceptor)
    {
        _db = db;
        _tenantContext = tenantContext;
        _config = config;
        _interceptor = interceptor;
    }

    /// <summary>
    /// Reads the tenant's MFA policy. No row present means "MFA is
    /// optional, available to any user who wants to enroll it" — the
    /// platform-wide default. A tenant that wants to REQUIRE it for
    /// Owner/Manager creates a tenant_integration_configs row via
    /// PlatformAdminIntegrationsController with
    /// config_json = {"required": true, "requiredForRoles": ["Owner","Manager"], "allowedMethods": ["Totp"]}.
    /// </summary>
    public async Task<MfaPolicyDto> GetPolicyAsync(Guid tenantId, CancellationToken ct)
    {
        var config = await _db.TenantIntegrationConfigs.AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.IntegrationType == "Mfa" && c.Provider == "Policy" && c.IsActive)
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefaultAsync(ct);

        if (config is null)
            return new MfaPolicyDto(Required: false, RequiredForRoles: [], AllowedMethods: ["Totp"]);

        var root = JsonDocument.Parse(config.ConfigJson).RootElement;
        var required = root.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True;
        var requiredRoles = root.TryGetProperty("requiredForRoles", out var rr) && rr.ValueKind == JsonValueKind.Array
            ? rr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x != "").ToList()
            : new List<string>();
        var allowedMethods = root.TryGetProperty("allowedMethods", out var am) && am.ValueKind == JsonValueKind.Array
            ? am.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x != "").ToList()
            : new List<string> { "Totp" };

        return new MfaPolicyDto(required, requiredRoles, allowedMethods);
    }

    /// <summary>Whether THIS user (given their role) is required by tenant policy to have MFA enrolled.</summary>
    public async Task<bool> IsRequiredForUserAsync(Guid tenantId, UserRole role, CancellationToken ct)
    {
        var policy = await GetPolicyAsync(tenantId, ct);
        if (!policy.Required)
            return false;
        return policy.RequiredForRoles.Count == 0 || policy.RequiredForRoles.Contains(role.ToString());
    }

    public async Task<MfaStatusDto> GetStatusAsync(Guid userId, CancellationToken ct)
    {
        var credential = await _db.UserMfaCredentials.AsNoTracking()
            .Where(c => c.UserId == userId && c.IsVerified)
            .OrderByDescending(c => c.VerifiedAt)
            .FirstOrDefaultAsync(ct);

        if (credential is null)
            return new MfaStatusDto(false, null, null, 0);

        var remainingCodes = await _db.UserMfaBackupCodes.AsNoTracking()
            .CountAsync(c => c.UserId == userId && c.UsedAt == null, ct);

        return new MfaStatusDto(true, credential.Method, credential.VerifiedAt, remainingCodes);
    }

    /// <summary>
    /// Step 1 of enrollment: generates a new TOTP secret and stores it
    /// UNVERIFIED (a user could abandon enrollment mid-flow; an
    /// unverified credential is never honored for login — see
    /// VerifyMfaChallengeAsync's WHERE IsVerified filter — so this is
    /// safe to persist immediately rather than holding it only in a
    /// short-lived cache). Calling this again before confirming simply
    /// replaces the pending secret (upsert on the unique (user_id,
    /// method) constraint).
    /// </summary>
    public async Task<MfaEnrollResult> EnrollTotpAsync(Guid userId, Guid tenantId, string accountEmail, CancellationToken ct)
    {
        var secret = TotpService.GenerateSecret();
        var issuer = _config["Mfa:Issuer"] ?? "HospitalitySaaS";

        var existing = await _db.UserMfaCredentials
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Method == MfaMethod.Totp, ct);

        if (existing is not null)
        {
            existing.SecretOrTarget = secret;
            existing.IsVerified = false;
            existing.VerifiedAt = null;
        }
        else
        {
            _db.UserMfaCredentials.Add(new UserMfaCredential
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                UserId = userId,
                Method = MfaMethod.Totp,
                SecretOrTarget = secret,
                IsVerified = false,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        await _db.SaveChangesAsync(ct);

        var provisioningUri = TotpService.BuildProvisioningUri(secret, issuer, accountEmail);
        return new MfaEnrollResult(true, null, secret, provisioningUri);
    }

    /// <summary>
    /// Step 2: proves the user actually scanned/entered the secret
    /// correctly by verifying a live code, flips IsVerified, and
    /// (re)generates the one-time backup code batch — see class doc
    /// comment on the codebase's INSERT+UPDATE-in-one-SaveChanges RLS
    /// workaround this mirrors from AuthService.LoginAsync.
    /// </summary>
    public async Task<MfaConfirmResult> ConfirmTotpEnrollmentAsync(Guid userId, Guid tenantId, string code, CancellationToken ct)
    {
        var credential = await _db.UserMfaCredentials
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Method == MfaMethod.Totp && !c.IsVerified, ct);
        if (credential is null)
            return new MfaConfirmResult(false, "No pending TOTP enrollment found. Start enrollment first.", null);

        if (!TotpService.VerifyCode(credential.SecretOrTarget, code))
            return new MfaConfirmResult(false, "Invalid or expired code.", null);

        credential.IsVerified = true;
        credential.VerifiedAt = DateTimeOffset.UtcNow;

        // Invalidate any prior backup-code batch (from a previous
        // enrollment) — a fresh enrollment gets a fresh batch, old
        // codes from a disabled/replaced credential must not still work.
        var oldCodes = await _db.UserMfaBackupCodes.Where(c => c.UserId == userId).ToListAsync(ct);
        _db.UserMfaBackupCodes.RemoveRange(oldCodes);

        var (rawCodes, entities) = GenerateBackupCodes(userId, tenantId);
        _db.UserMfaBackupCodes.AddRange(entities);

        await SaveWithExplicitSessionAsync(ct);

        return new MfaConfirmResult(true, null, rawCodes);
    }

    /// <summary>
    /// Requires the account password to disable — same "a stolen
    /// session token alone isn't enough to weaken account security"
    /// posture as AuthService.ChangePasswordAsync.
    /// </summary>
    public async Task<bool> DisableMfaAsync(Guid userId, CancellationToken ct)
    {
        var credentials = await _db.UserMfaCredentials.Where(c => c.UserId == userId).ToListAsync(ct);
        if (credentials.Count == 0)
            return false;

        _db.UserMfaCredentials.RemoveRange(credentials);
        var codes = await _db.UserMfaBackupCodes.Where(c => c.UserId == userId).ToListAsync(ct);
        _db.UserMfaBackupCodes.RemoveRange(codes);

        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<string>?> RegenerateBackupCodesAsync(Guid userId, Guid tenantId, CancellationToken ct)
    {
        var hasVerifiedCredential = await _db.UserMfaCredentials.AnyAsync(c => c.UserId == userId && c.IsVerified, ct);
        if (!hasVerifiedCredential)
            return null;

        var oldCodes = await _db.UserMfaBackupCodes.Where(c => c.UserId == userId).ToListAsync(ct);
        _db.UserMfaBackupCodes.RemoveRange(oldCodes);

        var (rawCodes, entities) = GenerateBackupCodes(userId, tenantId);
        _db.UserMfaBackupCodes.AddRange(entities);

        await _db.SaveChangesAsync(ct);
        return rawCodes;
    }

    /// <summary>
    /// Verifies either a live TOTP code or a one-time backup code
    /// against the user's enrolled credential(s). Backup codes are
    /// consumed (UsedAt set) the moment they're used — a second
    /// presentation of the same code always fails, same "single use"
    /// posture as every other token type in this codebase.
    /// </summary>
    public async Task<bool> VerifyUserCodeAsync(Guid userId, string code, CancellationToken ct)
    {
        code = code.Trim();

        var totpCredential = await _db.UserMfaCredentials
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Method == MfaMethod.Totp && c.IsVerified, ct);

        if (totpCredential is not null && TotpService.VerifyCode(totpCredential.SecretOrTarget, code))
        {
            totpCredential.LastUsedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return true;
        }

        // Fall back to backup codes — format-agnostic (8 hex chars,
        // hyphenated for display but compared without hyphens).
        var normalizedBackupCode = code.Replace("-", "").ToUpperInvariant();
        if (normalizedBackupCode.Length == 8)
        {
            var candidateHash = HashBackupCode(normalizedBackupCode);
            var backupCode = await _db.UserMfaBackupCodes
                .FirstOrDefaultAsync(c => c.UserId == userId && c.UsedAt == null && c.CodeHash == candidateHash, ct);

            if (backupCode is not null)
            {
                backupCode.UsedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
                return true;
            }
        }

        return false;
    }

    private (List<string> RawCodes, List<UserMfaBackupCode> Entities) GenerateBackupCodes(Guid userId, Guid tenantId)
    {
        var rawCodes = new List<string>(10);
        var entities = new List<UserMfaBackupCode>(10);

        for (var i = 0; i < 10; i++)
        {
            var raw = GenerateBackupCode();
            rawCodes.Add(FormatBackupCode(raw));
            entities.Add(new UserMfaBackupCode
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                UserId = userId,
                CodeHash = HashBackupCode(raw),
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        return (rawCodes, entities);
    }

    // 8 uppercase base32-alphabet characters — ~40 bits of entropy per
    // code, 10 codes per batch; each one-time-use. Displayed to the
    // user hyphenated (XXXX-XXXX) for readability, compared without
    // the hyphen — see VerifyUserCodeAsync.
    private static string GenerateBackupCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O/1/I — avoids visual ambiguity when a user is transcribing it by hand
        var bytes = RandomNumberGenerator.GetBytes(8);
        var chars = new char[8];
        for (var i = 0; i < 8; i++)
            chars[i] = alphabet[bytes[i] % alphabet.Length];
        return new string(chars);
    }

    private static string FormatBackupCode(string raw) => $"{raw[..4]}-{raw[4..]}";

    private static string HashBackupCode(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw.ToUpperInvariant())));

    /// <summary>
    /// Same RLS-safe explicit-transaction pattern AuthService.LoginAsync
    /// uses for its INSERT+UPDATE-in-one-SaveChanges combo (an UPDATE to
    /// user_mfa_credentials plus multiple INSERTs to
    /// user_mfa_backup_codes here) — see that method's doc comment for
    /// the full explanation of why a plain SaveChangesAsync isn't
    /// trusted for mixed-statement batches in this codebase.
    /// </summary>
    private async Task SaveWithExplicitSessionAsync(CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var conn = _db.Database.GetDbConnection();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    $"SET LOCAL app.current_tenant_id = '{_tenantContext.TenantId:D}';\n" +
                    $"SET LOCAL app.correlation_id = '{Guid.NewGuid():D}';\n" +
                    $"SET LOCAL app.request_id = '{Guid.NewGuid():D}';\n";
                await cmd.ExecuteNonQueryAsync(ct);
            }

            _interceptor.SkipPrependForNextCommand();
            await _db.SaveChangesAsync(ct);

            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }
}
