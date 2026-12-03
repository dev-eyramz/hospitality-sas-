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
    public string TeamRole { get; set; } = "Admin";

    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public bool EmailMarketingOptIn { get; set; }
    public DateTimeOffset? EmailMarketingConsentAt { get; set; }
    public string? EmailMarketingConsentSource { get; set; }
    public bool SmsMarketingOptIn { get; set; }
    public DateTimeOffset? SmsMarketingConsentAt { get; set; }
    public string? SmsMarketingConsentSource { get; set; }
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
    public DateTimeOffset? EmailVerifiedAt { get; set; }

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

public class StorefrontProductReview : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid MenuItemId { get; set; }
    public Guid CustomerAccountId { get; set; }
    public int Rating { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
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

public sealed record RecurringOrderTemplateLine(Guid MenuItemId, int Quantity, string? Notes);

public class CustomerRecurringOrderTemplate : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CustomerAccountId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public FulfillmentType FulfillmentType { get; set; }
    public List<RecurringOrderTemplateLine> LineItems { get; set; } = [];
    public string ActiveDays { get; set; } = "MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY";
    public string? DeliveryStreet { get; set; }
    public string? DeliveryCity { get; set; }
    public string? DeliveryRegion { get; set; }
    public string? DeliveryPostalCode { get; set; }
    public string? DeliveryCountry { get; set; }
    public string? DeliveryNotes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? LastPlacedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Venue? Venue { get; set; }
}

public class TeamMemberInvite : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ContractEntityId { get; set; }
    public Guid CreatedByAccountId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public string? InvitedEmail { get; set; }
    public string? Label { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int? MaxUses { get; set; }
    public int CurrentUses { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class CustomerAuthToken : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CustomerAccountId { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class CustomerRegistrationFile : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CustomerAccountId { get; set; }
    public string DocumentType { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public int SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public byte[] Content { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

public class StorefrontSettings : IMustHaveTenant
{
    public Guid TenantId { get; set; }
    public string? StorefrontSlug { get; set; }
    public string? ShopName { get; set; }
    public string? Tagline { get; set; }
    public string? Description { get; set; }
    public string? HeaderContent { get; set; }
    public string? FooterContent { get; set; }
    public string? LogoUrl { get; set; }
    public string? BannerImageUrl { get; set; }
    public string? PrimaryColor { get; set; }
    public string? WallpaperUrl { get; set; }
    public string ProductHoverEffect { get; set; } = "lift";
    public string ProductTransition { get; set; } = "smooth";
    public string? PageBuilderJson { get; set; }
    public string? TermsAndConditions { get; set; }
    public string? PrivacyPolicy { get; set; }
    public string? ContactPhone { get; set; }
    public string? ContactEmail { get; set; }
    public string? Address { get; set; }
    public string? OpeningHours { get; set; }
    public decimal MinOrderAmount { get; set; }
    public bool OrderingPaused { get; set; }
    public string? PausedMessage { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
