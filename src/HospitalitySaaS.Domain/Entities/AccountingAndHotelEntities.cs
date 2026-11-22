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
}

public class ArInvoice : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? VenueId { get; set; }
    public Guid? CustomerId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = "USD";
    public decimal Subtotal { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public decimal Balance { get; set; }
    public DateOnly? DueDate { get; set; }
    public string Status { get; set; } = "Open";
    public DateTimeOffset IssuedAt { get; set; }
}

public class ApInvoice : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? VenueId { get; set; }
    public Guid? SupplierId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public decimal Subtotal { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public decimal Balance { get; set; }
    public DateOnly? DueDate { get; set; }
    public string Status { get; set; } = "Open";
    public DateTimeOffset IssuedAt { get; set; }
}

public class RoomType : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal BaseRate { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public int Capacity { get; set; }
    public bool IsActive { get; set; } = true;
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
}

public class HotelGuest : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? IdentityDocumentType { get; set; }
    public string? IdentityDocumentLast4 { get; set; }
    public string? Nationality { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class HotelReservation : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid GuestId { get; set; }
    public Guid? RoomId { get; set; }
    public string Status { get; set; } = "Reserved";
    public DateOnly CheckIn { get; set; }
    public DateOnly CheckOut { get; set; }
    public int Adults { get; set; } = 1;
    public int Children { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public decimal RoomRate { get; set; }
    public decimal Balance { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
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
    public DateTimeOffset? CompletedAt { get; set; }
}
