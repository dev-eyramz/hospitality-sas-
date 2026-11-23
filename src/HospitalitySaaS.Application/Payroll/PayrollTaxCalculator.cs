using System.Text.Json;
using System.Text.Json.Serialization;
using HospitalitySaaS.Domain.Entities;

namespace HospitalitySaaS.Application.Payroll;

public sealed record PayrollTaxBand(decimal UpperAnnualIncome, decimal RatePercent);
public sealed record PayrollStandardDeductionRule(
    string Code,
    string Name,
    decimal RatePercent,
    PayrollDeductionBasis CalculationBasis,
    bool IsEmployeeDeduction,
    bool IsEmployerContribution,
    bool IsPreTax,
    PayrollTaxCategory? AppliesToCategory);

public sealed record PayrollTaxRules
{
    public int SchemaVersion { get; init; } = 1;
    public DateOnly EffectiveFrom { get; init; }
    public DateOnly? EffectiveTo { get; init; }
    public int CurrencyDecimalPlaces { get; init; } = 2;
    public PayrollTaxBand[] ResidentAnnualBands { get; init; } = [];
    public decimal NonResidentRatePercent { get; init; }
    public decimal CasualWorkerRatePercent { get; init; }
    public decimal? JuniorStaffAnnualIncomeLimit { get; init; }
    public decimal? JuniorStaffOvertimeRatePercent { get; init; }
    public decimal? JuniorStaffOvertimeExcessRatePercent { get; init; }
    public decimal? NonResidentOvertimeRatePercent { get; init; }
    public bool RequiresMonthlyPeriodsForSpecialOvertime { get; init; }
    public PayrollStandardDeductionRule[] StandardDeductions { get; init; } = [];
}

public sealed record PayrollTaxCalculation(
    decimal TaxableGross,
    decimal EmployeeTax,
    string? Error)
{
    public bool Success => Error is null;
}

