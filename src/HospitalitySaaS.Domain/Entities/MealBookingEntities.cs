namespace HospitalitySaaS.Domain.Entities;

/// <summary>
/// Contract entity types. CORPORATE = institution with staff members;
/// FAMILY = individual/family group.
/// </summary>
public enum ContractEntityType { Corporate, Family, Other }

/// <summary>
/// Billing modes for contract entities.
/// PREPAID = deposit funds first, orders deduct from balance.
/// POSTPAID = incur charges, invoiced at cycle end.
/// PAY_AS_YOU_EAT = pay at point of order.
/// </summary>
public enum BillingMode { Prepaid, Postpaid, PayAsYouEat }

/// <summary>
/// Allowance period for capping member spending.
/// </summary>
public enum AllowancePeriod { Daily, Weekly, Monthly }

/// <summary>
/// Contract entity — links a tenant (restaurant/caterer) to a client
/// that books meals. Either a corporate institution (staff meals)
/// a family/individual group, or another tenant-defined customer.
/// </summary>
public class ContractEntity : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? ContractMealPlanId { get; set; }
    public string Name { get; set; } = string.Empty;
    public ContractEntityType EntityType { get; set; } = ContractEntityType.Corporate;
    // Billing configuration
    public BillingMode BillingMode { get; set; } = BillingMode.Prepaid;
    public decimal CreditLimit { get; set; }
    public decimal CreditBalance { get; set; }
    public string Currency { get; set; } = string.Empty;
    public int? PayAsYouEatCollectionDays { get; set; }
    // Allowance caps per member
    public decimal AllowanceAmount { get; set; }
    public AllowancePeriod? AllowancePeriod { get; set; }
    public bool AllowExcessCopay { get; set; }
    // Cut-off configuration
    public int CutoffHoursBefore { get; set; }
    // Subscription settings
    public int? MealTimesPerWeek { get; set; }
    public int? MealTimesPerMonth { get; set; }
    public string ActiveDays { get; set; } = string.Empty;
    // Entity admin contact
    public string? AdminName { get; set; }
    public string? AdminEmail { get; set; }
    public string? AdminPhone { get; set; }
    public string? ContactAddress { get; set; }
    // Status
    public string Status { get; set; } = "ACTIVE"; // ACTIVE, SUSPENDED, EXPIRED
    // Metadata
    public Dictionary<string, object>? Metadata { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Navigation
    public List<EntityMember>? Members { get; set; }
    public List<CreditLedgerEntry>? LedgerEntries { get; set; }
    public List<EntityInvoice>? Invoices { get; set; }
    public ContractMealPlan? ContractMealPlan { get; set; }
}

