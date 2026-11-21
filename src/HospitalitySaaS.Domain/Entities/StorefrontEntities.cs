namespace HospitalitySaaS.Domain.Entities;

/// <summary>
/// Individual = self alone. Team = institution or group (family/friends) —
/// see CustomerTeamKind. Backs customer_accounts.entity_type
/// (058_storefront_customer_accounts.sql).
/// </summary>
public enum CustomerEntityType { Individual, Team }

/// <summary>
/// Only meaningful when EntityType == Team. Decides which
/// ContractEntityType gets provisioned on approval — Institution maps
/// to Corporate, Group maps to Family.
/// </summary>
public enum CustomerTeamKind { Institution, Group }

public enum CustomerAccountStatus { PendingApproval, Approved, Rejected, Suspended }

/// <summary>
/// Storefront login identity for a tenant's own customers — distinct
/// from BOTH UserAccount (tenant staff/admins, who use the management
/// system) and Customer (the staff-facing CRM profile, which has no
/// login). See the migration's header comment for the full reasoning.
///
/// Never serialize PasswordHash or KycKybData back to a client in any
/// DTO except the tenant-admin review endpoints, which need
/// KycKybData to actually review the submission.
/// </summary>
public class CustomerAccount : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }

    // Populated on approval — links this login identity to the CRM
    // profile and (for Team) the billing/ordering ContractEntity.
    public Guid? CustomerId { get; set; }
    public Guid? ContractEntityId { get; set; }
    public Guid? EntityMemberId { get; set; }

    public CustomerEntityType EntityType { get; set; }
    public CustomerTeamKind? TeamKind { get; set; }

    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? PasswordHash { get; set; }
    public bool MustChangePassword { get; set; } = true;

    // Individual identity
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    // Team identity
    public string? TeamName { get; set; }
    public string? AdminName { get; set; }

    // Raw KYC (Individual) / KYB (Team) submission — free-form, see
    // migration comment. Never returned in customer-facing DTOs.
    public Dictionary<string, object>? KycKybData { get; set; }

    public CustomerAccountStatus Status { get; set; } = CustomerAccountStatus.PendingApproval;
    public string? RejectedReason { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? CredentialsSentAt { get; set; }

    public DateTimeOffset TermsAcceptedAt { get; set; }
    public DateTimeOffset PrivacyAcceptedAt { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTimeOffset? LastLoginAt { get; set; }

    public Dictionary<string, object>? Metadata { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Navigation
    public ContractEntity? ContractEntity { get; set; }
    public EntityMember? EntityMember { get; set; }
    public List<CustomerAccountDocument>? Documents { get; set; }
}

/// <summary>
/// A KYC/KYB document a registrant uploaded, pointing at the generic
/// FileUpload registry (043). See migration comment for why this is a
/// join table rather than a jsonb array of URLs on CustomerAccount.
/// </summary>
public class CustomerAccountDocument : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CustomerAccountId { get; set; }
    public Guid FileUploadId { get; set; }
    // ID_FRONT, ID_BACK, PROOF_OF_ADDRESS, BUSINESS_REGISTRATION,
    // TAX_CERTIFICATE, AUTHORIZATION_LETTER, OTHER
    public string DocumentType { get; set; } = "OTHER";
    public DateTimeOffset CreatedAt { get; set; }

    public CustomerAccount? CustomerAccount { get; set; }
    public FileUpload? FileUpload { get; set; }
}

/// <summary>
/// Refresh token for a CustomerAccount principal. Deliberately
/// separate from RefreshToken (which is keyed to UserAccount, a
/// different subject type) — see migration comment. Same
/// hash-only-at-rest, rotate-on-use design as RefreshToken.
/// </summary>
public class CustomerRefreshToken : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CustomerAccountId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public string? DeviceInfo { get; set; }
    public string? CreatedIp { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedByTokenId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
