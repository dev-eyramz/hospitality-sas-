namespace HospitalitySaaS.Domain.Entities;

public enum UserRole { Owner, Manager, Staff }

public enum TenantJobRole
{
    GeneralStaff,
    FrontDesk,
    Housekeeping,
    Finance,
    PayrollHr,
    RestaurantOperations,
    KitchenManager,
    KitchenStaff,
    InventoryPurchasing,
    Server,
    Host,
    Bartender,
    Cashier
}

/// <summary>
/// Login identity, distinct from StaffMember — see 022_user_accounts.sql
/// for why they're separate. Never serialize PasswordHash back to a
/// client in any DTO; it exists on this entity only because EF needs
/// it mapped to persist/verify it.
/// </summary>
public class UserAccount : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? StaffMemberId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string? ProfilePhotoUrl { get; set; }
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsEmailVerified { get; set; }
    public DateTimeOffset? EmailVerifiedAt { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public StaffMember? StaffMember { get; set; }
    public ICollection<UserAccountJobRole> JobRoleAssignments { get; set; } = new List<UserAccountJobRole>();
}

public class UserAccountJobRole : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserAccountId { get; set; }
    public string JobRole { get; set; } = string.Empty;
}

public class TenantCustomJobRole : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string RoleKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedByUserId { get; set; }
}

public class TenantJobRolePermission : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string RoleKey { get; set; } = string.Empty;
    public string Controller { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string HttpMethod { get; set; } = string.Empty;
    public bool Allowed { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedByUserId { get; set; }
}

/// <summary>
/// Backs api_keys (046_api_keys.sql). Deliberately does NOT implement
/// IMustHaveTenant — see that migration's doc comment for why (a
/// lookup by KeyHash has to run before any tenant is known).
/// </summary>
public class ApiKey
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string KeyHash { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Backs refresh_tokens (042_refresh_tokens_and_password_reset.sql).
/// TokenHash is a SHA-256 hash — the raw token is handed to the client
/// once at issue time and never stored; see AuthService for the hash
/// computation and the rotation-on-use design (RevokedAt +
/// ReplacedByTokenId form a chain, not a simple boolean).
/// </summary>
public class RefreshToken : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public string? DeviceInfo { get; set; }
    public string? CreatedIp { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedByTokenId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Backs password_reset_tokens. Single-use: UsedAt is set the moment
/// ResetPasswordAsync consumes it, and a used or expired row is never
/// honored again — see the migration's doc comment for why rows are
/// kept (not deleted) after that.
/// </summary>
public class PasswordResetToken : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Backs email_verification_tokens (047_email_verification.sql). Same
/// single-use shape as PasswordResetToken above.
/// </summary>
public class EmailVerificationToken : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