public class MealPortalOtpChallenge : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ContractEntityId { get; set; }
    public Guid MemberId { get; set; }
    public Guid AccessLinkId { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string CodeHash { get; set; } = string.Empty;
    public string CodeSalt { get; set; } = string.Empty;
    public DateTimeOffset CodeExpiresAt { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public string? PortalTokenHash { get; set; }
    public DateTimeOffset? PortalTokenExpiresAt { get; set; }
    public DateTimeOffset? SubmissionUsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class EntityAdminAccessLink : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ContractEntityId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class EntityAdminOtpChallenge : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ContractEntityId { get; set; }
    public Guid AccessLinkId { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string CodeHash { get; set; } = string.Empty;
    public string CodeSalt { get; set; } = string.Empty;
    public DateTimeOffset CodeExpiresAt { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public string? SessionTokenHash { get; set; }
    public DateTimeOffset? SessionTokenExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Tenant-owned reusable terms for a corporate, institutional, or family meal contract.
/// Applying a plan copies its settings; later plan edits do not mutate existing contracts.
/// </summary>
public class ContractMealPlan : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public ContractEntityType EntityType { get; set; } = ContractEntityType.Corporate;
    public BillingMode BillingMode { get; set; } = BillingMode.Prepaid;
    public decimal CreditLimit { get; set; }
    public string Currency { get; set; } = string.Empty;
    public decimal AllowanceAmount { get; set; }
    public AllowancePeriod? AllowancePeriod { get; set; }
    public bool AllowExcessCopay { get; set; }
    public int CutoffHoursBefore { get; set; }
    public int? MealTimesPerWeek { get; set; }
    public int? MealTimesPerMonth { get; set; }
    public string ActiveDays { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public List<ContractEntity>? ContractEntities { get; set; }
}

public class EntityContractProposal : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ContractEntityId { get; set; }
    public string TermsJson { get; set; } = "{}";
    public string Status { get; set; } = "PENDING";
    public string? ReviewNote { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
}

/// <summary>
/// Individual person linked to a contract entity who can place orders.
/// For corporate: staff members. For family: family members.
/// </summary>
public class EntityMember : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid ContractEntityId { get; set; }
    public Guid TenantId { get; set; }
    // Identity
    public string? ExternalId { get; set; } // Employee ID or custom ID
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    // Corporate-specific
    public string? Department { get; set; }
    public string? ShiftPattern { get; set; }
    // Family-specific
    public string? Relationship { get; set; } // SELF, SPOUSE, CHILD, PARENT
    public string? AgeCategory { get; set; } // ADULT, CHILD, SENIOR
    // Status & limits
    public bool IsActive { get; set; } = true;
    public decimal? PersonalAllowanceAmount { get; set; }
    public AllowancePeriod? PersonalAllowancePeriod { get; set; }
    public int? PersonalMealCountLimit { get; set; }
    // Ordering token for link-based ordering
    public string? OrderingToken { get; set; }
    public DateTimeOffset? TokenExpiresAt { get; set; }
    // Metadata
    public Dictionary<string, object>? Metadata { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Navigation
    public ContractEntity? ContractEntity { get; set; }
    public MemberPreferences? Preferences { get; set; }
    public List<MealOrder>? Orders { get; set; }
}

/// <summary>
/// Dietary preferences for a member. Applied to every order unless
/// overridden at order time.
/// </summary>
public class MemberPreferences
{
    public Guid Id { get; set; }
    public Guid MemberId { get; set; }
    // Dietary flags
    public bool IsVegetarian { get; set; }
    public bool IsVegan { get; set; }
    public bool IsHalal { get; set; }
    // Level-based preferences
    public string SaltLevel { get; set; } = "NORMAL"; // NONE, LOW, NORMAL, EXTRA
    public string PepperLevel { get; set; } = "NORMAL"; // NONE, LOW, MEDIUM, HOT, EXTRA
    // Exclusions
    public bool NoOnions { get; set; }
    public bool NoGarlic { get; set; }
    public bool NoDairy { get; set; }
    public bool NoGluten { get; set; }
    public bool NoNuts { get; set; }
    // Extras
    public bool ExtraPortion { get; set; }
    // Free-form
    public string? Allergies { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Navigation
    public EntityMember? Member { get; set; }
}

/// <summary>
/// Meal plan schedule published by a tenant. Defines the menu matrix
/// available for specific date ranges, days, and meal types.
/// </summary>
public class MealPlanSchedule : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    // Date range
    public DateOnly ValidFrom { get; set; }
    public DateOnly ValidTo { get; set; }
    // Which days of the week
    public string ActiveDays { get; set; } = "MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY";
    // Meal type
    public string MealType { get; set; } = string.Empty;
    // Shift (optional, for corporate)
    public string? ShiftPattern { get; set; }
    // Menu items JSON: [{menu_item_id, name, price, description}]
    public List<ScheduleMenuItem>? MenuItems { get; set; }
    // Status
    public string Status { get; set; } = "DRAFT"; // DRAFT, PUBLISHED, ARCHIVED
    // Metadata
    public Dictionary<string, object>? Metadata { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class MealTypeOption : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A menu item within a meal plan schedule.
/// </summary>
public class ScheduleMenuItem
{
    public Guid? MenuItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string? Description { get; set; }
}

/// <summary>
/// Individual meal order placed by a member. Linked to the contract
/// entity for billing attribution.
/// </summary>
public class MealOrder : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ContractEntityId { get; set; }
    public Guid? JournalEntryId { get; set; }
    public Guid MemberId { get; set; }
    public Guid? TeamOrderRequestId { get; set; }
    // Order details
    public DateOnly MealDate { get; set; }
    public string MealType { get; set; } = string.Empty;
    public Guid? MenuItemId { get; set; }
    public string MenuItemName { get; set; } = string.Empty;
    public int Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal TotalPrice { get; set; }
    // Preferences at order time
    public Dictionary<string, object>? Preferences { get; set; }
    // Status
    public string Status { get; set; } = "PENDING";
    // PENDING, CONFIRMED, PREPARING, READY, SERVED, CANCELLED, NO_SHOW
    // Cut-off / fulfillment
    public DateTimeOffset? CutoffTime { get; set; }
    public DateTimeOffset? ServedAt { get; set; }
    public string? ServedBy { get; set; }
    // Financial allocation
    public decimal EntityCoveredAmount { get; set; }
    public decimal MemberCopayAmount { get; set; }
    // Cancellation
    public DateTimeOffset? CancelledAt { get; set; }
    public string? CancellationReason { get; set; }
    // Metadata
    public Dictionary<string, object>? Metadata { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Navigation
    public ContractEntity? ContractEntity { get; set; }
    public EntityMember? Member { get; set; }
}

public class TeamMealOrderRequest : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ContractEntityId { get; set; }
    public Guid MemberId { get; set; }
    public Guid RequestedByAccountId { get; set; }
    public DateOnly MealDate { get; set; }
    public string MealType { get; set; } = string.Empty;
    public Guid? MenuItemId { get; set; }
    public string MenuItemName { get; set; } = string.Empty;
    public int Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal TotalPrice { get; set; }
    public string Status { get; set; } = "AWAITING_APPROVAL";
    public Guid? ReviewedByAccountId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? RejectionReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Double-entry ledger transaction for contract entity finances.
/// Tracks deposits, top-ups, consumption debits, invoices, payments.
/// </summary>
public class CreditLedgerEntry
{
    public Guid Id { get; set; }
    public Guid ContractEntityId { get; set; }
    public Guid TenantId { get; set; }
    public Guid? JournalEntryId { get; set; }
    public string? PaymentMethod { get; set; }
    public DateTimeOffset? PaymentDueAt { get; set; }
    // Transaction type
    public string TransactionType { get; set; } = string.Empty;
    // DEPOSIT, TOP_UP, CONSUMPTION, INVOICE, PAYMENT, REFUND, ADJUSTMENT, EXPIRY
    // Amount (positive = credit in, negative = debit out)
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    // Running balance after this transaction
    public decimal RunningBalance { get; set; }
    // Reference to related entity
    public string? ReferenceType { get; set; } // ORDER, INVOICE, PAYMENT, MANUAL
    public Guid? ReferenceId { get; set; }
    // Description
    public string? Description { get; set; }
    // Who initiated
    public string InitiatedBy { get; set; } = "SYSTEM";
    public DateTimeOffset CreatedAt { get; set; }

    // Navigation
    public ContractEntity? ContractEntity { get; set; }
}

public class EntityCreditTopUpPayment : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ContractEntityId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string? ProviderPaymentIntentId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string Status { get; set; } = "PENDING";
    public string? FailureReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SucceededAt { get; set; }
}

/// <summary>
/// Records which meal orders were covered by an invoice, preventing duplicate billing.
/// </summary>
public class EntityInvoiceMealOrder : IMustHaveTenant
{
    public Guid TenantId { get; set; }
    public Guid InvoiceId { get; set; }
    public Guid MealOrderId { get; set; }

    public EntityInvoice? Invoice { get; set; }
    public MealOrder? MealOrder { get; set; }
}

/// <summary>
/// Shareable access link generated by entity admins for members
/// to place orders without needing an account.
/// </summary>
public class EntityAccessLink
{
    public Guid Id { get; set; }
    public Guid ContractEntityId { get; set; }
    public Guid TenantId { get; set; }
    // Link configuration
    public string Token { get; set; } = string.Empty;
    public string? Name { get; set; }
    // Validity
    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset ValidTo { get; set; }
    public int? MaxUses { get; set; }
    public int CurrentUses { get; set; }
    // Target settings
    public string? TargetShift { get; set; }
    public string AllowedMealTypes { get; set; } = string.Empty;
    // Status
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Navigation
    public ContractEntity? ContractEntity { get; set; }
}

/// <summary>
/// Invoice for a contract entity. Generated for postpaid billing
/// cycles or top-up requests.
/// </summary>
public class EntityInvoice
{
    public Guid Id { get; set; }
    public Guid ContractEntityId { get; set; }
    public Guid TenantId { get; set; }
    public Guid? JournalEntryId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    // Amount
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    // Period covered
    public DateOnly? PeriodFrom { get; set; }
    public DateOnly? PeriodTo { get; set; }
    // Line items JSON
    public List<InvoiceLineItem>? LineItems { get; set; }
    // Status
    public string Status { get; set; } = "PENDING"; // PENDING, PAID, OVERDUE, CANCELLED
    public DateOnly? DueDate { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    // Payment reference
    public string? PaymentReference { get; set; }
    // Metadata
    public Dictionary<string, object>? Metadata { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Navigation
    public ContractEntity? ContractEntity { get; set; }
    public List<EntityInvoiceMealOrder>? MealOrderLinks { get; set; }
}

public sealed class MealBookingFinanceSettings : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? CollectionAccountId { get; set; }
    public Guid? PrepaidLiabilityAccountId { get; set; }
    public Guid? ReceivableAccountId { get; set; }
    public Guid? MealRevenueAccountId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Line item within an entity invoice.
/// </summary>
public class InvoiceLineItem
{
    public string Description { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Total { get; set; }
}
