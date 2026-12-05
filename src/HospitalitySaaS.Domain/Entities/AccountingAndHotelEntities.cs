namespace HospitalitySaaS.Domain.Entities;

public class IsoCurrency
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string MinorUnits { get; set; } = string.Empty;
}

public class TenantFinanceSettings : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string BaseCurrencyCode { get; set; } = string.Empty;
    public string AccountingBasis { get; set; } = "Accrual";
    public short FiscalYearStartMonth { get; set; } = 1;
    public short FiscalYearStartDay { get; set; } = 1;
    public Guid? RealizedFxGainAccountId { get; set; }
    public Guid? RealizedFxLossAccountId { get; set; }
    public string PurchaseOrderReceiveFinanceMode { get; set; } = "Manual";
    public string VerifiedPaymentPostingMode { get; set; } = "AutoPost";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class TenantExchangeRate : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string SourceCurrencyCode { get; set; } = string.Empty;
    public string TargetCurrencyCode { get; set; } = string.Empty;
    public decimal Rate { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public string Status { get; set; } = "Draft";
    public string RateSource { get; set; } = "Manual";
    public Guid CreatedByUserId { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class AccountingPeriod : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? VenueId { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public string Status { get; set; } = "Open";
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedByUserId { get; set; }
    public DateTimeOffset? ReopenedAt { get; set; }
    public Guid? ReopenedByUserId { get; set; }
    public string? LastReopenReason { get; set; }
}

public class ChartOfAccount : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? VenueId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string AccountType { get; set; } = "Asset";
    public string NormalBalance { get; set; } = "Debit";
    public Guid? ParentId { get; set; }
    public bool IsActive { get; set; } = true;
}

public class JournalEntry : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? VenueId { get; set; }
    public DateOnly JournalDate { get; set; }
    public string SourceType { get; set; } = string.Empty;
    public Guid? SourceId { get; set; }
    public string? Description { get; set; }
    public string Status { get; set; } = "Draft";
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
    public string? CurrencyCode { get; set; }
    public Guid? ReversalOfId { get; set; }
}

public class JournalLine : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid JournalEntryId { get; set; }
    public Guid AccountId { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string? Memo { get; set; }
    public string? TransactionCurrencyCode { get; set; }
    public decimal? TransactionAmount { get; set; }
}

