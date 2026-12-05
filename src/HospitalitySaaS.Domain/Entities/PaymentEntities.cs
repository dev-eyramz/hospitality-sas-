namespace HospitalitySaaS.Domain.Entities;

public enum PaymentRecordStatus { Pending, Succeeded, Failed, Refunded, Cancelled }

public class Payment : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrderId { get; set; }
    public Guid? OrderSplitId { get; set; }
    public string Provider { get; set; } = "Stripe";
    public string? ProviderPaymentIntentId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string? PaymentMethod { get; set; }
    public string? VerificationReference { get; set; }
    public Guid? JournalEntryId { get; set; }
    public Guid? RefundJournalEntryId { get; set; }
    public string? RefundPaymentMethod { get; set; }
    public string? RefundReference { get; set; }
    public PaymentRecordStatus Status { get; set; } = PaymentRecordStatus.Pending;
    public string? FailureReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SucceededAt { get; set; }
    public DateTimeOffset? RefundedAt { get; set; }

    public Order? Order { get; set; }
    public OrderSplit? OrderSplit { get; set; }
}
