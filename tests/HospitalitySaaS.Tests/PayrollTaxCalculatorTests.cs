using HospitalitySaaS.Application.Payroll;
using HospitalitySaaS.Domain.Entities;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class PayrollTaxCalculatorTests
{
    [Fact]
    public void GhanaResidentTaxUsesProgressiveAnnualizedBands()
    {
        var result = Calculate(PayrollTaxResidency.Resident, PayrollTaxCategory.Employee,
            isJuniorStaff: false, gross: 700m, basic: 700m, overtime: 0m, preTax: 0m);

        Assert.True(result.Success, result.Error);
        Assert.Equal(700m, result.TaxableGross);
        Assert.Equal(7.20m, result.EmployeeTax);
    }

    [Fact]
    public void GhanaNonResidentTaxUsesFlatRateAndSeparateOvertimeRate()
    {
        var result = Calculate(PayrollTaxResidency.NonResident, PayrollTaxCategory.Employee,
            isJuniorStaff: false, gross: 1_600m, basic: 1_000m, overtime: 600m, preTax: 0m);

        Assert.True(result.Success, result.Error);
        Assert.Equal(370m, result.EmployeeTax);
    }

    [Fact]
    public void GhanaCasualWorkerTaxUsesFlatRate()
    {
        var result = Calculate(PayrollTaxResidency.Resident, PayrollTaxCategory.Casual,
            isJuniorStaff: false, gross: 1_000m, basic: 1_000m, overtime: 0m, preTax: 0m);

        Assert.True(result.Success, result.Error);
        Assert.Equal(50m, result.EmployeeTax);
    }

    [Fact]
    public void JuniorStaffOvertimeUsesFiveAndTenPercentBands()
    {
        var result = Calculate(PayrollTaxResidency.Resident, PayrollTaxCategory.Employee,
            isJuniorStaff: true, gross: 1_500m, basic: 900m, overtime: 600m, preTax: 0m);

        Assert.True(result.Success, result.Error);
        Assert.Equal(74.60m, result.EmployeeTax);
    }

    [Fact]
    public void GhanaTaxRulesRejectPeriodsBeforeTheirEffectiveDate()
    {
        var result = PayrollTaxCalculator.Calculate(
            PayrollTaxCalculator.Ghana2026(),
            PayrollTaxResidency.Resident,
            PayrollTaxCategory.Employee,
            isJuniorStaff: false,
            new DateOnly(2026, 8, 1),
            new DateOnly(2026, 8, 31),
            PayPeriodType.Monthly,
            1_000m,
            1_000m,
            0m,
            0m);

        Assert.False(result.Success);
        Assert.Contains("do not cover", result.Error);
    }

    [Fact]
    public void SpecialOvertimeRulesFailClosedForNonMonthlyPayrollPeriods()
    {
        var result = PayrollTaxCalculator.Calculate(
            PayrollTaxCalculator.Ghana2026(),
            PayrollTaxResidency.NonResident,
            PayrollTaxCategory.Employee,
            isJuniorStaff: false,
            new DateOnly(2026, 9, 1),
            new DateOnly(2026, 9, 7),
            PayPeriodType.Weekly,
            1_200m,
            1_000m,
            200m,
            0m);

        Assert.False(result.Success);
        Assert.Contains("requires a monthly", result.Error);
    }

    [Fact]
    public void PreTaxDeductionsReduceChargeableIncomeBeforeTax()
    {
        var result = Calculate(PayrollTaxResidency.Resident, PayrollTaxCategory.Employee,
            isJuniorStaff: false, gross: 1_000m, basic: 1_000m, overtime: 0m, preTax: 55m);

        Assert.True(result.Success, result.Error);
        Assert.Equal(945m, result.TaxableGross);
        Assert.Equal(44.98m, result.EmployeeTax);
    }

    private static PayrollTaxCalculation Calculate(
        PayrollTaxResidency residency,
        PayrollTaxCategory category,
        bool isJuniorStaff,
        decimal gross,
        decimal basic,
        decimal overtime,
        decimal preTax) =>
        PayrollTaxCalculator.Calculate(
            PayrollTaxCalculator.Ghana2026(),
            residency,
            category,
            isJuniorStaff,
            new DateOnly(2026, 9, 1),
            new DateOnly(2026, 9, 30),
            PayPeriodType.Monthly,
            gross,
            basic,
            overtime,
            preTax);
}
