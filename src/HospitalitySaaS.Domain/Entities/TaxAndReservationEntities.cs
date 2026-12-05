namespace HospitalitySaaS.Domain.Entities;

// =====================================================================
// Tax rates — see 026_tax_rates.sql for scope (merchant-configured,
// NOT jurisdiction-aware).
// =====================================================================

public class TaxRate : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string? Category { get; set; }  // null = venue default
    public decimal RatePercentage { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }

    public Venue? Venue { get; set; }
}

// =====================================================================
// Reservations & waitlist
// =====================================================================

public enum ReservationStatus { PaymentPending, Requested, Confirmed, Seated, Completed, Cancelled, NoShow }

public class Reservation : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid? CustomerAccountId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerPhone { get; set; }
    public int PartySize { get; set; }
    public DateTimeOffset ReservationTime { get; set; }
    public ReservationStatus Status { get; set; } = ReservationStatus.Requested;
    public Guid? DiningTableId { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SeatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? ServicePackageId { get; set; }
    public string? ServicePackageSnapshotJson { get; set; }
    public decimal ServiceTotal { get; set; }
    public decimal DepositRequiredAmount { get; set; }
    public decimal DepositCollectedAmount { get; set; }
    public decimal NoShowFeeAmount { get; set; }
    public DateTimeOffset? PaymentHoldExpiresAt { get; set; }

    public Venue? Venue { get; set; }
    public DiningTable? DiningTable { get; set; }
}

public enum WaitlistStatus { Waiting, Notified, Seated, Cancelled, Expired }

public class WaitlistEntry : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerPhone { get; set; }
    public int PartySize { get; set; }
    public int? QuotedWaitMinutes { get; set; }
    public WaitlistStatus Status { get; set; } = WaitlistStatus.Waiting;
    public Guid? DiningTableId { get; set; }
    public DateTimeOffset JoinedAt { get; set; }
    public DateTimeOffset? NotifiedAt { get; set; }
    public DateTimeOffset? SeatedAt { get; set; }

    public Venue? Venue { get; set; }
    public DiningTable? DiningTable { get; set; }
}

// =====================================================================
// Saved reports — user-defined report configurations for quick access
// to frequently-run queries with pre-set parameters.
// =====================================================================

public enum ReportType
{
    SalesSummary,
    SalesByItem,
    LaborCost,
    LowStock,
    Custom,
    Pnl,
    SalesHourly,
    StaffPerformance,
    Kitchen,
    Comparison,
    Customers,
    CustomerLtv,
    InventoryValuation
}

public class SavedReport : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public ReportType ReportType { get; set; }
    public Guid? VenueId { get; set; }
    public string? Configuration { get; set; }  // JSON: filters, date ranges, etc.
    public DateTimeOffset CreatedAt { get; set; }

    public Venue? Venue { get; set; }
}
