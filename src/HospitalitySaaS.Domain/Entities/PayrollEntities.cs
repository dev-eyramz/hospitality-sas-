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
    public string CurrencyCode { get; set; } = string.Empty;
    public string BaseCurrencyCode { get; set; } = string.Empty;
    public PayrollRunStatus Status { get; set; } = PayrollRunStatus.Draft;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinalizedAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public decimal? AccrualFxRate { get; set; }
    public Guid? AccrualFxRateId { get; set; }
    public decimal? AccruedNetPayableBaseAmount { get; set; }
    public DateOnly? PaymentDate { get; set; }
    public decimal? PaymentFxRate { get; set; }
    public Guid? PaymentFxRateId { get; set; }
    public decimal? PaymentFxDifferenceBaseAmount { get; set; }
    public string? InputSnapshotHash { get; set; }
    public long Version { get; set; } = 1;
    public Guid? JournalEntryId { get; set; }
    public Guid? PaymentJournalEntryId { get; set; }

    public ICollection<PayrollLineItem> LineItems { get; set; } = new List<PayrollLineItem>();
}

/// <summary>
/// Stores the gross calculation and immutable tax/deduction inputs for a payroll run.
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
    public decimal BasicPay { get; set; }
    public decimal OvertimePay { get; set; }
    public decimal? TaxableGross { get; set; }
    public decimal EmployeeTaxes { get; set; }
    public decimal EmployeeDeductions { get; set; }
    public decimal EmployerContributions { get; set; }
    public decimal? NetPay { get; set; }
    public string? CurrencyCode { get; set; }
    public Guid? TaxJurisdictionId { get; set; }
    public string? TaxRulesSnapshotJson { get; set; }
    public string? DeductionsSnapshotJson { get; set; }
    public string? TaxResidencySnapshot { get; set; }
    public string? TaxCategorySnapshot { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public StaffMember? StaffMember { get; set; }
}

/// <summary>
/// Backs tenant_payroll_settings (050_payroll_overtime_rules_and_tip_allocation.sql).
/// TenantId is the PK — one row per tenant, absence means "use
/// PayrollService's built-in overtime and rest defaults."
/// </summary>
public class TenantPayrollSettings
{
    public Guid TenantId { get; set; }
    public decimal OvertimeThresholdHours { get; set; } = 40m;
    public decimal OvertimeMultiplier { get; set; } = 1.5m;
    public decimal MinimumRestHours { get; set; } = 11m;
    public int WeekStartDay { get; set; }
    public bool IncludeTipsInPayroll { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public enum PayrollTaxResidency { Resident, NonResident }
public enum PayrollTaxCategory { Employee, Casual }
public enum PayrollJurisdictionStatus { Draft, Approved }
public enum PayrollDeductionCalculationType { Fixed, Percentage }
public enum PayrollDeductionBasis { BasicPay, GrossPay }
public enum PayrollFilingBatchStatus { Draft, Ready, Submitted, Rejected, Accepted }

public class PayrollJurisdiction : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string CountryCode { get; set; } = string.Empty;
    public string? RegionCode { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public int TaxYear { get; set; }
    public string TaxRulesJson { get; set; } = "{}";
    public bool IsActive { get; set; } = true;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string RulesVersion { get; set; } = "1";
    public string? SourceUrl { get; set; }
    public PayrollJurisdictionStatus Status { get; set; } = PayrollJurisdictionStatus.Draft;
    public DateTimeOffset? ApprovedAt { get; set; }
    public Guid? ApprovedByUserId { get; set; }
}

public class StaffPayrollProfile : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid StaffMemberId { get; set; }
    public Guid PayrollJurisdictionId { get; set; }
    public PayrollTaxResidency TaxResidency { get; set; }
    public PayrollTaxCategory TaxCategory { get; set; } = PayrollTaxCategory.Employee;
    public bool IsJuniorStaff { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class PayrollDeductionType : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public PayrollDeductionCalculationType CalculationType { get; set; }
    public PayrollDeductionBasis CalculationBasis { get; set; }
    public Guid? JurisdictionId { get; set; }
    public bool IsEmployeeDeduction { get; set; } = true;
    public bool IsEmployerContribution { get; set; }
    public bool IsPreTax { get; set; }
    public bool IsActive { get; set; } = true;
}

public class StaffDeductionAssignment : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid StaffMemberId { get; set; }
    public Guid DeductionTypeId { get; set; }
    public decimal? FixedAmount { get; set; }
    public decimal? Percentage { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public bool IsActive { get; set; } = true;
}

public class PayrollPayslip : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PayrollRunId { get; set; }
    public Guid PayrollLineItemId { get; set; }
    public Guid StaffMemberId { get; set; }
    public decimal GrossPay { get; set; }
    public decimal EmployeeTaxes { get; set; }
    public decimal EmployeeDeductions { get; set; }
    public decimal EmployerContributions { get; set; }
    public decimal NetPay { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public DateTimeOffset? IssuedAt { get; set; }
    public string? PayeeSnapshotJson { get; set; }
    public string? CalculationSnapshotJson { get; set; }
    public byte[]? PdfContent { get; set; }
    public string? PdfSha256 { get; set; }
    public Guid? SalaryPayoutId { get; set; }
}

public class PayrollFilingBatch : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid JurisdictionId { get; set; }
    public string FilingType { get; set; } = string.Empty;
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public PayrollFilingBatchStatus Status { get; set; } = PayrollFilingBatchStatus.Draft;
    public string? SubmissionReference { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

public class PayrollAccountMapping : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid WageExpenseAccountId { get; set; }
    public Guid EmployerContributionExpenseAccountId { get; set; }
    public Guid EmployeeTaxPayableAccountId { get; set; }
    public Guid EmployeeDeductionPayableAccountId { get; set; }
    public Guid NetPayableAccountId { get; set; }
    public Guid PaymentAssetAccountId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
