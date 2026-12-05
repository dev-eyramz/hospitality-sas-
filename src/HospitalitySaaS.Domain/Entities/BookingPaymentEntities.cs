namespace HospitalitySaaS.Domain.Entities;

public sealed class TenantBookingPaymentSettings : IMustHaveTenant
{
    public Guid TenantId { get; set; }
    public bool TableDepositEnabled { get; set; }
    public string TableDepositCalculationType { get; set; } = "Percentage";
    public decimal TableDepositValue { get; set; } = 50m;
    public string TableNoShowFeeCalculationType { get; set; } = "Percentage";
    public decimal TableNoShowFeeValue { get; set; } = 50m;
    public int PaymentHoldMinutes { get; set; } = 15;
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ReservationServicePackage : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public string PricingBasis { get; set; } = "PerGuest";
    public string CurrencyCode { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ReservationServicePackageItem : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PackageId { get; set; }
    public Guid MenuItemId { get; set; }
    public int Quantity { get; set; }
    public string QuantityBasis { get; set; } = "PerGuest";
}

public enum BookingPaymentType { TableReservation, HotelReservation }
public enum BookingPaymentAttemptStatus { Pending, Succeeded, Failed, Expired, RefundPending, Refunded, ManualRefundDue }

public sealed class BookingPaymentAttempt : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public BookingPaymentType BookingType { get; set; }
    public Guid? ReservationId { get; set; }
    public Guid? HotelReservationId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string? ProviderPaymentIntentId { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string? PartnerCode { get; set; }
    public string? AccountNumberProtected { get; set; }
    public string? AccountName { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public BookingPaymentAttemptStatus Status { get; set; } = BookingPaymentAttemptStatus.Pending;
    public string? FailureReason { get; set; }
    public DateTimeOffset HoldExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SucceededAt { get; set; }
    public decimal NoShowFeeAmount { get; set; }
    public decimal RefundAmount { get; set; }
    public string? RefundReference { get; set; }
    public string? RefundFailureReason { get; set; }
    public DateTimeOffset? RefundedAt { get; set; }
    public Guid? JournalEntryId { get; set; }
    public Guid? RefundJournalEntryId { get; set; }
    public Guid? NoShowFeeJournalEntryId { get; set; }
    public Guid? SettlementJournalEntryId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
