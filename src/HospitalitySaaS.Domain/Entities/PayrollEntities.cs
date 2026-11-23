namespace HospitalitySaaS.Domain.Entities;

public enum PayType { Hourly, Salary }

/// <summary>
/// Effective-dated: a raise adds a new row rather than overwriting the
/// old one, so a payroll run for a past period uses the rate that was
/// actually in effect then. EffectiveTo is null for the currently
/// active record. See 023_staff_employment_and_compensation.sql for
/// the exclusion constraint that guarantees no two records for the
/// same person ever overlap.
/// </summary>
public class StaffCompensation : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid StaffMemberId { get; set; }
    public PayType PayType { get; set; }
    public decimal? HourlyRate { get; set; }
    public decimal? AnnualSalary { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public StaffMember? StaffMember { get; set; }
}

public enum PayPeriodType { Weekly, Biweekly, SemiMonthly, Monthly }

public class TenantPayPeriodConfig
{
    public Guid TenantId { get; set; }
    public PayPeriodType PeriodType { get; set; }
    public DateOnly AnchorStartDate { get; set; }
}

public enum PayrollRunStatus { Draft, Finalized, Paid, Voided }

public class PayrollRun : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public PayrollRunStatus Status { get; set; } = PayrollRunStatus.Draft;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinalizedAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public string? InputSnapshotHash { get; set; }

    public ICollection<PayrollLineItem> LineItems { get; set; } = new List<PayrollLineItem>();
}

/// <summary>
/// GROSS pay only — deliberately no tax/net-pay fields. See
/// 024_payroll.sql's file header for why.
/// </summary>
public class PayrollLineItem : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PayrollRunId { get; set; }
    public Guid StaffMemberId { get; set; }
    public decimal RegularHours { get; set; }
    public decimal OvertimeHours { get; set; }
    public int OpenEntryCount { get; set; }
    public int UnapprovedEntryCount { get; set; }
    public decimal TipsAllocated { get; set; }
    public PayType PayTypeSnapshot { get; set; }
    public decimal? HourlyRateSnapshot { get; set; }
    public decimal? SalarySnapshot { get; set; }
    public decimal GrossPay { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public StaffMember? StaffMember { get; set; }
}

/// <summary>
/// Backs tenant_payroll_settings (050_payroll_overtime_rules_and_tip_allocation.sql).
/// TenantId is the PK — one row per tenant, absence means "use
/// PayrollService's built-in defaults."
/// </summary>
public class TenantPayrollSettings
{
    public Guid TenantId { get; set; }
    public decimal OvertimeThresholdHours { get; set; } = 40m;
    public decimal OvertimeMultiplier { get; set; } = 1.5m;
    public int WeekStartDay { get; set; }
    public bool IncludeTipsInPayroll { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
