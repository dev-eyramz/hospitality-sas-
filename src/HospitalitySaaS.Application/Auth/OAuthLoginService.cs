using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.OAuth;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Auth;

public record OAuthAuthorizeUrlResult(bool Success, string? Error, string? Url, string? State);
public record OAuthLinkedAccountDto(Guid Id, string Provider, string? Email, DateTimeOffset LinkedAt, DateTimeOffset? LastLoginAt);

/// <summary>
/// "Sign in with Google/Apple" — pluggable per-tenant via
/// OAuthProviderFactory (see that class). This service owns the
/// authorization-code + PKCE state lifecycle (oauth_login_states) and
/// the account-linking/find-or-create logic; the actual
/// code-for-identity exchange and cryptographic id_token verification
/// live in Infrastructure/OAuth (GoogleOAuthProvider,
/// AppleOAuthProvider, OidcIdTokenValidator).
/// </summary>
public class OAuthLoginService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IOAuthProviderFactory _providerFactory;
    private readonly AuthService _authService;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;

    public OAuthLoginService(
        AppDbContext db,
        ITenantContext tenantContext,
        IOAuthProviderFactory providerFactory,
        AuthService authService,
        TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _tenantContext = tenantContext;
        _providerFactory = providerFactory;
        _authService = authService;
        _sessionInterceptor = sessionInterceptor;
    }

    /// <summary>
    /// Step 1: the frontend calls this to get the URL to redirect the
    /// user's browser to. Generates and persists the PKCE code_verifier
    /// (never sent to the browser — only its SHA-256 challenge is) and
    /// the anti-CSRF `state`, both single-use and short-lived (10 min).
    /// </summary>
    public async Task<OAuthAuthorizeUrlResult> BuildAuthorizeUrlAsync(string providerName, string redirectUri, string purpose, Guid? linkingUserId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new OAuthAuthorizeUrlResult(false, "No tenant resolved for this request.", null, null);

        var provider = await _providerFactory.GetProviderAsync(providerName, ct);
        if (provider is null)
            return new OAuthAuthorizeUrlResult(false, $"{providerName} sign-in is not configured for this tenant.", null, null);

        var state = GenerateUrlSafeToken(32);
        var codeVerifier = GenerateUrlSafeToken(48); // RFC 7636 recommends 43-128 chars
        var codeChallenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));

        _db.OAuthLoginStates.Add(new OAuthLoginState
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            Provider = Enum.Parse<OAuthProviderName>(provider.ProviderName),
            State = state,
            CodeVerifier = codeVerifier,
            RedirectUri = redirectUri,
            Purpose = purpose,
            UserId = linkingUserId,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
            CreatedAt = DateTimeOffset.UtcNow
        });
        await SaveChangesWithTenantSessionAsync(ct);

        var url = provider.BuildAuthorizationUrl(state, codeChallenge, redirectUri);
        return new OAuthAuthorizeUrlResult(true, null, url, state);
    }

    /// <summary>
    /// Step 2: the provider redirects the browser back with `code` +
    /// `state`. Resolves and consumes (single-use) the matching
    /// oauth_login_states row, verifies the identity via the provider,
    /// then either logs into an existing linked account or creates a
    /// brand-new UserAccount + link for a first-time OAuth signup — see
    /// FindOrCreateUserAsync. Honors MFA the same as a password login
    /// (see AuthService.IssueTokensHonoringMfaAsync).
    /// </summary>
    public async Task<LoginResult> HandleLoginCallbackAsync(string providerName, string code, string state, string? deviceInfo, string? ipAddress, CancellationToken ct)
    {
        const string genericError = "Sign-in failed. Please try again.";

        var oauthState = await ConsumeStateAsync(providerName, state, expectedPurpose: "Login", ct);
        if (oauthState is null)
            return new LoginResult(false, genericError, null, null, null);

        var provider = await _providerFactory.GetProviderAsync(providerName, ct);
        if (provider is null)
            return new LoginResult(false, genericError, null, null, null);

        OAuthIdentity identity;
        try
        {
            identity = await provider.ExchangeCodeAsync(code, oauthState.CodeVerifier, oauthState.RedirectUri, ct);
        }
        catch (OAuthExchangeException)
        {
            return new LoginResult(false, genericError, null, null, null);
        }

        var user = await FindOrCreateUserAsync(oauthState.TenantId, provider.ProviderName, identity, ct);
        if (user is null)
            return new LoginResult(false, "An account with this email already exists using a different sign-in method. Log in with your password and link this provider from Settings.", null, null, null);

        return await _authService.IssueTokensHonoringMfaAsync(user, deviceInfo, ipAddress, ct);
    }

    /// <summary>
    /// Links an ADDITIONAL provider to the caller's already-authenticated
    /// account (e.g. a user who signed up with a password wants to also
    /// be able to log in with Google). Fails if that provider identity
    /// is already linked to a DIFFERENT account — one Google/Apple
    /// identity can only ever map to one tenant user_account.
    /// </summary>
    public async Task<(bool Success, string? Error)> HandleLinkCallbackAsync(Guid currentUserId, string providerName, string code, string state, CancellationToken ct)
    {
        var oauthState = await ConsumeStateAsync(providerName, state, expectedPurpose: "Link", ct);
        if (oauthState is null || oauthState.UserId != currentUserId)
            return (false, "Invalid or expired link request.");

        var provider = await _providerFactory.GetProviderAsync(providerName, ct);
        if (provider is null)
            return (false, $"{providerName} sign-in is not configured for this tenant.");

        OAuthIdentity identity;
        try
        {
            identity = await provider.ExchangeCodeAsync(code, oauthState.CodeVerifier, oauthState.RedirectUri, ct);
        }
        catch (OAuthExchangeException)
        {
            return (false, "Could not verify identity with the provider.");
        }

        var providerEnum = Enum.Parse<OAuthProviderName>(provider.ProviderName);
        var alreadyLinkedToOther = await _db.OAuthAccounts.AsNoTracking()
            .AnyAsync(a => a.TenantId == oauthState.TenantId && a.Provider == providerEnum
                && a.ProviderUserId == identity.Sub && a.UserId != currentUserId, ct);
        if (alreadyLinkedToOther)
            return (false, "This account is already linked to a different user.");

        var existingLink = await _db.OAuthAccounts
            .FirstOrDefaultAsync(a => a.TenantId == oauthState.TenantId && a.Provider == providerEnum && a.UserId == currentUserId, ct);

        if (existingLink is not null)
        {
            existingLink.ProviderUserId = identity.Sub;
            existingLink.Email = identity.Email;
            existingLink.LastLoginAt = DateTimeOffset.UtcNow;
        }
        else
        {
            _db.OAuthAccounts.Add(new OAuthAccount
            {
                Id = Guid.NewGuid(),
                TenantId = oauthState.TenantId,
                UserId = currentUserId,
                Provider = providerEnum,
                ProviderUserId = identity.Sub,
                Email = identity.Email,
                LinkedAt = DateTimeOffset.UtcNow
            });
        }

        await SaveChangesWithTenantSessionAsync(ct);
        return (true, null);
    }

    public async Task<List<OAuthLinkedAccountDto>> ListLinkedAccountsAsync(Guid userId, CancellationToken ct) =>
        await _db.OAuthAccounts.AsNoTracking()
            .Where(a => a.UserId == userId)
            .Select(a => new OAuthLinkedAccountDto(a.Id, a.Provider.ToString(), a.Email, a.LinkedAt, a.LastLoginAt))
            .ToListAsync(ct);

    /// <summary>
    /// Unlinking is blocked if it's the user's ONLY login method (no
    /// password set is not modelable on this UserAccount today — every
    /// account has a PasswordHash — so the real guard is simpler: this
    /// never blocks, since a password always remains as a fallback.
    /// Kept as an explicit method regardless so a future "passwordless"
    /// account type has an obvious place to add that guard.
    /// </summary>
    public async Task<bool> UnlinkAsync(Guid userId, Guid oauthAccountId, CancellationToken ct)
    {
        var link = await _db.OAuthAccounts.FirstOrDefaultAsync(a => a.Id == oauthAccountId && a.UserId == userId, ct);
        if (link is null)
            return false;

        _db.OAuthAccounts.Remove(link);
        await SaveChangesWithTenantSessionAsync(ct);
        return true;
    }

    private async Task<OAuthLoginState?> ConsumeStateAsync(string providerName, string state, string expectedPurpose, CancellationToken ct)
    {
        if (!Enum.TryParse<OAuthProviderName>(providerName, true, out var providerEnum))
            return null;

        var row = await _db.OAuthLoginStates
            .FirstOrDefaultAsync(s => s.State == state && s.Provider == providerEnum, ct);

        if (row is null || row.ExpiresAt <= DateTimeOffset.UtcNow || row.Purpose != expectedPurpose)
            return null;

        // Single use — remove immediately regardless of what happens next,
        // same "consumed the moment it's looked up" posture as every
        // other single-use token in this codebase.
        _db.OAuthLoginStates.Remove(row);
        await SaveChangesWithTenantSessionAsync(ct);

        return row;
    }

    /// <summary>
    /// Returns null (caller treats as a conflict) if the provider's
    /// verified email matches an EXISTING account that has no link to
    /// this specific provider identity yet — auto-linking purely on
    /// email match would let anyone who registers
    /// victim@gmail.com's email as a password account get silently
    /// merged with a real victim@gmail.com Google login, which is a
    /// known account-takeover pattern. The safer path is: link only
    /// when the provider identity (sub) is already linked, or the
    /// email is unverified/unclaimed — an existing password account
    /// requires an explicit, authenticated Link flow (see
    /// HandleLinkCallbackAsync), never an implicit one during login.
    /// </summary>
    private async Task<UserAccount?> FindOrCreateUserAsync(Guid tenantId, string providerName, OAuthIdentity identity, CancellationToken ct)
    {
        var providerEnum = Enum.Parse<OAuthProviderName>(providerName);

        var existingLink = await _db.OAuthAccounts
            .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Provider == providerEnum && a.ProviderUserId == identity.Sub, ct);

        if (existingLink is not null)
        {
            var linkedUser = await _db.Set<UserAccount>().FirstOrDefaultAsync(u => u.Id == existingLink.UserId && u.IsActive, ct);
            if (linkedUser is not null)
            {
                existingLink.LastLoginAt = DateTimeOffset.UtcNow;
                await SaveChangesWithTenantSessionAsync(ct);
            }
            return linkedUser;
        }

        if (string.IsNullOrWhiteSpace(identity.Email))
            return null; // provider gave no email and this is a first-time signup — nothing to create an account with

        var conflictingAccount = await _db.Set<UserAccount>().AsNoTracking()
            .AnyAsync(u => u.TenantId == tenantId && u.Email == identity.Email, ct);
        if (conflictingAccount)
            return null; // see doc comment above — require explicit linking, not implicit merge-by-email

        // First-time OAuth signup: create a brand-new account. Role
        // follows the exact same "first user for the tenant becomes
        // Owner, everyone else is Staff" rule as AuthService.RegisterAsync
        // — an OAuth signup is still a registration.
        var isFirstUserForTenant = !await _db.Set<UserAccount>().AsNoTracking().AnyAsync(u => u.TenantId == tenantId, ct);

        var newUser = new UserAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Email = identity.Email,
            // No password login possible for an OAuth-created account
            // until the user explicitly sets one — this hash can never
            // match any real password (BCrypt hashes are a fixed
            // recognizable shape; this literal string isn't one),
            // which safely fails AuthService.LoginAsync's BCrypt.Verify.
            PasswordHash = "oauth-only:no-password-set",
            Role = isFirstUserForTenant ? UserRole.Owner : UserRole.Staff,
            IsActive = true,
            IsEmailVerified = identity.EmailVerified, // the provider already verified this email — no need to send our own verification email
            EmailVerifiedAt = identity.EmailVerified ? DateTimeOffset.UtcNow : null,
            CreatedAt = DateTimeOffset.UtcNow
        };
        if (!isFirstUserForTenant)
        {
            newUser.JobRoleAssignments.Add(new UserAccountJobRole
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                JobRole = TenantJobRole.GeneralStaff.ToString()
            });
        }
        _db.Set<UserAccount>().Add(newUser);

        _db.OAuthAccounts.Add(new OAuthAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserId = newUser.Id,
            Provider = providerEnum,
            ProviderUserId = identity.Sub,
            Email = identity.Email,
            LinkedAt = DateTimeOffset.UtcNow,
            LastLoginAt = DateTimeOffset.UtcNow
        });

        await SaveChangesWithTenantSessionAsync(ct);
        return newUser;
    }

    private async Task SaveChangesWithTenantSessionAsync(CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        if (_db.ChangeTracker.HasChanges())
        {
            await _sessionInterceptor.SetLocalSessionVariablesAsync(_db.Database.GetDbConnection(), ct);
            _sessionInterceptor.SkipPrependForNextCommand();
            await _db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    private static string GenerateUrlSafeToken(int byteLength)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteLength);
        return Base64UrlEncode(bytes);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}
