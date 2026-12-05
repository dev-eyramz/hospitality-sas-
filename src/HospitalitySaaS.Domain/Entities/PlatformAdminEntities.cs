namespace HospitalitySaaS.Domain.Entities;

/// <summary>
/// Login identity for the people who run this SaaS (Anthropic-of-this-
/// analogy: the platform owner), not a tenant's staff. Deliberately
/// does NOT implement IMustHaveTenant — there is no tenant to scope
/// this to, and it must never be reachable through the tenant-filtered
/// query pipeline. See 031_platform_admin_backoffice.sql for why this
/// is a separate table rather than another UserRole value.
///
/// No self-registration endpoint exists for this entity by design.
/// The first account requires a one-time operator secret through the
/// platform-admin bootstrap endpoint; later accounts require an
/// authenticated platform admin.
/// </summary>
public static class PlatformAdminRoles
{
    public const string SuperAdmin = "SuperAdmin";
    public const string Admin = "Admin";
    public const string SupportViewer = "SupportViewer";

    public static readonly string[] All = [SuperAdmin, Admin, SupportViewer];

    public static bool IsValid(string? role) =>
        All.Contains(role, StringComparer.Ordinal);

    public static string Normalize(string? role) =>
        IsValid(role) ? role! : SuperAdmin;
}

