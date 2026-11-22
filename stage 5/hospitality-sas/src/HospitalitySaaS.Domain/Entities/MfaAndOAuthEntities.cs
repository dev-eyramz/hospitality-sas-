namespace HospitalitySaaS.Domain.Entities;

/// <summary>MFA method types. See 055_mfa_and_oauth.sql.</summary>
public enum MfaMethod { Totp, Sms, Email }

/// <summary>
/// Backs user_mfa_credentials. SecretOrTarget is the Base32 TOTP
/// secret for Method=Totp, or the destination phone/email for
/// Sms/Email OTP delivery — see IMfaProvider implementations in
/// Infrastructure/Mfa for how each method is actually verified.
/// </summary>
public class UserMfaCredential : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public MfaMethod Method { get; set; }
    public string SecretOrTarget { get; set; } = string.Empty;
    public bool IsVerified { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Backs user_mfa_backup_codes. Only CodeHash (SHA-256) is ever
/// persisted — the raw code is returned to the caller exactly once,
/// at generation time, same posture as refresh tokens.
/// </summary>
public class UserMfaBackupCode : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Backs mfa_login_challenges — see that table's doc comment in
/// 055_mfa_and_oauth.sql for why this exists as its own short-lived,
/// narrowly-scoped token type rather than a partial JWT.
/// </summary>
public class MfaLoginChallenge : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string ChallengeHash { get; set; } = string.Empty;
    public string? DeviceInfo { get; set; }
    public string? CreatedIp { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum OAuthProviderName { Google, Apple }

/// <summary>Backs oauth_accounts.</summary>
public class OAuthAccount : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public OAuthProviderName Provider { get; set; }
    public string ProviderUserId { get; set; } = string.Empty;
    public string? Email { get; set; }
    public DateTimeOffset LinkedAt { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }
}

/// <summary>
/// Backs oauth_login_states — CSRF `state` + PKCE `code_verifier` for
/// the in-flight authorization-code exchange. See that table's doc
/// comment.
/// </summary>
public class OAuthLoginState : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public OAuthProviderName Provider { get; set; }
    public string State { get; set; } = string.Empty;
    public string CodeVerifier { get; set; } = string.Empty;
    public string RedirectUri { get; set; } = string.Empty;
    public string Purpose { get; set; } = "Login"; // "Login" | "Link"
    public Guid? UserId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