public class ArInvoice : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? VenueId { get; set; }
    public Guid? CustomerId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    public decimal Subtotal { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public decimal Balance { get; set; }
    public DateOnly? DueDate { get; set; }
    public string Status { get; set; } = "Open";
    public DateTimeOffset IssuedAt { get; set; }
    public DateOnly InvoiceDate { get; set; }
    public string? AccountingBasis { get; set; }
    public decimal? InvoiceFxRate { get; set; }
    public decimal? BaseTotal { get; set; }
    public decimal? BaseBalance { get; set; }
    public Guid? ReceivableAccountId { get; set; }
    public Guid? RevenueAccountId { get; set; }
    public Guid? TaxAccountId { get; set; }
    public Guid? JournalEntryId { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
    public string? Memo { get; set; }
}

public class ApInvoice : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? VenueId { get; set; }
    public Guid? SupplierId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public decimal Subtotal { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public decimal Balance { get; set; }
    public DateOnly? DueDate { get; set; }
    public string Status { get; set; } = "Open";
    public DateTimeOffset IssuedAt { get; set; }
    public DateOnly InvoiceDate { get; set; }
    public string? AccountingBasis { get; set; }
    public decimal? InvoiceFxRate { get; set; }
    public decimal? BaseTotal { get; set; }
    public decimal? BaseBalance { get; set; }
    public Guid? PayableAccountId { get; set; }
    public Guid? ExpenseAccountId { get; set; }
    public Guid? TaxAccountId { get; set; }
    public Guid? JournalEntryId { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
    public string? Memo { get; set; }
}

public class ArReceipt : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InvoiceId { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public string? PaymentMethod { get; set; }
    public string? Reference { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public Guid? BankAccountId { get; set; }
    public decimal? SettlementAmount { get; set; }
    public string? SettlementCurrencyCode { get; set; }
    public decimal? SettlementFxRate { get; set; }
    public decimal? InvoiceSettlementFxRate { get; set; }
    public decimal? BaseAmount { get; set; }
    public decimal? CarryingBaseAmount { get; set; }
    public Guid? JournalEntryId { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
}

public class ApPayment : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InvoiceId { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public string? PaymentMethod { get; set; }
    public string? Reference { get; set; }
    public DateTimeOffset PaidAt { get; set; }
    public Guid? BankAccountId { get; set; }
    public decimal? SettlementAmount { get; set; }
    public string? SettlementCurrencyCode { get; set; }
    public decimal? SettlementFxRate { get; set; }
    public decimal? InvoiceSettlementFxRate { get; set; }
    public decimal? BaseAmount { get; set; }
    public decimal? CarryingBaseAmount { get; set; }
    public Guid? JournalEntryId { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
}

public class BankAccount : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? VenueId { get; set; }
    public Guid? GlAccountId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? AccountNumberMask { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public decimal OpeningBalance { get; set; }
    public bool IsActive { get; set; } = true;
}

public class BankTransaction : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BankAccountId { get; set; }
    public DateOnly TransactionDate { get; set; }
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public string? ExternalReference { get; set; }
    public Guid? MatchedJournalLineId { get; set; }
    public DateTimeOffset? ReconciledAt { get; set; }
    public Guid IdempotencyKey { get; set; }
    public Guid? ReconciliationId { get; set; }
}

public class BankReconciliation : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BankAccountId { get; set; }
    public DateOnly StatementFrom { get; set; }
    public DateOnly StatementTo { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal ClosingBalance { get; set; }
    public string Status { get; set; } = "Draft";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public Guid? CompletedByUserId { get; set; }
}

public class RoomType : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal BaseRate { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public int Capacity { get; set; }
    /// <summary>
    /// Percentage of physical room inventory that can be sold beyond capacity (0-100).
    /// Overbooked reservations are created unassigned and must be assigned a room before check-in.
    /// </summary>
    public int OverbookingLimitPercent { get; set; }
    public string AmenitiesJson { get; set; } = "[]";
    public bool IsActive { get; set; } = true;
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
}

public class HotelRoom : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid RoomTypeId { get; set; }
    public string RoomNumber { get; set; } = string.Empty;
    public string? Floor { get; set; }
    public string Status { get; set; } = "OutOfService";
    public string FeaturesJson { get; set; } = "[]";
    public string? PhotoUrl { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
}

public class HotelGuest : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? CustomerAccountId { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? IdentityDocumentType { get; set; }
    public string? IdentityDocumentLast4 { get; set; }
    public string? Nationality { get; set; }
    public string PreferencesJson { get; set; } = "{}";
    public Guid? CorporateAccountId { get; set; }
    public Guid? MergedIntoGuestId { get; set; }
    public DateTimeOffset? MergedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
}

public class HotelCorporateAccount : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? BillingEmail { get; set; }
    public Guid? CustomerId { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class HotelReservationGroup : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid? OrganizerGuestId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public Guid IdempotencyKey { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

public class HotelReservation : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid GuestId { get; set; }
    public Guid? ReservationGroupId { get; set; }
    public Guid? RoomId { get; set; }
    /// <summary>
    /// Captures the reserved room type, including unassigned overbooked reservations.
    /// </summary>
    public Guid? RoomTypeId { get; set; }
    public string Status { get; set; } = "Reserved";
    public DateOnly CheckIn { get; set; }
    public DateOnly CheckOut { get; set; }
    public int Adults { get; set; } = 1;
    public int Children { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public decimal RoomRate { get; set; }
    public Guid? RatePlanId { get; set; }
    public string? RateSnapshotJson { get; set; }
    public string? DepositPolicySnapshotJson { get; set; }
    public string? CancellationPolicySnapshotJson { get; set; }
    public decimal DepositRequiredAmount { get; set; }
    public decimal DepositCollectedAmount { get; set; }
    public DateOnly? DepositDueDate { get; set; }
    public DateTimeOffset? PaymentHoldExpiresAt { get; set; }
    public decimal CancellationFeeAmount { get; set; }
    public decimal Balance { get; set; }
    public DateTimeOffset? CheckedInAt { get; set; }
    public DateTimeOffset? CheckedOutAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public DateTimeOffset? NoShowAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class GuestFolio : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ReservationId { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public decimal Balance { get; set; }
    public string Status { get; set; } = "Open";
}

public class HotelFolioWindow : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FolioId { get; set; }
    public int WindowNumber { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
}

public class HotelFolioTransfer : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FolioId { get; set; }
    public Guid ChargeId { get; set; }
    public Guid FromWindowId { get; set; }
    public Guid ToWindowId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid IdempotencyKey { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public DateTimeOffset TransferredAt { get; set; }
}

public class HotelFolioRefund : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FolioId { get; set; }
    public Guid PaymentId { get; set; }
    public decimal Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid JournalEntryId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

public class HotelFolioDepositApplication : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FolioId { get; set; }
    public Guid PaymentId { get; set; }
    public decimal Amount { get; set; }
    public Guid JournalEntryId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public DateTimeOffset AppliedAt { get; set; }
}

public class HotelFolioAdjustmentRequest : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FolioId { get; set; }
    public string ActionType { get; set; } = string.Empty;
    public Guid? FolioWindowId { get; set; }
    public Guid? ChargeCodeId { get; set; }
    public Guid? ChargeId { get; set; }
    public decimal Amount { get; set; }
    public string Description { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending";
    public Guid RequestedByUserId { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public string? DecisionReason { get; set; }
    public Guid? PostedChargeId { get; set; }
    public Guid? JournalEntryId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

public class HotelFolioSettlement : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FolioId { get; set; }
    public string SettlementType { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public Guid? ArInvoiceId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public DateTimeOffset SettledAt { get; set; }
}

public class FolioCharge : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FolioId { get; set; }
    public Guid FolioWindowId { get; set; }
    public Guid? ChargeCodeId { get; set; }
    public Guid? JournalEntryId { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public DateOnly? BusinessDate { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ChargeType { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTimeOffset PostedAt { get; set; }
    public string? AdjustmentReason { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public string? VoidReason { get; set; }
}

public class FolioPayment : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FolioId { get; set; }
    public Guid FolioWindowId { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public string PaymentMethod { get; set; } = string.Empty;
    public string Status { get; set; } = "Posted";
    public Guid? JournalEntryId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public bool IsDeposit { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public string? VoidReason { get; set; }
}

public class HotelNightAudit : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public DateOnly BusinessDate { get; set; }
    public string Status { get; set; } = "Open";
    public Guid? JournalEntryId { get; set; }
    public string? ReportSnapshotJson { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedByUserId { get; set; }
}

public class HotelRatePlan : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    public string? CancellationPolicyJson { get; set; }
    public string? DepositPolicyJson { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public class HotelSeasonalRate : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid RatePlanId { get; set; }
    public Guid RoomTypeId { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly EffectiveTo { get; set; }
    public decimal NightlyRate { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public int MinimumNights { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
}

public enum HotelChargeCategory { RoomRevenue, Tax, ServiceCharge, OtherRevenue, DepositLiability }
public enum HotelChargeRuleType { Tax, ServiceCharge }
public enum HotelChargeCalculationType { Percentage, FixedPerNight }
public enum HotelChargeCalculationBasis { RoomRevenue, PrecedingCharges }

public class HotelChargeCode : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid GlAccountId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public HotelChargeCategory Category { get; set; }
    public bool IsTaxable { get; set; }
    public bool RequiresApprovalForAdjustment { get; set; }
    public bool IsActive { get; set; } = true;
}

public class HotelDepositAccountingMapping : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid AssetAccountId { get; set; }
    public Guid DepositLiabilityChargeCodeId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class HotelChargeRule : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid ChargeCodeId { get; set; }
    public HotelChargeRuleType RuleType { get; set; }
    public HotelChargeCalculationType CalculationType { get; set; }
    public HotelChargeCalculationBasis CalculationBasis { get; set; }
    public decimal Rate { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public bool IsInclusive { get; set; }
    public bool IsActive { get; set; } = true;
    public int Sequence { get; set; }
}

public class HousekeepingTask : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid RoomId { get; set; }
    public string Status { get; set; } = "Pending";
    public Guid? AssignedTo { get; set; }
    public string Priority { get; set; } = "Normal";
    public DateTimeOffset? DueAt { get; set; }
    public Guid? SourceReservationId { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public Guid? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
}
