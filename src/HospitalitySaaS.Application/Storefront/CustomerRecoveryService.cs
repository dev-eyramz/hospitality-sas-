using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Notifications;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Application.Storefront;

/// <summary>
/// Forgot/reset password and email verification for storefront customers (061).
///
/// Security posture:
///  - "Forgot password" and "resend verification" ALWAYS answer the same
///    way whether or not the email exists, so they can't be used to
///    enumerate a tenant's customers.
///  - Tokens are random, single-use, short-lived and stored only as a
///    SHA-256 hash. Consumption is one guarded UPDATE ... RETURNING, so
///    two simultaneous clicks cannot both succeed.
///  - Links identify the tenant's storefront, either by subdomain or
///    an explicit tenant query on a configured shared host. Every lookup
///    is filtered by the request's resolved tenant.
///  - A successful reset revokes every refresh token for the account.
/// </summary>
public class CustomerRecoveryService
{
    private const string Reset = "PasswordReset";
    private const string Verify = "EmailVerify";
    private static readonly TimeSpan ResetLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan VerifyLifetime = TimeSpan.FromDays(3);
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);
    private const string InvalidTokenError = "This link is invalid or has expired.";

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IConfiguration _config;
    private readonly IEmailSenderFactory _emailSenderFactory;
    private readonly ILogger<CustomerRecoveryService> _logger;

    public CustomerRecoveryService(
        AppDbContext db, ITenantContext tenantContext, IConfiguration config,
        IEmailSenderFactory emailSenderFactory, ILogger<CustomerRecoveryService> logger)
    {
        _db = db;
        _tenantContext = tenantContext;
        _config = config;
        _emailSenderFactory = emailSenderFactory;
        _logger = logger;
    }

    private Guid TenantId => _tenantContext.TenantId
        ?? throw new InvalidOperationException("No tenant resolved for this request.");

    private string? BaseUrl
    {
        get
        {
            if (_tenantContext.Subdomain is null) return null;
            var sharedBaseUrl = _config["Storefront:SharedBaseUrl"];
            if (!string.IsNullOrWhiteSpace(sharedBaseUrl)) return sharedBaseUrl.TrimEnd('/');
            var domain = _config["Storefront:BaseDomain"] ?? "hospitality-sas.com";
            return $"https://{_tenantContext.Subdomain}.{domain}";
        }
    }

    private string RecoveryUrl(string page, string rawToken)
    {
        var token = Uri.EscapeDataString(rawToken);
        var sharedBaseUrl = _config["Storefront:SharedBaseUrl"];
        if (!string.IsNullOrWhiteSpace(sharedBaseUrl))
        {
            return $"{sharedBaseUrl.TrimEnd('/')}/shop/{page}" +
                $"?tenant={Uri.EscapeDataString(_tenantContext.Subdomain!)}&token={token}";
        }

        return $"{BaseUrl}/{page}?token={token}";
    }

    // ---- Password reset -------------------------------------------------

    public async Task RequestPasswordResetAsync(string email, CancellationToken ct)
    {
        var account = await FindActiveAccountAsync(email, ct);
        if (account is null || BaseUrl is null) return;

        var raw = await IssueTokenAsync(account, Reset, ResetLifetime, ct);
        if (raw is null) return; // inside the cooldown window

        var body = $"Hi {account.FirstName ?? account.AdminName ?? "there"},\n\n" +
            "We received a request to reset your password. Use this link within 1 hour:\n\n" +
            $"{RecoveryUrl("reset-password", raw)}\n\n" +
            "If you didn't ask for this, you can ignore this email — your password hasn't changed.";
        await SendEmailAsync(account, "Reset your password", body, ct);
    }

    public async Task<ApprovalResult> ResetPasswordAsync(string rawToken, string newPassword, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
            return new ApprovalResult(false, "Password must be at least 8 characters.");

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var accountId = await ConsumeTokenAsync(rawToken, Reset, ct);
            if (accountId is null)
            {
                await tx.RollbackAsync(ct);
                return new ApprovalResult(false, InvalidTokenError);
            }

            var account = await _db.CustomerAccounts.FirstOrDefaultAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
            if (account is null || account.Status != CustomerAccountStatus.Approved || !account.IsActive)
            {
                await tx.RollbackAsync(ct);
                return new ApprovalResult(false, InvalidTokenError);
            }

            var now = DateTimeOffset.UtcNow;
            account.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
            account.MustChangePassword = false;
            account.EmailVerifiedAt ??= now; // they received mail at this address
            account.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);

            // Anyone holding an old session (including a thief) is signed out.
            await _db.CustomerRefreshTokens
                .Where(t => t.CustomerAccountId == account.Id && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);

            await tx.CommitAsync(ct);
            return new ApprovalResult(true, null);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // ---- Email verification ----------------------------------------------

    /// <summary>Used right after an invite-joined member registers.</summary>
    public async Task SendVerificationEmailAsync(CustomerAccount account, CancellationToken ct)
    {
        if (BaseUrl is null || account.EmailVerifiedAt is not null) return;
        var raw = await IssueTokenAsync(account, Verify, VerifyLifetime, ct);
        if (raw is null) return;

        var body = $"Hi {account.FirstName ?? "there"},\n\n" +
            "Please confirm your email address to finish setting up your account:\n\n" +
            $"{RecoveryUrl("verify-email", raw)}\n\n" +
            "This link is valid for 3 days.";
        await SendEmailAsync(account, "Confirm your email", body, ct);
    }

    public async Task ResendVerificationAsync(string email, CancellationToken ct)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var account = await _db.CustomerAccounts.FirstOrDefaultAsync(candidate =>
            candidate.TenantId == TenantId
            && candidate.Email == normalizedEmail
            && candidate.Status == CustomerAccountStatus.Approved
            && candidate.IsActive, ct);
        if (account is null) return;
        await SendVerificationEmailAsync(account, ct);
    }

    public async Task<ApprovalResult> VerifyEmailAsync(string rawToken, CancellationToken ct)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var accountId = await ConsumeTokenAsync(rawToken, Verify, ct);
            if (accountId is null)
            {
                await tx.RollbackAsync(ct);
                return new ApprovalResult(false, InvalidTokenError);
            }
            await _db.CustomerAccounts
                .Where(a => a.Id == accountId && a.TenantId == TenantId && a.EmailVerifiedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.EmailVerifiedAt, DateTimeOffset.UtcNow), ct);
            await tx.CommitAsync(ct);
            return new ApprovalResult(true, null);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // ---- helpers ---------------------------------------------------------

    private Task<CustomerAccount?> FindActiveAccountAsync(string email, CancellationToken ct)
    {
        var normalized = email.Trim().ToLowerInvariant();
        return _db.CustomerAccounts.FirstOrDefaultAsync(a =>
            a.TenantId == TenantId && a.Email == normalized &&
            a.Status == CustomerAccountStatus.Approved && a.IsActive && a.PasswordHash != null, ct);
    }

    /// <returns>The raw token, or null when a token was issued less than the cooldown ago.</returns>
    private async Task<string?> IssueTokenAsync(CustomerAccount account, string purpose, TimeSpan lifetime, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var recent = await _db.CustomerAuthTokens.AnyAsync(t =>
            t.TenantId == TenantId && t.CustomerAccountId == account.Id && t.Purpose == purpose &&
            t.CreatedAt > now - ResendCooldown, ct);
        if (recent) return null;

        // Only the newest link works: retire any older unused ones.
        await _db.CustomerAuthTokens
            .Where(t => t.TenantId == TenantId && t.CustomerAccountId == account.Id && t.Purpose == purpose && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);

        var raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        _db.CustomerAuthTokens.Add(new CustomerAuthToken
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CustomerAccountId = account.Id,
            Purpose = purpose,
            TokenHash = Hash(raw),
            ExpiresAt = now + lifetime,
            CreatedAt = now,
        });
        await _db.SaveChangesAsync(ct);
        return raw;
    }

    private async Task<Guid?> ConsumeTokenAsync(string rawToken, string purpose, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        var hash = Hash(rawToken.Trim());
        var ids = await _db.Database.SqlQuery<Guid>($@"
            UPDATE customer_auth_tokens SET used_at = NOW()
             WHERE token_hash = {hash} AND tenant_id = {TenantId} AND purpose = {purpose}
               AND used_at IS NULL AND expires_at > NOW()
            RETURNING customer_account_id AS ""Value""").ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }

    private static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private async Task SendEmailAsync(CustomerAccount account, string subject, string body, CancellationToken ct)
    {
        try
        {
            var emailSender = await _emailSenderFactory.GetSenderAsync(ct);
            var result = await emailSender.SendAsync(account.Email, subject, body, ct);
            if (!result.Success)
                _logger.LogWarning("Storefront email delivery failed for customer account {CustomerAccountId}: {Error}",
                    account.Id, result.Error);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Storefront email delivery threw for customer account {CustomerAccountId}.", account.Id);
        }
    }
}