public static class PayrollTaxCalculator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(PayrollTaxRules rules) =>
        JsonSerializer.Serialize(rules, JsonOptions);

    public static PayrollTaxRules? Deserialize(string json) =>
        JsonSerializer.Deserialize<PayrollTaxRules>(json, JsonOptions);

    public static PayrollTaxRules Ghana2026() => new()
    {
        EffectiveFrom = new DateOnly(2026, 9, 1),
        CurrencyDecimalPlaces = 2,
        ResidentAnnualBands =
        [
            new(7_056m, 0m),
            new(8_016m, 5m),
            new(9_216m, 10m),
            new(44_016m, 17.5m),
            new(236_016m, 25m),
            new(600_000m, 30m),
            new(decimal.MaxValue, 35m)
        ],
        NonResidentRatePercent = 25m,
        CasualWorkerRatePercent = 5m,
        JuniorStaffAnnualIncomeLimit = 18_000m,
        JuniorStaffOvertimeRatePercent = 5m,
        JuniorStaffOvertimeExcessRatePercent = 10m,
        NonResidentOvertimeRatePercent = 20m,
        RequiresMonthlyPeriodsForSpecialOvertime = true,
        StandardDeductions =
        [
            new(
                "SSNIT_EMPLOYEE",
                "Employee SSNIT contribution",
                5.5m,
                PayrollDeductionBasis.BasicPay,
                IsEmployeeDeduction: true,
                IsEmployerContribution: false,
                IsPreTax: true,
                AppliesToCategory: PayrollTaxCategory.Employee)
        ]
    };

    public static PayrollTaxCalculation Calculate(
        PayrollTaxRules rules,
        PayrollTaxResidency residency,
        PayrollTaxCategory category,
        bool isJuniorStaff,
        DateOnly periodStart,
        DateOnly periodEnd,
        PayPeriodType periodType,
        decimal grossPay,
        decimal basicPay,
        decimal overtimePay,
        decimal preTaxDeductions)
    {
        var validationError = Validate(rules);
        if (validationError is not null)
            return new PayrollTaxCalculation(0, 0, validationError);

        if (periodEnd < periodStart || periodStart < rules.EffectiveFrom ||
            (rules.EffectiveTo is not null && periodEnd > rules.EffectiveTo))
            return new PayrollTaxCalculation(0, 0, "The approved tax rules do not cover the entire payroll period.");
        if (!IsValidPeriod(periodStart, periodEnd, periodType))
            return new PayrollTaxCalculation(0, 0, "The payroll period dates do not match the configured pay-period frequency.");

        if (grossPay < 0 || basicPay < 0 || overtimePay < 0 || preTaxDeductions < 0 ||
            overtimePay > grossPay || preTaxDeductions > grossPay)
            return new PayrollTaxCalculation(0, 0, "Payroll tax inputs must be non-negative and deductions/overtime cannot exceed gross pay.");

        var periodsPerYear = periodType switch
        {
            PayPeriodType.Weekly => 52m,
            PayPeriodType.Biweekly => 26m,
            PayPeriodType.SemiMonthly => 24m,
            PayPeriodType.Monthly => 12m,
            _ => throw new ArgumentOutOfRangeException(nameof(periodType))
        };
        var taxableGross = grossPay - preTaxDeductions;
        var rounding = MidpointRounding.AwayFromZero;
        decimal tax;

        if (category == PayrollTaxCategory.Casual)
        {
            tax = taxableGross * rules.CasualWorkerRatePercent / 100m;
        }
        else
        {
            var specialOvertime = residency == PayrollTaxResidency.NonResident ||
                                  (residency == PayrollTaxResidency.Resident && isJuniorStaff &&
                                   rules.JuniorStaffAnnualIncomeLimit is not null &&
                                  grossPay * periodsPerYear <= rules.JuniorStaffAnnualIncomeLimit);
            if (specialOvertime && overtimePay > 0 && periodType != PayPeriodType.Monthly &&
                rules.RequiresMonthlyPeriodsForSpecialOvertime)
                return new PayrollTaxCalculation(0, 0,
                    "This jurisdiction's special overtime withholding requires a monthly payroll period.");
            if (specialOvertime && overtimePay > 0 && periodType == PayPeriodType.Monthly &&
                rules.RequiresMonthlyPeriodsForSpecialOvertime &&
                (periodStart.Day != 1 || periodEnd.Day != DateTime.DaysInMonth(periodEnd.Year, periodEnd.Month)))
                return new PayrollTaxCalculation(0, 0,
                    "This jurisdiction's special overtime withholding requires a complete calendar-month payroll period.");
            if (residency == PayrollTaxResidency.NonResident && overtimePay > 0 &&
                rules.NonResidentOvertimeRatePercent is null)
                return new PayrollTaxCalculation(0, 0,
                    "The approved tax rules do not define non-resident overtime withholding.");

            var regularTaxable = specialOvertime ? taxableGross - overtimePay : taxableGross;
            tax = residency switch
            {
                PayrollTaxResidency.Resident => CalculateProgressiveAnnualizedTax(
                    rules, regularTaxable, periodsPerYear),
                PayrollTaxResidency.NonResident =>
                    regularTaxable * rules.NonResidentRatePercent / 100m,
                _ => throw new ArgumentOutOfRangeException(nameof(residency))
            };

            if (specialOvertime && overtimePay > 0)
            {
                if (residency == PayrollTaxResidency.NonResident)
                {
                    tax += overtimePay * rules.NonResidentOvertimeRatePercent!.Value / 100m;
                }
                else
                {
                    var lowerRateLimit = basicPay * 0.5m;
                    var lowerBand = Math.Min(overtimePay, lowerRateLimit);
                    var excess = overtimePay - lowerBand;
                    tax += lowerBand * rules.JuniorStaffOvertimeRatePercent!.Value / 100m;
                    tax += excess * rules.JuniorStaffOvertimeExcessRatePercent!.Value / 100m;
                }
            }
        }

        return new PayrollTaxCalculation(
            taxableGross,
            Math.Round(tax, rules.CurrencyDecimalPlaces, rounding),
            null);
    }

    public static string? Validate(PayrollTaxRules rules)
    {
        if (rules.SchemaVersion != 1)
            return "Unsupported payroll tax rules schema version.";
        if (rules.EffectiveTo is not null && rules.EffectiveTo < rules.EffectiveFrom)
            return "Tax rules must end on or after their effective date.";
        if (rules.CurrencyDecimalPlaces is < 0 or > 4)
            return "CurrencyDecimalPlaces must be between 0 and 4.";
        if (rules.ResidentAnnualBands is null || rules.ResidentAnnualBands.Length == 0)
            return "At least one progressive tax band is required.";
        if (rules.ResidentAnnualBands[^1].UpperAnnualIncome != decimal.MaxValue ||
            rules.ResidentAnnualBands.Take(rules.ResidentAnnualBands.Length - 1)
                .Any(band => band.UpperAnnualIncome <= 0) ||
            !rules.ResidentAnnualBands.Select(band => band.UpperAnnualIncome)
                .SequenceEqual(rules.ResidentAnnualBands.Select(band => band.UpperAnnualIncome).OrderBy(limit => limit).Distinct()))
            return "Progressive tax band limits must be positive, unique, ascending, and end with an unlimited band.";
        if (rules.ResidentAnnualBands.Any(band => band.RatePercent is < 0 or > 100) ||
            rules.NonResidentRatePercent is < 0 or > 100 ||
            rules.CasualWorkerRatePercent is < 0 or > 100)
            return "Tax rates must be between 0 and 100 percent.";
        if ((rules.JuniorStaffAnnualIncomeLimit is not null ||
             rules.JuniorStaffOvertimeRatePercent is not null ||
             rules.JuniorStaffOvertimeExcessRatePercent is not null) &&
            (rules.JuniorStaffAnnualIncomeLimit is null ||
             rules.JuniorStaffOvertimeRatePercent is null ||
             rules.JuniorStaffOvertimeExcessRatePercent is null))
            return "All junior-staff overtime rules must be configured together.";
        if (rules.JuniorStaffAnnualIncomeLimit is <= 0 ||
            rules.JuniorStaffOvertimeRatePercent is < 0 or > 100 ||
            rules.JuniorStaffOvertimeExcessRatePercent is < 0 or > 100 ||
            rules.NonResidentOvertimeRatePercent is < 0 or > 100)
            return "Special overtime thresholds and rates are invalid.";
        if (rules.StandardDeductions is null ||
            rules.StandardDeductions.Any(rule =>
                string.IsNullOrWhiteSpace(rule.Code) || rule.Code.Length > 40 ||
                string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 160 ||
                rule.RatePercent is < 0 or > 100 ||
                !Enum.IsDefined(rule.CalculationBasis) ||
                (rule.AppliesToCategory is not null && !Enum.IsDefined(rule.AppliesToCategory.Value)) ||
                (!rule.IsEmployeeDeduction && !rule.IsEmployerContribution) ||
                (rule.IsPreTax && !rule.IsEmployeeDeduction)) ||
            rules.StandardDeductions.Select(rule => rule.Code)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != rules.StandardDeductions.Length)
            return "Standard deduction rules must have unique codes and valid calculation, applicability, and contribution settings.";
        return null;
    }

    private static bool IsValidPeriod(DateOnly start, DateOnly end, PayPeriodType periodType) =>
        periodType switch
        {
            PayPeriodType.Weekly => end.DayNumber - start.DayNumber == 6,
            PayPeriodType.Biweekly => end.DayNumber - start.DayNumber == 13,
            PayPeriodType.SemiMonthly =>
                (start.Day == 1 && end.Day == 15) ||
                (start.Day == 16 && end.Day == DateTime.DaysInMonth(end.Year, end.Month)),
            PayPeriodType.Monthly =>
                start.Day == 1 && end.Day == DateTime.DaysInMonth(end.Year, end.Month) &&
                start.Month == end.Month && start.Year == end.Year,
            _ => false
        };

    private static decimal CalculateProgressiveAnnualizedTax(
        PayrollTaxRules rules,
        decimal taxableGross,
        decimal periodsPerYear)
    {
        var annualIncome = taxableGross * periodsPerYear;
        decimal tax = 0;
        decimal lowerBound = 0;

        foreach (var band in rules.ResidentAnnualBands)
        {
            var upperBound = band.UpperAnnualIncome;
            var bandIncome = Math.Max(0, Math.Min(annualIncome, upperBound) - lowerBound);
            tax += bandIncome * band.RatePercent / 100m;
            if (annualIncome <= upperBound)
                break;
            lowerBound = upperBound;
        }

        return tax / periodsPerYear;
    }
}