public class PlatformAdmin
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Role { get; set; } = PlatformAdminRoles.SuperAdmin;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? LastLoginAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class PlatformAdminRefreshToken
{
    public Guid Id { get; set; }
    public Guid PlatformAdminId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedByTokenId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Backs the tenant_feature_flags table from
/// 008_tenant_lifecycle_and_feature_flags.sql, which existed with no
/// domain entity or application code until this round — the DB table
/// was there but nothing in the app could read or write it. Checked
/// at the application layer (feature gating), not RLS — see that
/// migration's doc comment.
/// </summary>
public class TenantFeatureFlag
{
    public Guid TenantId { get; set; }
    public string FeatureKey { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; }
}

public enum PaymentGatewayProvider { Eganow, Hubtel, Paystack }

/// <summary>
/// Backs tenant_payment_gateway_configs from
/// 033_tenant_payment_gateway_configs.sql — the platform admin's
/// per-tenant "wire this tenant to Eganow/Hubtel/Paystack" screen.
/// Not RLS-scoped, same reasoning as TenantFeatureFlag above; read by
/// PaymentGatewayFactory (see Infrastructure/Payments), never
/// directly by tenant-scoped request code. ApiPassword/XAuth are
/// plaintext at rest today — see the migration's SECURITY NOTE — so
/// nothing outside PlatformAdminPaymentGatewayService and
/// PaymentGatewayFactory should ever load this entity.
/// </summary>
public class TenantPaymentGatewayConfig
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public PaymentGatewayProvider Provider { get; set; }
    /// <summary>collection credentials or separate third-party payment credentials.</summary>
    public string ConfigurationPurpose { get; set; } = "collection";
    /// <summary>
    /// Disambiguates multiple credential sets for the same
    /// (tenant, provider) — e.g. Eganow's separate per-service
    /// credentials ("USD 3DS" vs "CEDI 3DS"). '' for providers with
    /// one account-wide credential. See the migration's doc comment.
    /// </summary>
    public string ServiceLabel { get; set; } = string.Empty;
    public string? ApiBaseUrl { get; set; }
    public string? ApiUsername { get; set; }
    public string? ApiPassword { get; set; }
    public string? XAuth { get; set; }
    public string? WebhookUrl { get; set; }
    /// <summary>
    /// Payout account credentials. Eganow uses separate accounts for
    /// collections (credits) and payouts (debits). When these are NULL,
    /// the gateway falls back to the main credentials (same account).
    /// </summary>
    public string? PayoutApiUsername { get; set; }
    public string? PayoutApiPassword { get; set; }
    public string? PayoutXAuth { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsThirdPartyPaymentActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Backs tenant_integration_configs from
/// 052_tenant_integration_configs.sql — per-tenant pluggable
/// integration configuration (email, SMS, maps, webhooks, etc.).
/// Not RLS-scoped, same reasoning as TenantPaymentGatewayConfig:
/// written exclusively by the platform-admin back office and read by
/// integration factories, never queried directly off a request-scoped
/// app_user connection. config_json may contain secrets (API keys,
/// passwords, tokens) — see the migration's SECURITY NOTE.
/// </summary>
public class TenantIntegrationConfig
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    /// <summary>
    /// Category of integration: 'Email', 'Sms', 'Map', 'Webhook', etc.
    /// </summary>
    public string IntegrationType { get; set; } = string.Empty;
    /// <summary>
    /// Specific provider within the type: 'SMTP', 'SendGrid', 'Twilio',
    /// 'GoogleMaps', etc.
    /// </summary>
    public string Provider { get; set; } = string.Empty;
    /// <summary>
    /// Flexible JSON holding provider-specific key-value config
    /// (host, port, api_key, from_address, etc.). Schema varies by
    /// (integration_type, provider) — validated at the application
    /// layer, not the DB layer.
    /// </summary>
    public string ConfigJson { get; set; } = "{}";
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Platform subscription plans — pricing, free access, and trial settings
/// managed by platform admin and selected by tenants.
/// Backs platform_subscription_plans from 053.
/// </summary>
public class PlatformSubscriptionPlan
{
    public Guid Id { get; set; }
    public string PlanKey { get; set; } = string.Empty;  // 'starter', 'professional', 'enterprise'
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal? MonthlyPrice { get; set; }
    public decimal? AnnualPrice { get; set; }
    public string PlanType { get; set; } = "paid";
    public int? TrialDays { get; set; }
    public string DiscountType { get; set; } = "none";
    public decimal? DiscountValue { get; set; }
    public string Currency { get; set; } = string.Empty;
    public int? MaxVenues { get; set; }
    public int? MaxStaff { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Tenant's active subscription — tracks plan, billing cycle, payment
/// status, and next renewal date. Each tenant has at most one active
/// subscription. Backs tenant_subscriptions from 053.
/// </summary>
public class TenantSubscription
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PlanId { get; set; }
    /// <summary>pending, active, trialing, payment_failed, past_due, cancelled, expired</summary>
    public string Status { get; set; } = "pending";
    /// <summary>monthly, annual</summary>
    public string BillingCycle { get; set; } = "monthly";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "GHS";
    public DateTimeOffset CurrentPeriodStart { get; set; }
    public DateTimeOffset CurrentPeriodEnd { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public bool CancelAtPeriodEnd { get; set; }
    public Guid? PendingPlanId { get; set; }
    public string? PendingBillingCycle { get; set; }
    public DateTimeOffset? LastPaymentAt { get; set; }
    public string? LastPaymentReference { get; set; }
    public DateTimeOffset? TrialStartedAt { get; set; }
    public DateTimeOffset? NextPaymentAttempt { get; set; }
    public bool AutoRenew { get; set; }
    /// <summary>Tenant's payment method: mobile_money, card, etc.</summary>
    public string? TenantPaymentMethod { get; set; }
    public string? TenantPaymentPhone { get; set; }
    public string? TenantPaymentNetwork { get; set; }
    public string? TenantPaymentEmail { get; set; }
    public string? TenantPaymentReturnUrl { get; set; }
    public string Metadata { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public bool HasPaidActivePeriodAt(DateTimeOffset instant) =>
        string.Equals(Status, "active", StringComparison.OrdinalIgnoreCase)
        && LastPaymentAt.HasValue
        && CurrentPeriodStart <= instant
        && CurrentPeriodEnd > instant;

    public bool HasFreePlanAccessAt(DateTimeOffset instant) =>
        string.Equals(Status, "active", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Plan?.PlanType, "free", StringComparison.OrdinalIgnoreCase)
        && Amount == 0
        && CurrentPeriodStart <= instant;

    public bool HasZeroCostActivePeriodAt(DateTimeOffset instant) =>
        string.Equals(Status, "active", StringComparison.OrdinalIgnoreCase)
        && Amount == 0
        && CurrentPeriodStart <= instant
        && CurrentPeriodEnd > instant;

    public bool HasTrialAccessAt(DateTimeOffset instant) =>
        string.Equals(Status, "trialing", StringComparison.OrdinalIgnoreCase)
        && TrialStartedAt.HasValue
        && CurrentPeriodStart <= instant
        && CurrentPeriodEnd > instant;

    public bool HasEntitledPeriodAt(DateTimeOffset instant) =>
        HasPaidActivePeriodAt(instant)
        || HasFreePlanAccessAt(instant)
        || HasZeroCostActivePeriodAt(instant)
        || HasTrialAccessAt(instant);

    // Navigation
    public PlatformSubscriptionPlan? Plan { get; set; }
    public PlatformSubscriptionPlan? PendingPlan { get; set; }
}

/// <summary>
/// Invoice record for each subscription charge attempt. Backs
/// platform_subscription_invoices from 053.
/// </summary>
public class PlatformSubscriptionInvoice
{
    public Guid Id { get; set; }
    public Guid SubscriptionId { get; set; }
    public Guid TenantId { get; set; }
    public string Purpose { get; set; } = "initial";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "GHS";
    /// <summary>pending, paid, failed, refunded</summary>
    public string Status { get; set; } = "pending";
    public string Provider { get; set; } = "eganow";
    public Guid? GatewayConfigId { get; set; }
    public string? PaymentReference { get; set; }
    public string? ProviderReference { get; set; }
    public string? PaymentMethod { get; set; }
    public string? PaymentPhone { get; set; }
    public string? PaymentNetwork { get; set; }
    public string? FailureReason { get; set; }
    public string? ManualReconciledBy { get; set; }
    public DateTimeOffset? ManualReconciledAt { get; set; }
    public string? ManualReconciliationReference { get; set; }
    public DateTimeOffset DueDate { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Navigation
    public TenantSubscription? Subscription { get; set; }
}

/// <summary>
/// Platform owner's payment-provider credentials and billing policy.
/// Beneficiary and settlement settings are stored independently.
/// </summary>
public class PlatformBillingConfig
{
    public Guid Id { get; set; }
    public string ConfigKey { get; set; } = "eganow_platform";
    public string Provider { get; set; } = "eganow";
    public string? ApiBaseUrl { get; set; }
    public string ApiUsername { get; set; } = string.Empty;
    public string ApiPassword { get; set; } = string.Empty;
    public string MerchantCode { get; set; } = string.Empty;
    public string? PayoutApiUsername { get; set; }
    public string? PayoutApiPassword { get; set; }
    public string? PayoutXAuth { get; set; }
    // Legacy beneficiary fields; new settlement settings live in PlatformSettlementConfig.
    public string? PayoutPartnerCode { get; set; }
    public string? PayoutAccountType { get; set; }
    public string? PayoutAccountName { get; set; }
    public string? PayoutAccountNumberProtected { get; set; }
    public string SettlementMode { get; set; } = "accumulate";
    public string? WebhookUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public bool StrictModuleEntitlementEnforcement { get; set; } = false;
    public string EntitlementUiMode { get; set; } = "hide"; // hide | lock
    public string UsageBillingMode { get; set; } = "tracked_only"; // tracked_only | bill_overage
    public bool PublicStorefrontBypass { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class PlatformSettlementConfig
{
    public string ConfigKey { get; set; } = "default";
    public string? PayoutPartnerCode { get; set; }
    public string? PayoutPartnerName { get; set; }
    public string? PayoutAccountType { get; set; }
    public string? PayoutAccountName { get; set; }
    public string? PayoutAccountNumberProtected { get; set; }
    public string SettlementMode { get; set; } = "accumulate";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Tracks a tenant's collection and payout account balances as
/// last-synced from the provider. Eganow uses two separate accounts:
///   - Collection Account: where incoming payments (Card + MOMO) land
///   - Payout Account: where outgoing payments (MOMO + Bank) are debited
/// Before a payout/refund, funds must be internally transferred from
/// collection to payout.
/// </summary>
public class TenantPaymentAccount
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Provider { get; set; } = "eganow";
    // Collection account (credits: Card + MOMO incoming payments)
    public string? CollectionAccountId { get; set; }
    public decimal CollectionBalance { get; set; }
    public decimal? CollectionAvailableBalance { get; set; }
    public string CollectionCurrency { get; set; } = "GHS";
    // Payout account (debits: MOMO + Bank outgoing payments/refunds)
    public string? PayoutAccountId { get; set; }
    public decimal PayoutBalance { get; set; }
    public decimal? PayoutAvailableBalance { get; set; }
    public string PayoutCurrency { get; set; } = "GHS";
    public string? PayoutPartnerCode { get; set; }
    public string? PayoutAccountType { get; set; }
    public string? PayoutAccountName { get; set; }
    public string? PayoutAccountNumberProtected { get; set; }
    public string SettlementMode { get; set; } = "accumulate";
    public bool SettlementAdminApproved { get; set; }
    // Link to the gateway config that has payout credentials
    public Guid? PayoutGatewayConfigId { get; set; }
    // Sync tracking
    public DateTimeOffset? LastSyncedAt { get; set; }
    // Metadata
    public Dictionary<string, object>? Metadata { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class TenantPaymentBeneficiary : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? StaffMemberId { get; set; }
    public string Category { get; set; } = "other";
    public string Label { get; set; } = string.Empty;
    public string Provider { get; set; } = "eganow";
    public string PaypartnerCode { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string AccountNumberProtected { get; set; } = string.Empty;
    public string AccountNumberMasked { get; set; } = string.Empty;
    public string Currency { get; set; } = "GHS";
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class TenantPaymentAccountMapping : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CollectionAssetAccountId { get; set; }
    public Guid CollectionCounterAccountId { get; set; }
    public Guid PayoutAssetAccountId { get; set; }
    public Guid PayoutCounterAccountId { get; set; }
    public Guid RefundAccountId { get; set; }
    public Guid ProviderFeeExpenseAccountId { get; set; }
    public Guid? SalesRevenueAccountId { get; set; }
    public Guid? SalesTaxLiabilityAccountId { get; set; }
    public Guid? TipsPayableAccountId { get; set; }
    public Guid? SalesDiscountAccountId { get; set; }
    public Guid? InventoryAssetAccountId { get; set; }
    public Guid? CostOfGoodsSoldAccountId { get; set; }
    public Guid? CashTenderAccountId { get; set; }
    public Guid? BankTenderAccountId { get; set; }
    public Guid? ReservationDepositLiabilityAccountId { get; set; }
    public Guid? GiftCardLiabilityAccountId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class TenantPaymentSettlement : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PaymentId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "GHS";
    public string Status { get; set; } = "transfer_started";
    public string? TransferReference { get; set; }
    public Guid? PayoutId { get; set; }
    public string? FailureReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class PlatformPaymentPayout
{
    public Guid Id { get; set; }
    public Guid IdempotencyKey { get; set; }
    public Guid? SourceInvoiceId { get; set; }
    public Guid? SourceTenantId { get; set; }
    public string TransactionId { get; set; } = string.Empty;
    public string Provider { get; set; } = "eganow";
    public string? ProviderReference { get; set; }
    public string? EganowReferenceNo { get; set; }
    public string PaypartnerCode { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string AccountNumberMasked { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "GHS";
    public string? Narration { get; set; }
    public string Status { get; set; } = "pending";
    public string? FailureReason { get; set; }
    public string InitiatedBy { get; set; } = "automatic";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public class PlatformAccountTransfer
{
    public Guid Id { get; set; }
    public Guid? SourceInvoiceId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "GHS";
    public string? ProviderReference { get; set; }
    public string Status { get; set; } = "pending";
    public string? FailureReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class TenantPaymentPayout : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? GatewayConfigId { get; set; }
    public Guid? VenueId { get; set; }
    public Guid? BeneficiaryId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public string TransactionId { get; set; } = string.Empty;
    public string Provider { get; set; } = "eganow";
    public string? ProviderReference { get; set; }
    public string? EganowReferenceNo { get; set; }
    public string PaypartnerCode { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string AccountNumberMasked { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "GHS";
    public string? Narration { get; set; }
    public string Status { get; set; } = "pending";
    public string? FailureReason { get; set; }
    public string InitiatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>
/// Audit trail for every internal transfer from collection to payout
/// account. Required before payouts/refunds can succeed.
/// </summary>
public class TenantAccountTransfer
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "GHS";
    // Transfer details
    public string FromAccountType { get; set; } = "collection";
    public string ToAccountType { get; set; } = "payout";
    public string? ProviderReference { get; set; }
    public string Status { get; set; } = "pending"; // pending, completed, failed
    public string? FailureReason { get; set; }
    // Who initiated: 'tenant' (self-service) or 'platform' (admin)
    public string InitiatedBy { get; set; } = "tenant";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Billable platform module/catalog item. Stable module keys are used for
/// entitlement enforcement and reporting.
/// </summary>
public class PlatformModule
{
    public Guid Id { get; set; }
    public string ModuleKey { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Category { get; set; } = "core";
    public bool IsAddon { get; set; } = true;
    public decimal? DefaultMonthlyPrice { get; set; }
    public decimal? DefaultAnnualPrice { get; set; }
    public string Currency { get; set; } = "GHS";
    public string? UsageUnit { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public string Metadata { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Vertical sales bundle template.</summary>
public class PlatformBundle
{
    public Guid Id { get; set; }
    public string BundleKey { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public string Metadata { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class PlatformPlanBundle
{
    public Guid PlanId { get; set; }
    public Guid BundleId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Module included in a bundle template.</summary>
public class PlatformBundleModule
{
    public Guid BundleId { get; set; }
    public Guid ModuleId { get; set; }
    public bool IncludedByDefault { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Module entitlement included by a base subscription plan.</summary>
public class PlatformPlanModuleEntitlement
{
    public Guid PlanId { get; set; }
    public Guid ModuleId { get; set; }
    public string EntitlementSource { get; set; } = "included";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Tenant-specific module add-on/explicit entitlement record.</summary>
public class TenantModuleSubscription
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ModuleId { get; set; }
    public string Status { get; set; } = "active";
    public string Source { get; set; } = "addon";
    public string? BillingCycle { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "GHS";
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string Metadata { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public PlatformModule? Module { get; set; }
}

public class TenantModuleAddonRequest
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ModuleId { get; set; }
    public string? Reason { get; set; }
    public string Status { get; set; } = "pending";
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public PlatformModule? Module { get; set; }
}

/// <summary>Usage meter definition (tracked/reported; not auto-charged in this pass).</summary>
public class PlatformUsageMeterDefinition
{
    public Guid Id { get; set; }
    public string MeterKey { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? ModuleKey { get; set; }
    public string Unit { get; set; } = string.Empty;
    public string Aggregation { get; set; } = "sum";
    public bool IsActive { get; set; } = true;
    public string Metadata { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Raw usage record for reporting/aggregation.</summary>
public class TenantUsageRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string MeterKey { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? PeriodStart { get; set; }
    public DateTimeOffset? PeriodEnd { get; set; }
    public string? SourceType { get; set; }
    public string? SourceId { get; set; }
    public string Metadata { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Aggregated usage per tenant/meter/period for fast reporting.</summary>
public class TenantUsagePeriodAggregate
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string MeterKey { get; set; } = string.Empty;
    public DateTimeOffset PeriodStart { get; set; }
    public DateTimeOffset PeriodEnd { get; set; }
    public decimal Quantity { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Invoice line item for base/add-on/usage reporting lines.</summary>
public class PlatformSubscriptionInvoiceLine
{
    public Guid Id { get; set; }
    public Guid InvoiceId { get; set; }
    public string LineType { get; set; } = "base_plan";
    public string? ModuleKey { get; set; }
    public string? MeterKey { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; } = 1;
    public decimal UnitAmount { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "GHS";
    public bool IsBillable { get; set; } = true;
    public string Metadata { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}
