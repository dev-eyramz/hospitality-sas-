namespace HospitalitySaaS.Domain.Entities;

public interface IMustHaveTenant
{
    Guid TenantId { get; set; }
}

public class Tenant
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Subdomain { get; set; } = string.Empty;
    public string? VenueTypeDefault { get; set; }
    public string Status { get; set; } = "active";
    public DateTimeOffset CreatedAt { get; set; }
    public string? CountryCode { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public string TimeZone { get; set; } = string.Empty;

    // --- Platform-admin-managed plan/quota fields (031_platform_admin_backoffice.sql) ---
    public string PlanTier { get; set; } = "starter";
    public string? BillingEmail { get; set; }
    public int? MaxVenues { get; set; }
    public int? MaxStaff { get; set; }
    public long FileStorageQuotaBytes { get; set; } = 5L * 1024 * 1024 * 1024;
}

public enum VenueType { Restaurant, Bar, Spot, Lounge, Hotel }

public class Venue : IMustHaveTenant
{
    public const int DefaultReservationDurationMinutes = 120;
    public const int DefaultReservationAvailabilityIntervalMinutes = 30;

    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public VenueType VenueType { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public bool IsActive { get; set; } = true;
    public string? OperatingHours { get; set; } // JSON blob — see 035_venue_lifecycle_and_hours.sql (renumbered on this branch — see that migration's header note)
    public string? CountryCode { get; set; }
    public string? CurrencyCode { get; set; }
    public string? TimeZone { get; set; }
    public TimeOnly HotelCheckInTime { get; set; } = new(15, 0);
    public TimeOnly HotelCheckOutTime { get; set; } = new(11, 0);
    public int HotelEarlyCheckInMinutes { get; set; }
    public int HotelLateCheckOutMinutes { get; set; }
    public int ReservationDurationMinutes { get; set; } = DefaultReservationDurationMinutes;
    public int ReservationAvailabilityIntervalMinutes { get; set; } = DefaultReservationAvailabilityIntervalMinutes;
    public int KitchenWarningThresholdMinutes { get; set; } = 10;
    public int KitchenLateThresholdMinutes { get; set; } = 15;
    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<StaffMember> StaffMembers { get; set; } = new List<StaffMember>();
    public ICollection<OperationalShift> Shifts { get; set; } = new List<OperationalShift>();
}

public enum FunctionalGroup { Management, Beverage, Kitchen, GuestExperience, Support, Emerging }

public class StaffRole : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public FunctionalGroup FunctionalGroup { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

public enum EmploymentStatus { Active, OnLeave, Terminated }
public enum EmploymentType { FullTime, PartTime, Seasonal, Contractor }

public class StaffMember : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public Guid? StaffRoleId { get; set; }
    public string? PositionTitle { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? City { get; set; }
    public string? Region { get; set; }
    public string? PostalCode { get; set; }
    public bool IsActive { get; set; } = true;
    public EmploymentStatus EmploymentStatus { get; set; } = EmploymentStatus.Active;
    public EmploymentType EmploymentType { get; set; } = EmploymentType.FullTime;
    public DateOnly? HireDate { get; set; }
    public DateOnly? TerminationDate { get; set; }
    public string? TerminationReason { get; set; }
    public string? PhotoUrl { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Venue? Venue { get; set; }
    public StaffRole? StaffRole { get; set; }
    public ICollection<StaffOperationalRole> OperationalRoleAssignments { get; set; } = new List<StaffOperationalRole>();
}

public class TenantOperationalRole : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string RoleKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsCustom { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<StaffOperationalRole> StaffAssignments { get; set; } = new List<StaffOperationalRole>();
}

public class StaffOperationalRole : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid StaffMemberId { get; set; }
    public Guid OperationalRoleId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public StaffMember? StaffMember { get; set; }
    public TenantOperationalRole? OperationalRole { get; set; }
}

public class OperationalShift : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VenueId { get; set; }
    public string Label { get; set; } = string.Empty;
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public int RequiredHeadcount { get; set; } = 1;
    public Guid? RequiredOperationalRoleId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Venue? Venue { get; set; }
    public TenantOperationalRole? RequiredOperationalRole { get; set; }
    public ICollection<ShiftAssignment> Assignments { get; set; } = new List<ShiftAssignment>();
}

public enum AssignmentStatus { Scheduled, Confirmed, NoShow, Completed, Cancelled }

public class ShiftAssignment : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ShiftId { get; set; }
    public Guid StaffMemberId { get; set; }
    public AssignmentStatus Status { get; set; } = AssignmentStatus.Scheduled;
    public DateTimeOffset CreatedAt { get; set; }

    public OperationalShift? Shift { get; set; }
    public StaffMember? StaffMember { get; set; }
}

// =====================================================================
// Shift swap workflow
// =====================================================================

public enum SwapRequestStatus { PendingPeer, PendingManager, Approved, Rejected, Cancelled }

public class ShiftSwapRequest : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ShiftAssignmentId { get; set; }
    public Guid RequestingStaffId { get; set; }
    public Guid? TargetStaffId { get; set; }        // null = open to anyone qualified
    public SwapRequestStatus Status { get; set; } = SwapRequestStatus.PendingPeer;
    public string? ManagerNotes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ShiftAssignment? ShiftAssignment { get; set; }
    public StaffMember? RequestingStaff { get; set; }
    public StaffMember? TargetStaff { get; set; }
}

// =====================================================================
// Attendance / time clock
// =====================================================================

public class TimeClockEntry : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid StaffMemberId { get; set; }
    public Guid VenueId { get; set; }
    public Guid? ShiftAssignmentId { get; set; }
    public DateTimeOffset ClockInTime { get; set; }
    public DateTimeOffset? ClockOutTime { get; set; }
    public decimal ClockInLat { get; set; }
    public decimal ClockInLong { get; set; }
    public bool IsGeofenceVerified { get; set; }
    public DateTimeOffset? BreakStartTime { get; set; }
    public DateTimeOffset? BreakEndTime { get; set; }
    public Guid? CorrectedByStaffId { get; set; }
    public string? CorrectionReason { get; set; }
    public DateTimeOffset? CorrectedAt { get; set; }
    public Guid? ApprovedByStaffId { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public StaffMember? StaffMember { get; set; }
    public Venue? Venue { get; set; }
}

// =====================================================================
// Time off / leave
// =====================================================================

public enum TimeOffStatus { Pending, Approved, Rejected, Cancelled }

public class TimeOffRequest : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid StaffMemberId { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public string? Reason { get; set; }
    public TimeOffStatus Status { get; set; } = TimeOffStatus.Pending;
    public Guid? ReviewedByStaffId { get; set; }
    public string? ReviewerNotes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public StaffMember? StaffMember { get; set; }
}

// =====================================================================
// Outbox (reliable async messaging)
// =====================================================================

public class OutboxEvent : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;   // JSON, serialized by the caller
    public int RetryCount { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public DateTimeOffset? DeadLetteredAt { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
