using System.Text.Json.Serialization;
namespace HospitalitySaaS.Domain.Entities;

/// <summary>
/// Individual = self alone. Team = institution or group (family/friends) —
/// see CustomerTeamKind. Backs customer_accounts.entity_type
/// (058_storefront_customer_accounts.sql).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CustomerEntityType { Individual, Team }

/// <summary>
/// Only meaningful when EntityType == Team. Decides which
/// ContractEntityType gets provisioned on approval — Institution maps
/// to Corporate, Group maps to Family.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CustomerTeamKind { Institution, Group }

[JsonConverter(typeof(JsonStringEnumConverter))]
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

    // 060: "Admin" = the KYB-approved registrant, "Member" = joined via a
    // TeamMemberInvite. Only meaningful for Team accounts.
    public string TeamRole { get; set; } = "Admin";

    // 061: set when the owner proves control of the address (first
    // password change after approval, a verify link, or a reset link).
    public DateTimeOffset? EmailVerifiedAt { get; set; }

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

/// <summary>
/// One line within a RecurringOrderTemplate's saved order shape.
/// Deliberately the same field set as OrderService.OrderLineRequest
/// (Ordering namespace) — a template is converted 1:1 into that
/// request shape when CustomerOrderService.PlaceFromTemplateAsync
/// triggers a real order, so keeping the shapes aligned avoids a
/// lossy translation step.
/// </summary>
public record RecurringOrderTemplateLine(Guid MenuItemId, int Quantity, string? Notes);

/// <summary>
/// A saved, re-triggerable order shape for an Individual
/// CustomerAccount — "recurring" bookings per the product spec, for
/// customers who aren't part of a Team (which already has
/// MealPlanSchedule/MealOrder for this — 055). This record does NOT
/// place orders on its own: nothing in this codebase runs a background
/// job that would do that unattended (see CustomerOrderService's doc
/// comment on why that's a deliberate, not accidental, omission).
/// Placing from a template is an explicit action — the customer taps
/// "order this again" (or, later, a scheduled job could call the same
/// method) — that calls the same OrderService.PlaceOrderAsync as an
/// ordinary one-time checkout.
/// </summary>
public class CustomerRecurringOrderTemplate : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CustomerAccountId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public FulfillmentType FulfillmentType { get; set; }
    public List<RecurringOrderTemplateLine> LineItems { get; set; } = new();
    // Comma-separated weekday names — same representation as
    // MealPlanSchedule.ActiveDays for consistency across the two
    // "recurring" concepts in this schema.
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

/// <summary>
/// An invite an approved Team admin issues so more people can join the
/// same ContractEntity without separate KYB (060). Only the SHA-256 of
/// the token is stored. Kept separate from the root project's
/// EntityAccessLink on purpose — see 060 migration header.
/// </summary>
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

/// <summary>Single-use emailed token (061): password reset or email verification. Only the SHA-256 is stored.</summary>
public class CustomerAuthToken : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CustomerAccountId { get; set; }
    public string Purpose { get; set; } = string.Empty; // "PasswordReset" | "EmailVerify"
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A KYC/KYB document uploaded at registration (062). Bytes live in the DB, never at a public URL.</summary>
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
    public byte[] Content { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Per-tenant storefront branding, contact info and ordering switches (063). One row per tenant.</summary>
public class StorefrontSettings : IMustHaveTenant
{
    public Guid TenantId { get; set; }
    public string? Tagline { get; set; }
    public string? Description { get; set; }
    public string? LogoUrl { get; set; }
    public string? PrimaryColor { get; set; }
    public string? ContactPhone { get; set; }
    public string? ContactEmail { get; set; }
    public string? Address { get; set; }
    public string? OpeningHours { get; set; }
    public decimal MinOrderAmount { get; set; }
    public bool OrderingPaused { get; set; }
    public string? PausedMessage { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
