using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Payroll;

public record RunPayrollRequest(DateOnly PeriodStart, DateOnly PeriodEnd, string? CurrencyCode = null);
public record PayrollOperationResult(bool Success, string? Error, Guid? PayrollRunId = null);

public record TimesheetLine(decimal RegularHours, decimal OvertimeHours, int OpenEntryCount, int UnapprovedEntryCount);
public record PayrollDeductionSnapshot(
    string Code,
    string Name,
    decimal Amount,
    bool IsEmployeeDeduction,
    bool IsEmployerContribution,
    bool IsPreTax);

/// <summary>
/// Calculates gross and net payroll from timezone-aware clock-time overlaps, effective-dated compensation,
/// approved jurisdiction rules, and effective-dated deductions.
/// </summary>
public class PayrollService
{
    private sealed record PayrollAccrualBaseAmounts(
        decimal Gross,
        decimal EmployerContributions,
        decimal EmployeeTaxes,
        decimal EmployeeDeductions,
        decimal NetPayable);

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly FinanceService _financeService;

    public PayrollService(
        AppDbContext db,
        ITenantContext tenantContext,
        FinanceService? financeService = null)
    {
        _db = db;
        _tenantContext = tenantContext;
        _financeService = financeService ?? new FinanceService(db, tenantContext);
    }

    /// <summary>
    /// Computes actual worked hours clipped to the local pay period. Prior hours in the same configured workweek
    /// count toward overtime, while open and unapproved entries are reported only when they overlap the pay period.
    /// </summary>
    public async Task<TimesheetLine> ComputeTimesheetAsync(Guid staffMemberId, DateOnly periodStart, DateOnly periodEnd, CancellationToken ct)
    {
        var settings = await GetPayrollSettingsAsync(ct);
        return await ComputeTimesheetAsync(staffMemberId, periodStart, periodEnd, settings.OvertimeThresholdHours, ct);
    }

    /// <summary>
    /// Overload taking the threshold explicitly, so RunPayrollAsync can
    /// resolve tenant settings ONCE per run (not once per staff member
    /// in the loop) and pass it through. The parameterless overload
    /// above is for callers (tests, ad-hoc lookups) that just want a
    /// single timesheet without caring about that.
    /// </summary>
    public async Task<TimesheetLine> ComputeTimesheetAsync(Guid staffMemberId, DateOnly periodStart, DateOnly periodEnd, decimal overtimeThresholdHours, CancellationToken ct)
    {
        var timeZone = await GetTenantTimeZoneAsync(ct);
        if (timeZone is null)
            throw new InvalidOperationException("No tenant resolved for this request.");
        var settings = await GetPayrollSettingsAsync(ct);
        var (periodStartUtc, periodEndUtc) = PayrollTimeCalculator.GetOvertimeInputWindow(
            periodStart, periodEnd, timeZone, (DayOfWeek)settings.WeekStartDay);

        var entries = await _db.TimeClockEntries.AsNoTracking()
            .Where(e => e.StaffMemberId == staffMemberId)
            .Where(e => e.ClockInTime < periodEndUtc && (e.ClockOutTime == null || e.ClockOutTime > periodStartUtc))
            .ToListAsync(ct);

        var calculation = PayrollTimeCalculator.Calculate(
            entries, periodStart, periodEnd, timeZone, (DayOfWeek)settings.WeekStartDay, overtimeThresholdHours);
        return new TimesheetLine(
            calculation.RegularHours,
            calculation.OvertimeHours,
            calculation.OpenEntryCount,
            calculation.UnapprovedEntryCount);
    }

    /// <summary>
    /// Reads the tenant's overtime, rest-period, week-start, and tip settings, falling back to defaults for an unconfigured tenant.
    /// </summary>
    public async Task<TenantPayrollSettings> GetPayrollSettingsAsync(CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new TenantPayrollSettings();

        var settings = await _db.PayrollSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.TenantId == _tenantContext.TenantId, ct);

        return settings ?? new TenantPayrollSettings { TenantId = _tenantContext.TenantId.Value };
    }

    public async Task UpdatePayrollSettingsAsync(
        decimal overtimeThresholdHours,
        decimal overtimeMultiplier,
        bool includeTipsInPayroll,
        int weekStartDay,
        CancellationToken ct)
    {
        var minimumRestHours = (await GetPayrollSettingsAsync(ct)).MinimumRestHours;
        await UpdatePayrollSettingsAsync(
            overtimeThresholdHours, overtimeMultiplier, includeTipsInPayroll, weekStartDay, minimumRestHours, ct);
    }

    public async Task UpdatePayrollSettingsAsync(
        decimal overtimeThresholdHours,
        decimal overtimeMultiplier,
        bool includeTipsInPayroll,
        int weekStartDay,
        decimal minimumRestHours,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            throw new InvalidOperationException("No tenant resolved for this request.");
        if (weekStartDay is < 0 or > 6)
            throw new ArgumentOutOfRangeException(nameof(weekStartDay));
        if (minimumRestHours <= 0 || minimumRestHours > 24)
            throw new ArgumentOutOfRangeException(nameof(minimumRestHours));

        var tenantId = _tenantContext.TenantId.Value;
        var settings = await _db.PayrollSettings.FirstOrDefaultAsync(s => s.TenantId == tenantId, ct);

        if (settings is null)
        {
            settings = new TenantPayrollSettings { TenantId = tenantId };
            _db.PayrollSettings.Add(settings);
        }

        settings.OvertimeThresholdHours = overtimeThresholdHours;
        settings.OvertimeMultiplier = overtimeMultiplier;
        settings.IncludeTipsInPayroll = includeTipsInPayroll;
        settings.WeekStartDay = weekStartDay;
        settings.MinimumRestHours = minimumRestHours;
        settings.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Closes "Tip allocation in payroll" — sums Order.TipAmount for
    /// orders Order.ServedByStaffMemberId attributes to this staff
    /// member within the period, same attribution logic as
    /// ReportingService.GetStaffPerformanceAsync (an order with no
    /// server assigned credits nobody, same reasoning as that method).
    /// Callers decide separately whether to fold this into GrossPay —
    /// see TenantPayrollSettings.IncludeTipsInPayroll's doc comment for
    /// why that's opt-in.
    /// </summary>
    public async Task<decimal> ComputeTipsAllocatedAsync(Guid staffMemberId, DateOnly periodStart, DateOnly periodEnd, CancellationToken ct)
    {
        var timeZone = await GetTenantTimeZoneAsync(ct);
        if (timeZone is null)
            throw new InvalidOperationException("No tenant resolved for this request.");
        var (periodStartUtc, periodEndUtc) = PayrollTimeCalculator.GetPeriodWindow(periodStart, periodEnd, timeZone);

        return await _db.Set<Order>().AsNoTracking()
            .Where(o => o.ServedByStaffMemberId == staffMemberId && o.Status == OrderStatus.Completed)
            .Where(o => o.PlacedAt >= periodStartUtc && o.PlacedAt < periodEndUtc)
            .SumAsync(o => o.TipAmount, ct);
    }

    public async Task<StaffCompensation?> GetCompensationEffectiveOnAsync(Guid staffMemberId, DateOnly date, CancellationToken ct)
    {
        return await _db.Set<StaffCompensation>().AsNoTracking()
            .Where(c => c.StaffMemberId == staffMemberId)
            .Where(c => c.EffectiveFrom <= date && (c.EffectiveTo == null || c.EffectiveTo >= date))
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Creates a Draft run with one line item per staff member who
    /// either clocked hours in the period or had salary compensation
    /// effective during it — deliberately NOT filtered by current
    /// employment status, so someone terminated mid-period still gets
    /// their final paycheck's worth of hours included.
    /// </summary>
    public async Task<PayrollOperationResult> RunPayrollAsync(RunPayrollRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new PayrollOperationResult(false, "No tenant resolved for this request.");

        if (request.PeriodEnd < request.PeriodStart)
            return new PayrollOperationResult(false, "Period end must be on or after period start.");

        var tenantId = _tenantContext.TenantId.Value;
        var timeZone = await GetTenantTimeZoneAsync(ct);
        if (timeZone is null)
            return new PayrollOperationResult(false, "Tenant payroll timezone is not configured.");
        var settings = await GetPayrollSettingsAsync(ct);
        var (periodStartUtc, periodEndUtc) = PayrollTimeCalculator.GetOvertimeInputWindow(
            request.PeriodStart, request.PeriodEnd, timeZone, (DayOfWeek)settings.WeekStartDay);

        var periodEntries = await _db.TimeClockEntries.AsNoTracking()
            .Where(e => e.ClockInTime < periodEndUtc && (e.ClockOutTime == null || e.ClockOutTime > periodStartUtc))
            .ToListAsync(ct);
        var (payPeriodStartUtc, payPeriodEndUtc) =
            PayrollTimeCalculator.GetPeriodWindow(request.PeriodStart, request.PeriodEnd, timeZone);

        var compensations = await _db.StaffCompensations.AsNoTracking()
            .Where(c => c.EffectiveFrom <= request.PeriodEnd && (c.EffectiveTo == null || c.EffectiveTo >= request.PeriodStart))
            .OrderBy(c => c.StaffMemberId)
            .ThenBy(c => c.EffectiveFrom)
            .ToListAsync(ct);

        var staffMemberIds = periodEntries
            .Where(entry => entry.ClockInTime < payPeriodEndUtc &&
                            (entry.ClockOutTime is null || entry.ClockOutTime > payPeriodStartUtc))
            .Select(e => e.StaffMemberId)
            .Union(compensations.Where(c => c.PayType == PayType.Salary).Select(c => c.StaffMemberId))
            .Distinct()
            .ToList();
        if (staffMemberIds.Count == 0)
            return new PayrollOperationResult(false, "No staff had clocked hours or active salary compensation in this period.");

        var payPeriodConfig = await _db.Set<TenantPayPeriodConfig>().AsNoTracking()
            .FirstOrDefaultAsync(c => c.TenantId == tenantId, ct);
        var salaryDivisor = payPeriodConfig?.PeriodType switch
        {
            PayPeriodType.Weekly => 52m,
            PayPeriodType.Biweekly => 26m,
            PayPeriodType.SemiMonthly => 24m,
            PayPeriodType.Monthly => 12m,
            _ => 12m
        };
        var periodType = payPeriodConfig?.PeriodType ?? PayPeriodType.Monthly;
        var profiles = await _db.StaffPayrollProfiles.AsNoTracking()
            .Where(profile => staffMemberIds.Contains(profile.StaffMemberId) &&
                              profile.EffectiveFrom <= request.PeriodStart &&
                              (profile.EffectiveTo == null || profile.EffectiveTo >= request.PeriodEnd))
            .ToListAsync(ct);
        if (profiles.Select(profile => profile.StaffMemberId).Distinct().Count() != staffMemberIds.Count)
            return new PayrollOperationResult(false, "Every staff member in the payroll period needs a tax profile covering the entire period.");

        var jurisdictions = await _db.PayrollJurisdictions.AsNoTracking()
            .Where(jurisdiction => profiles.Select(profile => profile.PayrollJurisdictionId).Contains(jurisdiction.Id))
            .ToDictionaryAsync(jurisdiction => jurisdiction.Id, ct);
        if (profiles.Any(profile => !jurisdictions.ContainsKey(profile.PayrollJurisdictionId)))
            return new PayrollOperationResult(false, "A staff tax profile references a missing jurisdiction.");

        var availableCurrencies = profiles
            .Select(profile => jurisdictions[profile.PayrollJurisdictionId].CurrencyCode.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var currencyCode = string.IsNullOrWhiteSpace(request.CurrencyCode)
            ? availableCurrencies.Length == 1 ? availableCurrencies[0] : null
            : request.CurrencyCode.Trim().ToUpperInvariant();
        if (currencyCode is null)
            return new PayrollOperationResult(false,
                $"Select one payroll currency for this run. Available currencies: {string.Join(", ", availableCurrencies)}.");
        if (currencyCode.Length != 3)
            return new PayrollOperationResult(false, "Payroll currency must be a supported three-letter ISO 4217 code.");

        var selectedProfiles = profiles
            .Where(profile => string.Equals(
                jurisdictions[profile.PayrollJurisdictionId].CurrencyCode,
                currencyCode,
                StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (selectedProfiles.Count == 0)
            return new PayrollOperationResult(false, $"No staff with eligible payroll inputs use {currencyCode} for this period.");

        var currencyScale = await GetCurrencyScaleAsync(currencyCode, ct);
        if (currencyScale is null)
            return new PayrollOperationResult(false, $"{currencyCode} is not a supported ISO 4217 currency.");
        var profileByStaff = selectedProfiles.ToDictionary(profile => profile.StaffMemberId);
        staffMemberIds = selectedProfiles.Select(profile => profile.StaffMemberId).ToList();

        var existing = await _db.Set<PayrollRun>().AsNoTracking()
            .AnyAsync(run => run.PeriodStart == request.PeriodStart &&
                             run.PeriodEnd == request.PeriodEnd &&
                             run.CurrencyCode == currencyCode, ct);
        if (existing)
            return new PayrollOperationResult(false, $"A {currencyCode} payroll run already exists for this exact period.");

        var financeSettings = await _db.TenantFinanceSettings.AsNoTracking()
            .FirstOrDefaultAsync(settings => settings.TenantId == tenantId, ct);
        if (financeSettings is null || string.IsNullOrWhiteSpace(financeSettings.BaseCurrencyCode))
            return new PayrollOperationResult(false, "Finance base currency is not configured.");
        var baseCurrencyCode = financeSettings.BaseCurrencyCode.Trim().ToUpperInvariant();
        var baseCurrencyScale = await GetCurrencyScaleAsync(baseCurrencyCode, ct);
        if (baseCurrencyScale is null)
            return new PayrollOperationResult(false, $"{baseCurrencyCode} is not a supported ISO 4217 base currency.");
        var (accrualFxRate, accrualFxRateId) = await ResolvePayrollFxRateAsync(
            currencyCode, baseCurrencyCode, request.PeriodEnd, ct);
        if (accrualFxRate is null)
            return new PayrollOperationResult(false,
                $"No approved {currencyCode} to {baseCurrencyCode} exchange rate is effective on the payroll period end.");

        foreach (var profile in selectedProfiles)
        {
            if (!jurisdictions.TryGetValue(profile.PayrollJurisdictionId, out var jurisdiction) ||
                jurisdiction.Status != PayrollJurisdictionStatus.Approved ||
                !jurisdiction.IsActive ||
                jurisdiction.TaxYear != request.PeriodEnd.Year ||
                !string.Equals(jurisdiction.CurrencyCode, currencyCode, StringComparison.OrdinalIgnoreCase) ||
                jurisdiction.EffectiveFrom > request.PeriodStart ||
                (jurisdiction.EffectiveTo is not null && jurisdiction.EffectiveTo < request.PeriodEnd))
                return new PayrollOperationResult(false,
                    $"Staff member {profile.StaffMemberId} does not have an active, approved tax jurisdiction covering the period and payroll currency.");

            var rules = PayrollTaxCalculator.Deserialize(jurisdiction.TaxRulesJson);
            if (rules is null || PayrollTaxCalculator.Validate(rules) is not null)
                return new PayrollOperationResult(false, $"Tax rules for jurisdiction {jurisdiction.Id} are invalid.");
        }

        var assignments = await _db.StaffDeductionAssignments.AsNoTracking()
            .Where(assignment => staffMemberIds.Contains(assignment.StaffMemberId) &&
                                 assignment.IsActive &&
                                 assignment.EffectiveFrom <= request.PeriodEnd &&
                                 (assignment.EffectiveTo == null || assignment.EffectiveTo >= request.PeriodStart))
            .ToListAsync(ct);
        if (assignments.Any(assignment => assignment.EffectiveFrom > request.PeriodStart ||
                                          assignment.EffectiveTo < request.PeriodEnd))
            return new PayrollOperationResult(false,
                "A deduction assignment changes during the payroll period. Split the period at the effective date before calculating.");
        var deductionTypes = await _db.PayrollDeductionTypes.AsNoTracking()
            .Where(type => assignments.Select(assignment => assignment.DeductionTypeId).Contains(type.Id))
            .ToDictionaryAsync(type => type.Id, ct);

        var runId = Guid.NewGuid();
        var lineItems = new List<PayrollLineItem>();

        foreach (var staffMemberId in staffMemberIds)
        {
            var staffCompensations = compensations.Where(c => c.StaffMemberId == staffMemberId).ToList();
            if (staffCompensations.Count == 0)
                return new PayrollOperationResult(false, $"No compensation record covers the pay period for staff member {staffMemberId}.");

            var staffEntries = periodEntries.Where(e => e.StaffMemberId == staffMemberId).ToList();
            var time = PayrollTimeCalculator.Calculate(
                staffEntries, request.PeriodStart, request.PeriodEnd, timeZone,
                (DayOfWeek)settings.WeekStartDay, settings.OvertimeThresholdHours);
            var gross = PayrollTimeCalculator.CalculateGrossPay(
                time.Segments,
                staffCompensations,
                request.PeriodStart,
                request.PeriodEnd,
                salaryDivisor,
                settings.OvertimeMultiplier,
                staffMemberId);
            if (!gross.Success)
                return new PayrollOperationResult(false, gross.Error);

            var periodEndCompensation = PayrollTimeCalculator.FindEffectiveCompensation(staffCompensations, request.PeriodEnd);
            var snapshotCompensation = periodEndCompensation ?? staffCompensations[^1];
            var lineItem = new PayrollLineItem
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PayrollRunId = runId,
                StaffMemberId = staffMemberId,
                PayTypeSnapshot = snapshotCompensation.PayType,
                HourlyRateSnapshot = snapshotCompensation.HourlyRate,
                SalarySnapshot = snapshotCompensation.AnnualSalary,
                RegularHours = gross.RegularHours,
                OvertimeHours = gross.OvertimeHours,
                BasicPay = gross.BasicPay,
                OvertimePay = gross.OvertimePay,
                OpenEntryCount = time.OpenEntryCount,
                UnapprovedEntryCount = time.UnapprovedEntryCount,
                GrossPay = gross.GrossPay,
                CurrencyCode = currencyCode,
                TipsAllocated = await ComputeTipsAllocatedAsync(staffMemberId, request.PeriodStart, request.PeriodEnd, ct),
                CreatedAt = DateTimeOffset.UtcNow
            };

            if (settings.IncludeTipsInPayroll)
                lineItem.GrossPay += lineItem.TipsAllocated;

            var profile = profileByStaff[staffMemberId];
            var jurisdiction = jurisdictions[profile.PayrollJurisdictionId];
            var taxRules = PayrollTaxCalculator.Deserialize(jurisdiction.TaxRulesJson)!;
            var staffAssignments = assignments.Where(assignment => assignment.StaffMemberId == staffMemberId);
            var deductions = new List<PayrollDeductionSnapshot>();
            foreach (var assignment in staffAssignments)
            {
                if (!deductionTypes.TryGetValue(assignment.DeductionTypeId, out var type) || !type.IsActive)
                    return new PayrollOperationResult(false, $"Deduction type {assignment.DeductionTypeId} is missing or inactive.");
                if (type.JurisdictionId is not null && type.JurisdictionId != jurisdiction.Id)
                    continue;

                var basis = type.CalculationBasis == PayrollDeductionBasis.BasicPay
                    ? lineItem.BasicPay
                    : lineItem.GrossPay;
                var amount = type.CalculationType switch
                {
                    PayrollDeductionCalculationType.Fixed => assignment.FixedAmount!.Value,
                    PayrollDeductionCalculationType.Percentage => basis * assignment.Percentage!.Value / 100m,
                    _ => throw new ArgumentOutOfRangeException(nameof(type.CalculationType))
                };
                amount = Math.Round(amount, taxRules.CurrencyDecimalPlaces, MidpointRounding.AwayFromZero);
                deductions.Add(new PayrollDeductionSnapshot(
                    type.Code, type.Name, amount, type.IsEmployeeDeduction,
                    type.IsEmployerContribution, type.IsPreTax));
            }
            foreach (var rule in taxRules.StandardDeductions)
            {
                if (rule.AppliesToCategory is not null && rule.AppliesToCategory != profile.TaxCategory)
                    continue;
                if (deductions.Any(deduction =>
                        string.Equals(deduction.Code, rule.Code, StringComparison.OrdinalIgnoreCase)))
                    return new PayrollOperationResult(false,
                        $"Deduction {rule.Code} is configured both by the jurisdiction and as a staff assignment.");
                var basis = rule.CalculationBasis == PayrollDeductionBasis.BasicPay
                    ? lineItem.BasicPay
                    : lineItem.GrossPay;
                var amount = Math.Round(
                    basis * rule.RatePercent / 100m,
                    taxRules.CurrencyDecimalPlaces,
                    MidpointRounding.AwayFromZero);
                deductions.Add(new PayrollDeductionSnapshot(
                    rule.Code,
                    rule.Name,
                    amount,
                    rule.IsEmployeeDeduction,
                    rule.IsEmployerContribution,
                    rule.IsPreTax));
            }

            var preTaxDeductions = deductions
                .Where(deduction => deduction.IsEmployeeDeduction && deduction.IsPreTax)
                .Sum(deduction => deduction.Amount);
            var tax = PayrollTaxCalculator.Calculate(
                taxRules,
                profile.TaxResidency,
                profile.TaxCategory,
                profile.IsJuniorStaff,
                request.PeriodStart,
                request.PeriodEnd,
                periodType,
                lineItem.GrossPay,
                lineItem.BasicPay,
                lineItem.OvertimePay,
                preTaxDeductions);
            if (!tax.Success)
                return new PayrollOperationResult(false, tax.Error);

            lineItem.TaxableGross = tax.TaxableGross;
            lineItem.EmployeeTaxes = tax.EmployeeTax;
            lineItem.EmployeeDeductions = deductions
                .Where(deduction => deduction.IsEmployeeDeduction)
                .Sum(deduction => deduction.Amount);
            lineItem.EmployerContributions = deductions
                .Where(deduction => deduction.IsEmployerContribution)
                .Sum(deduction => deduction.Amount);
            lineItem.NetPay = lineItem.GrossPay - lineItem.EmployeeTaxes - lineItem.EmployeeDeductions;
            if (lineItem.NetPay < 0)
                return new PayrollOperationResult(false,
                    $"Deductions and withholding exceed gross pay for staff member {staffMemberId}.");
            lineItem.TaxJurisdictionId = jurisdiction.Id;
            lineItem.TaxRulesSnapshotJson = jurisdiction.TaxRulesJson;
            lineItem.DeductionsSnapshotJson = JsonSerializer.Serialize(deductions);
            lineItem.TaxResidencySnapshot = profile.TaxResidency.ToString();
            lineItem.TaxCategorySnapshot = profile.TaxCategory.ToString();
            lineItems.Add(lineItem);
        }

        var run = new PayrollRun
        {
            Id = runId,
            TenantId = tenantId,
            PeriodStart = request.PeriodStart,
            PeriodEnd = request.PeriodEnd,
            CurrencyCode = currencyCode,
            BaseCurrencyCode = baseCurrencyCode,
            AccrualFxRate = accrualFxRate,
            AccrualFxRateId = accrualFxRateId,
            Status = PayrollRunStatus.Draft,
            InputSnapshotHash = await ComputeInputSnapshotHashAsync(
                request.PeriodStart, request.PeriodEnd, timeZone, settings,
                currencyCode, baseCurrencyCode, accrualFxRate.Value, accrualFxRateId, ct),
            CreatedAt = DateTimeOffset.UtcNow,
            LineItems = lineItems
        };
        _db.PayrollRuns.Add(run);

        _db.PublishOutboxEvent(tenantId, "Payroll.RunCreated", new
        {
            PayrollRunId = run.Id,
            request.PeriodStart,
            request.PeriodEnd,
            CurrencyCode = currencyCode,
            StaffCount = staffMemberIds.Count
        });

        await _db.SaveChangesAsync(ct);
        return new PayrollOperationResult(true, null, run.Id);
    }

    public async Task<PayrollOperationResult> FinalizeAsync(Guid payrollRunId, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == payrollRunId, ct);
        if (run is null)
            return new PayrollOperationResult(false, "Payroll run not found.");
        if (run.Status != PayrollRunStatus.Draft)
            return new PayrollOperationResult(false, $"Cannot finalize a run in status {run.Status}.");

        var accrualIdempotencyKey = PayrollJournalIdempotencyKey(run.Id, "accrual");
        var existingAccrualJournal = await _db.JournalEntries.AsNoTracking()
            .FirstOrDefaultAsync(entry => entry.IdempotencyKey == accrualIdempotencyKey, ct);
        if (run.JournalEntryId is Guid linkedJournalId &&
            (existingAccrualJournal is null || existingAccrualJournal.Id != linkedJournalId))
            return new PayrollOperationResult(false, "The payroll run's linked accrual journal could not be verified.");
        if (run.AccrualFxRate is null)
            return new PayrollOperationResult(false, "The payroll run is missing its period-end exchange-rate snapshot.");
        if (existingAccrualJournal is null)
        {
            var timeZone = await GetTenantTimeZoneAsync(ct);
            if (timeZone is null)
                return new PayrollOperationResult(false, "Tenant payroll timezone is not configured.");
            var settings = await GetPayrollSettingsAsync(ct);
            var financeSettings = await _db.TenantFinanceSettings.AsNoTracking()
                .FirstOrDefaultAsync(item => item.TenantId == run.TenantId, ct);
            if (financeSettings is null ||
                !string.Equals(financeSettings.BaseCurrencyCode, run.BaseCurrencyCode, StringComparison.Ordinal))
                return new PayrollOperationResult(false, "Finance base currency changed after this draft was calculated. Recreate the draft.");
            var (currentFxRate, currentFxRateId) = await ResolvePayrollFxRateAsync(
                run.CurrencyCode, run.BaseCurrencyCode, run.PeriodEnd, ct);
            if (currentFxRate is null ||
                currentFxRate != run.AccrualFxRate ||
                currentFxRateId != run.AccrualFxRateId)
                return new PayrollOperationResult(false, "The approved period-end exchange rate changed after this draft was calculated. Recreate the draft.");
            var currentSnapshotHash = await ComputeInputSnapshotHashAsync(
                run.PeriodStart, run.PeriodEnd, timeZone, settings,
                run.CurrencyCode, run.BaseCurrencyCode, run.AccrualFxRate.Value, run.AccrualFxRateId, ct);
            if (!string.Equals(run.InputSnapshotHash, currentSnapshotHash, StringComparison.Ordinal))
                return new PayrollOperationResult(false, "Payroll inputs changed after this draft was calculated. Delete the draft and create a new run before finalizing.");
        }

        var unresolvedLine = await _db.Set<PayrollLineItem>().AsNoTracking()
            .Where(l => l.PayrollRunId == payrollRunId)
            .Where(l => l.OpenEntryCount > 0 || l.UnapprovedEntryCount > 0)
            .Select(l => l.StaffMemberId)
            .FirstOrDefaultAsync(ct);
        if (unresolvedLine != Guid.Empty)
            return new PayrollOperationResult(false, "Cannot finalize payroll while open or unapproved time entries remain.");

        var lines = await _db.PayrollLineItems.AsNoTracking()
            .Include(line => line.StaffMember)
            .Where(line => line.PayrollRunId == payrollRunId)
            .ToListAsync(ct);
        if (lines.Any(line => line.NetPay is null || line.TaxableGross is null || line.TaxJurisdictionId is null))
            return new PayrollOperationResult(false, "Cannot finalize payroll without approved tax rules and calculated net pay for every employee.");

        var (baseAmounts, baseAmountError) = await GetPayrollAccrualBaseAmountsAsync(run, lines, ct);
        if (baseAmounts is null)
            return new PayrollOperationResult(false, baseAmountError);
        var linkedAccrualBaseAmount = run.AccruedNetPayableBaseAmount;
        run.AccruedNetPayableBaseAmount = baseAmounts.NetPayable;

        FinanceOperationResult payrollJournal;
        if (existingAccrualJournal is not null)
        {
            if (existingAccrualJournal.SourceType != "payroll_accrual" ||
                existingAccrualJournal.JournalDate != run.PeriodEnd ||
                existingAccrualJournal.CurrencyCode != run.BaseCurrencyCode)
                return new PayrollOperationResult(false, "The existing payroll accrual journal does not match this run.");
            payrollJournal = existingAccrualJournal.Status switch
            {
                "Posted" => new FinanceOperationResult(true, null, existingAccrualJournal.Id, true),
                "Draft" => await _financeService.PostJournalAsync(existingAccrualJournal.Id, ct),
                _ => new FinanceOperationResult(false, "The existing payroll accrual journal is not in a recoverable status.")
            };
        }
        else
        {
            var (accountMapping, mappingError) = await GetPayrollAccountMappingAsync(ct);
            if (accountMapping is null)
                return new PayrollOperationResult(false, mappingError);
            payrollJournal = await CreatePayrollAccrualJournalAsync(run, lines, baseAmounts, accountMapping, ct);
        }
        if (!payrollJournal.Success)
            return new PayrollOperationResult(false, payrollJournal.Error ?? "Payroll accrual journal could not be posted.");
        if (run.JournalEntryId != payrollJournal.Id || linkedAccrualBaseAmount != run.AccruedNetPayableBaseAmount)
        {
            run.Version++;
            run.JournalEntryId = payrollJournal.Id;
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return new PayrollOperationResult(false, "The payroll run changed concurrently while saving its accrual journal.");
            }
        }
        run.JournalEntryId = payrollJournal.Id;

        var issuedAt = DateTimeOffset.UtcNow;
        var payslips = lines.Select(line =>
        {
            var pdf = PayrollPayslipPdfGenerator.Generate(
                run,
                line,
                line.StaffMember is null ? string.Empty : $"{line.StaffMember.FirstName} {line.StaffMember.LastName}",
                JsonSerializer.Deserialize<PayrollDeductionSnapshot[]>(line.DeductionsSnapshotJson ?? "[]") ?? []);
            return new PayrollPayslip
            {
                Id = Guid.NewGuid(),
                TenantId = line.TenantId,
                PayrollRunId = run.Id,
                PayrollLineItemId = line.Id,
                StaffMemberId = line.StaffMemberId,
                GrossPay = line.GrossPay,
                EmployeeTaxes = line.EmployeeTaxes,
                EmployeeDeductions = line.EmployeeDeductions,
                EmployerContributions = line.EmployerContributions,
                NetPay = line.NetPay!.Value,
                CurrencyCode = line.CurrencyCode ?? string.Empty,
                IssuedAt = issuedAt,
                PayeeSnapshotJson = JsonSerializer.Serialize(new
                {
                    line.StaffMemberId,
                    Name = line.StaffMember is null ? null : $"{line.StaffMember.FirstName} {line.StaffMember.LastName}",
                    run.PeriodStart,
                    run.PeriodEnd,
                    CurrencyCode = line.CurrencyCode
                }),
                CalculationSnapshotJson = JsonSerializer.Serialize(new
                {
                    line.BasicPay,
                    line.OvertimePay,
                    line.TaxableGross,
                    line.TaxJurisdictionId,
                    line.TaxResidencySnapshot,
                    line.TaxCategorySnapshot,
                    line.TaxRulesSnapshotJson,
                    line.DeductionsSnapshotJson
                }),
                PdfContent = pdf,
                PdfSha256 = Convert.ToHexString(SHA256.HashData(pdf))
            };
        }).ToArray();
        _db.PayrollPayslips.AddRange(payslips);
        run.Status = PayrollRunStatus.Finalized;
        run.FinalizedAt = DateTimeOffset.UtcNow;
        run.Version++;
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new PayrollOperationResult(false, "The payroll run changed concurrently. Reload it before finalizing.");
        }

        return new PayrollOperationResult(true, null, run.Id);
    }

    public async Task<PayrollOperationResult> MarkPaidAsync(
        Guid payrollRunId,
        DateOnly paymentDate,
        CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == payrollRunId, ct);
        if (run is null)
            return new PayrollOperationResult(false, "Payroll run not found.");
        if (run.Status != PayrollRunStatus.Finalized)
            return new PayrollOperationResult(false, $"Cannot mark paid a run in status {run.Status}; finalize it first.");
        if (paymentDate == default)
            return new PayrollOperationResult(false, "Payment date is required.");

        if (run.JournalEntryId is null && (await _db.PayrollLineItems
                .AnyAsync(line => line.PayrollRunId == run.Id && (line.NetPay ?? 0m) > 0m, ct)))
            return new PayrollOperationResult(false, "The finalized payroll run is missing its accrual journal.");

        var paymentIdempotencyKey = PayrollJournalIdempotencyKey(run.Id, "payment");
        var existingPaymentJournal = await _db.JournalEntries.AsNoTracking()
            .FirstOrDefaultAsync(entry => entry.IdempotencyKey == paymentIdempotencyKey, ct);
        if (run.PaymentJournalEntryId is Guid linkedPaymentJournalId &&
            (existingPaymentJournal is null || existingPaymentJournal.Id != linkedPaymentJournalId))
            return new PayrollOperationResult(false, "The payroll run's linked payment journal could not be verified.");

        var financeSettings = await _db.TenantFinanceSettings.AsNoTracking()
            .FirstOrDefaultAsync(settings => settings.TenantId == run.TenantId, ct);
        if (financeSettings is null)
            return new PayrollOperationResult(false, "Finance settings were not initialized for this tenant.");
        if (existingPaymentJournal is null &&
            !string.Equals(financeSettings.BaseCurrencyCode, run.BaseCurrencyCode, StringComparison.Ordinal))
            return new PayrollOperationResult(false, "Finance base currency changed after accrual. The run cannot be marked paid.");
        var baseScale = await GetCurrencyScaleAsync(run.BaseCurrencyCode, ct);
        if (baseScale is null)
            return new PayrollOperationResult(false, "The payroll run base currency is not a supported ISO currency.");

        var netPay = await _db.PayrollLineItems.AsNoTracking()
            .Where(line => line.PayrollRunId == run.Id)
            .SumAsync(line => line.NetPay ?? 0m, ct);
        var effectivePaymentDate = run.PaymentDate ?? paymentDate;
        if (run.PaymentFxRate is null)
        {
            var (paymentFxRate, paymentFxRateId) = await ResolvePayrollFxRateAsync(
                run.CurrencyCode, run.BaseCurrencyCode, effectivePaymentDate, ct);
            if (paymentFxRate is null)
                return new PayrollOperationResult(false,
                    $"No approved {run.CurrencyCode} to {run.BaseCurrencyCode} exchange rate is effective on the payment date.");

            var accruedNetPayableBase = run.AccruedNetPayableBaseAmount;
            if (netPay > 0m && accruedNetPayableBase is null)
                return new PayrollOperationResult(false, "The finalized payroll run is missing its accrued base-currency net payable.");
            var paymentNetPayableBase = ConvertPayrollToBase(netPay, paymentFxRate.Value, baseScale.Value);
            if (netPay > 0m && paymentNetPayableBase <= 0m)
                return new PayrollOperationResult(false, "The net payment is too small to represent in the Finance base currency.");
            var fxDifference = paymentNetPayableBase - (accruedNetPayableBase ?? 0m);
            if (fxDifference != 0m)
            {
                var fxAccountId = fxDifference > 0m
                    ? financeSettings.RealizedFxLossAccountId
                    : financeSettings.RealizedFxGainAccountId;
                var fxAccountType = fxDifference > 0m ? "Expense" : "Revenue";
                var fxNormalBalance = fxDifference > 0m ? "Debit" : "Credit";
                var validFxAccount = fxAccountId is Guid accountId &&
                    await _db.ChartOfAccounts.AsNoTracking().AnyAsync(account =>
                        account.Id == accountId &&
                        account.VenueId == null &&
                        account.IsActive &&
                        account.AccountType == fxAccountType &&
                        account.NormalBalance == fxNormalBalance,
                        ct);
                if (!validFxAccount)
                    return new PayrollOperationResult(false,
                        $"Configure an active tenant-wide realized FX {(fxDifference > 0m ? "loss" : "gain")} account before marking this payroll paid.");
            }

            run.PaymentDate = effectivePaymentDate;
            run.PaymentFxRate = paymentFxRate;
            run.PaymentFxRateId = paymentFxRateId;
            run.PaymentFxDifferenceBaseAmount = fxDifference;
            run.Version++;
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return new PayrollOperationResult(false, "The payroll run changed concurrently while saving its payment exchange-rate snapshot.");
            }
        }
        else if (run.PaymentDate is null || run.PaymentFxDifferenceBaseAmount is null)
        {
            return new PayrollOperationResult(false, "The payroll run has an incomplete payment exchange-rate snapshot.");
        }

        if (netPay > 0)
        {
            var paymentBaseAmount = ConvertPayrollToBase(netPay, run.PaymentFxRate!.Value, baseScale.Value);
            var accruedBaseAmount = run.AccruedNetPayableBaseAmount!.Value;
            var fxDifference = run.PaymentFxDifferenceBaseAmount!.Value;
            FinanceOperationResult paymentJournal;
            if (existingPaymentJournal is not null)
            {
                if (existingPaymentJournal.SourceType != "payroll_payment" ||
                    existingPaymentJournal.JournalDate != run.PaymentDate ||
                    existingPaymentJournal.CurrencyCode != run.BaseCurrencyCode)
                    return new PayrollOperationResult(false, "The existing payroll payment journal does not match this run.");
                paymentJournal = existingPaymentJournal.Status switch
                {
                    "Posted" => new FinanceOperationResult(true, null, existingPaymentJournal.Id, true),
                    "Draft" => await _financeService.PostJournalAsync(existingPaymentJournal.Id, ct),
                    _ => new FinanceOperationResult(false, "The existing payroll payment journal is not in a recoverable status.")
                };
            }
            else
            {
                var (accountMapping, mappingError) = await GetPayrollAccountMappingAsync(ct);
                if (accountMapping is null)
                    return new PayrollOperationResult(false, mappingError);
                var fxAccountId = fxDifference > 0m
                    ? financeSettings.RealizedFxLossAccountId
                    : fxDifference < 0m
                        ? financeSettings.RealizedFxGainAccountId
                        : null;
                paymentJournal = await CreatePayrollPaymentJournalAsync(
                    run, accruedBaseAmount, paymentBaseAmount, fxDifference,
                    fxAccountId, accountMapping, ct);
            }
            if (!paymentJournal.Success || paymentJournal.Id is null)
                return new PayrollOperationResult(false, paymentJournal.Error ?? "Payroll payment journal could not be posted.");
            if (run.PaymentJournalEntryId != paymentJournal.Id)
            {
                run.PaymentJournalEntryId = paymentJournal.Id;
                run.Version++;
                try
                {
                    await _db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return new PayrollOperationResult(false, "The payroll run changed concurrently while saving its payment journal.");
                }
            }
        }
        run.Status = PayrollRunStatus.Paid;
        run.PaidAt = DateTimeOffset.UtcNow;
        run.Version++;
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new PayrollOperationResult(false, "The payroll run changed concurrently. Reload it before marking it paid.");
        }

        return new PayrollOperationResult(true, null, run.Id);
    }

    public async Task<PayrollOperationResult> VoidAsync(Guid payrollRunId, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == payrollRunId, ct);
        if (run is null)
            return new PayrollOperationResult(false, "Payroll run not found.");
        if (run.Status != PayrollRunStatus.Draft)
            return new PayrollOperationResult(false, "Only draft payroll runs can be voided. Finalized runs have issued immutable payslips.");
        if (run.JournalEntryId is not null)
            return new PayrollOperationResult(false, "This draft already has a posted accrual journal. Retry finalization before changing its lifecycle.");

        run.Status = PayrollRunStatus.Voided;
        run.Version++;
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new PayrollOperationResult(false, "The payroll run changed concurrently. Reload it before voiding.");
        }

        return new PayrollOperationResult(true, null, run.Id);
    }

    private async Task<(PayrollAccountMapping? Mapping, string? Error)> GetPayrollAccountMappingAsync(
        CancellationToken ct)
    {
        var mapping = await _db.PayrollAccountMappings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (mapping is null)
            return (null, "Configure payroll Finance account mappings before finalizing or paying a payroll run.");

        var requirements = new[]
        {
            (Id: mapping.WageExpenseAccountId, AccountType: "Expense", NormalBalance: "Debit"),
            (Id: mapping.EmployerContributionExpenseAccountId, AccountType: "Expense", NormalBalance: "Debit"),
            (Id: mapping.EmployeeTaxPayableAccountId, AccountType: "Liability", NormalBalance: "Credit"),
            (Id: mapping.EmployeeDeductionPayableAccountId, AccountType: "Liability", NormalBalance: "Credit"),
            (Id: mapping.NetPayableAccountId, AccountType: "Liability", NormalBalance: "Credit"),
            (Id: mapping.PaymentAssetAccountId, AccountType: "Asset", NormalBalance: "Debit")
        };
        var accountIds = requirements.Select(requirement => requirement.Id).Distinct().ToArray();
        var accountIdList = accountIds.ToList();
        var accounts = await _db.ChartOfAccounts.AsNoTracking()
            .Where(account => accountIdList.Contains(account.Id) && account.IsActive && account.VenueId == null)
            .ToDictionaryAsync(account => account.Id, ct);
        if (requirements.Any(requirement => !accounts.TryGetValue(requirement.Id, out var account) ||
                                             account.AccountType != requirement.AccountType ||
                                             account.NormalBalance != requirement.NormalBalance))
            return (null, "Payroll account mappings must point to active, tenant-wide accounts with the required account types and normal balances.");
        return (mapping, null);
    }

    private async Task<(PayrollAccrualBaseAmounts? Amounts, string? Error)> GetPayrollAccrualBaseAmountsAsync(
        PayrollRun run,
        IReadOnlyCollection<PayrollLineItem> lines,
        CancellationToken ct)
    {
        var gross = lines.Sum(line => line.GrossPay);
        var employerContributions = lines.Sum(line => line.EmployerContributions);
        var employeeTaxes = lines.Sum(line => line.EmployeeTaxes);
        var employeeDeductions = lines.Sum(line => line.EmployeeDeductions);
        var netPay = lines.Sum(line => line.NetPay ?? 0m);
        if (gross + employerContributions != employeeTaxes + employeeDeductions + netPay)
            return (null, "Payroll totals do not reconcile; the accrual journal was not created.");
        if (run.AccrualFxRate is not decimal fxRate)
            return (null, "The payroll run is missing its period-end exchange-rate snapshot.");
        var baseScale = await GetCurrencyScaleAsync(run.BaseCurrencyCode, ct);
        if (baseScale is null)
            return (null, "The payroll run base currency is not a supported ISO currency.");

        var baseGross = ConvertPayrollToBase(gross, fxRate, baseScale.Value);
        var baseEmployerContributions = ConvertPayrollToBase(employerContributions, fxRate, baseScale.Value);
        var baseEmployeeTaxes = ConvertPayrollToBase(employeeTaxes, fxRate, baseScale.Value);
        var baseEmployeeDeductions = ConvertPayrollToBase(employeeDeductions, fxRate, baseScale.Value);
        var baseNetPay = baseGross + baseEmployerContributions - baseEmployeeTaxes - baseEmployeeDeductions;
        if (baseNetPay < 0)
            return (null, "Payroll totals do not reconcile at base-currency precision.");
        if ((gross > 0m && baseGross <= 0m) ||
            (employerContributions > 0m && baseEmployerContributions <= 0m) ||
            (employeeTaxes > 0m && baseEmployeeTaxes <= 0m) ||
            (employeeDeductions > 0m && baseEmployeeDeductions <= 0m) ||
            (netPay > 0m && baseNetPay <= 0m))
            return (null, "A payroll amount is too small to represent at the Finance base-currency precision.");
        return (new PayrollAccrualBaseAmounts(
            baseGross, baseEmployerContributions, baseEmployeeTaxes, baseEmployeeDeductions, baseNetPay), null);
    }

    private async Task<FinanceOperationResult> CreatePayrollAccrualJournalAsync(
        PayrollRun run,
        IReadOnlyCollection<PayrollLineItem> lines,
        PayrollAccrualBaseAmounts amounts,
        PayrollAccountMapping mapping,
        CancellationToken ct)
    {
        if (lines.All(line => line.GrossPay == 0m && line.EmployerContributions == 0m &&
                              line.EmployeeTaxes == 0m && line.EmployeeDeductions == 0m &&
                              (line.NetPay ?? 0m) == 0m))
            return new FinanceOperationResult(true, null);

        var journalLines = new List<JournalLineRequest>();
        AddJournalLine(journalLines, mapping.WageExpenseAccountId, amounts.Gross, debit: true, "Gross payroll expense");
        AddJournalLine(journalLines, mapping.EmployerContributionExpenseAccountId,
            amounts.EmployerContributions, debit: true, "Employer payroll contributions");
        AddJournalLine(journalLines, mapping.EmployeeTaxPayableAccountId,
            amounts.EmployeeTaxes, debit: false, "Employee tax withholding payable");
        AddJournalLine(journalLines, mapping.EmployeeDeductionPayableAccountId,
            amounts.EmployeeDeductions, debit: false, "Employee deductions payable");
        AddJournalLine(journalLines, mapping.NetPayableAccountId, amounts.NetPayable, debit: false, "Net wages payable");
        var draft = await _financeService.CreatePayrollJournalDraftAsync(
            new CreateJournalDraftRequest(
                PayrollJournalIdempotencyKey(run.Id, "accrual"),
                run.PeriodEnd,
                null,
                $"Payroll accrual {run.PeriodStart:yyyy-MM-dd} to {run.PeriodEnd:yyyy-MM-dd} ({run.CurrencyCode} to {run.BaseCurrencyCode} at {run.AccrualFxRate})",
                journalLines),
            ct);
        if (!draft.Success || draft.Id is null)
            return draft;
        return await _financeService.PostJournalAsync(draft.Id.Value, ct);
    }

    private async Task<FinanceOperationResult> CreatePayrollPaymentJournalAsync(
        PayrollRun run,
        decimal accruedNetPayableBaseAmount,
        decimal paymentNetPayableBaseAmount,
        decimal fxDifference,
        Guid? fxAccountId,
        PayrollAccountMapping mapping,
        CancellationToken ct)
    {
        var journalLines = new List<JournalLineRequest>();
        AddJournalLine(journalLines, mapping.NetPayableAccountId,
            accruedNetPayableBaseAmount, debit: true, "Clear net wages payable");
        AddJournalLine(journalLines, mapping.PaymentAssetAccountId,
            paymentNetPayableBaseAmount, debit: false, "Payroll payment from mapped cash or bank account");
        if (fxDifference != 0m)
        {
            if (fxAccountId is not Guid validFxAccountId)
                return new FinanceOperationResult(false, "A realized FX account is required to post the payroll payment difference.");
            if (fxDifference > 0m)
                AddJournalLine(journalLines, validFxAccountId, fxDifference, debit: true, "Realized payroll FX loss");
            else
                AddJournalLine(journalLines, validFxAccountId, -fxDifference, debit: false, "Realized payroll FX gain");
        }

        var draft = await _financeService.CreatePayrollPaymentJournalDraftAsync(
            new CreateJournalDraftRequest(
                PayrollJournalIdempotencyKey(run.Id, "payment"),
                run.PaymentDate!.Value,
                null,
                $"Payroll payment {run.PeriodStart:yyyy-MM-dd} to {run.PeriodEnd:yyyy-MM-dd} ({run.CurrencyCode} to {run.BaseCurrencyCode} at {run.PaymentFxRate})",
                journalLines),
            ct);
        if (!draft.Success || draft.Id is null)
            return draft;
        return await _financeService.PostJournalAsync(draft.Id.Value, ct);
    }

    private static void AddJournalLine(
        ICollection<JournalLineRequest> lines,
        Guid accountId,
        decimal amount,
        bool debit,
        string memo)
    {
        if (amount <= 0m)
            return;
        lines.Add(new JournalLineRequest(
            accountId,
            debit ? amount : 0m,
            debit ? 0m : amount,
            memo));
    }

    private static decimal ConvertPayrollToBase(decimal amount, decimal rate, int baseScale) =>
        decimal.Round(amount * rate, baseScale, MidpointRounding.AwayFromZero);

    private static Guid PayrollJournalIdempotencyKey(Guid payrollRunId, string action)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{payrollRunId:D}:payroll:{action}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private async Task<TimeZoneInfo?> GetTenantTimeZoneAsync(CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return null;

        var timeZoneId = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == _tenantContext.TenantId.Value)
            .Select(tenant => tenant.TimeZone)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(timeZoneId))
            return null;

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }

    private async Task<string> ComputeInputSnapshotHashAsync(
        DateOnly periodStart,
        DateOnly periodEnd,
        TimeZoneInfo timeZone,
        TenantPayrollSettings settings,
        string currencyCode,
        string baseCurrencyCode,
        decimal accrualFxRate,
        Guid? accrualFxRateId,
        CancellationToken ct)
    {
        var (startUtc, endUtc) = PayrollTimeCalculator.GetOvertimeInputWindow(
            periodStart, periodEnd, timeZone, (DayOfWeek)settings.WeekStartDay);
        var entries = await _db.TimeClockEntries.AsNoTracking()
            .Where(entry => entry.ClockInTime < endUtc &&
                            (entry.ClockOutTime == null || entry.ClockOutTime > startUtc))
            .OrderBy(entry => entry.Id)
            .Select(entry => new
            {
                entry.Id,
                entry.StaffMemberId,
                entry.ClockInTime,
                entry.ClockOutTime,
                entry.ApprovedAt,
                entry.BreakStartTime,
                entry.BreakEndTime,
                entry.CorrectedAt,
                entry.CorrectionReason
            })
            .ToListAsync(ct);
        var compensation = await _db.StaffCompensations.AsNoTracking()
            .Where(item => item.EffectiveFrom <= periodEnd &&
                           (item.EffectiveTo == null || item.EffectiveTo >= periodStart))
            .OrderBy(item => item.StaffMemberId)
            .ThenBy(item => item.EffectiveFrom)
            .Select(item => new
            {
                item.Id,
                item.StaffMemberId,
                item.PayType,
                item.HourlyRate,
                item.AnnualSalary,
                item.EffectiveFrom,
                item.EffectiveTo
            })
            .ToListAsync(ct);
        var tips = await _db.Orders.AsNoTracking()
            .Where(order => order.Status == OrderStatus.Completed &&
                            order.PlacedAt >= startUtc && order.PlacedAt < endUtc)
            .OrderBy(order => order.Id)
            .Select(order => new { order.Id, order.ServedByStaffMemberId, order.TipAmount, order.PlacedAt })
            .ToListAsync(ct);
        var payPeriod = await _db.Set<TenantPayPeriodConfig>().AsNoTracking()
            .FirstOrDefaultAsync(config => config.TenantId == _tenantContext.TenantId, ct);
        var profiles = await _db.StaffPayrollProfiles.AsNoTracking()
            .Where(profile => profile.EffectiveFrom <= periodEnd &&
                              (profile.EffectiveTo == null || profile.EffectiveTo >= periodStart))
            .OrderBy(profile => profile.StaffMemberId)
            .ThenBy(profile => profile.EffectiveFrom)
            .ToListAsync(ct);
        var jurisdictionIds = profiles.Select(profile => profile.PayrollJurisdictionId).Distinct().ToList();
        var jurisdictions = await _db.PayrollJurisdictions.AsNoTracking()
            .Where(jurisdiction => jurisdictionIds.Contains(jurisdiction.Id))
            .OrderBy(jurisdiction => jurisdiction.Id)
            .Select(jurisdiction => new
            {
                jurisdiction.Id,
                jurisdiction.CountryCode,
                jurisdiction.RegionCode,
                jurisdiction.CurrencyCode,
                jurisdiction.TaxYear,
                jurisdiction.TaxRulesJson,
                jurisdiction.IsActive,
                jurisdiction.EffectiveFrom,
                jurisdiction.EffectiveTo,
                jurisdiction.RulesVersion,
                jurisdiction.Status
            })
            .ToListAsync(ct);
        var assignments = await _db.StaffDeductionAssignments.AsNoTracking()
            .Where(assignment => assignment.IsActive &&
                                 assignment.EffectiveFrom <= periodEnd &&
                                 (assignment.EffectiveTo == null || assignment.EffectiveTo >= periodStart))
            .OrderBy(assignment => assignment.StaffMemberId)
            .ThenBy(assignment => assignment.DeductionTypeId)
            .Select(assignment => new
            {
                assignment.Id,
                assignment.StaffMemberId,
                assignment.DeductionTypeId,
                assignment.FixedAmount,
                assignment.Percentage,
                assignment.EffectiveFrom,
                assignment.EffectiveTo
            })
            .ToListAsync(ct);
        var deductionTypeIds = assignments.Select(assignment => assignment.DeductionTypeId).Distinct().ToList();
        var deductionTypes = await _db.PayrollDeductionTypes.AsNoTracking()
            .Where(type => deductionTypeIds.Contains(type.Id))
            .OrderBy(type => type.Id)
            .Select(type => new
            {
                type.Id,
                type.Code,
                type.Name,
                type.CalculationType,
                type.CalculationBasis,
                type.JurisdictionId,
                type.IsEmployeeDeduction,
                type.IsEmployerContribution,
                type.IsPreTax,
                type.IsActive
            })
            .ToListAsync(ct);

        var snapshot = JsonSerializer.Serialize(new
        {
            periodStart,
            periodEnd,
            timeZone = timeZone.Id,
            currencyCode,
            baseCurrencyCode,
            accrualFxRate,
            accrualFxRateId,
            settings.OvertimeThresholdHours,
            settings.OvertimeMultiplier,
            settings.IncludeTipsInPayroll,
            settings.WeekStartDay,
            PayPeriodType = payPeriod?.PeriodType,
            AnchorStartDate = payPeriod?.AnchorStartDate,
            Entries = entries,
            Compensation = compensation,
            Tips = tips,
            StaffPayrollProfiles = profiles,
            PayrollJurisdictions = jurisdictions,
            DeductionAssignments = assignments,
            DeductionTypes = deductionTypes
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)));
    }

    private async Task<int?> GetCurrencyScaleAsync(string currencyCode, CancellationToken ct)
    {
        var minorUnits = await _db.IsoCurrencies.AsNoTracking()
            .Where(currency => currency.Code == currencyCode)
            .Select(currency => currency.MinorUnits)
            .FirstOrDefaultAsync(ct);
        return int.TryParse(minorUnits, System.Globalization.NumberStyles.None,
                   System.Globalization.CultureInfo.InvariantCulture, out var scale) &&
               scale is >= 0 and <= 4
            ? scale
            : null;
    }

    private async Task<(decimal? Rate, Guid? RateId)> ResolvePayrollFxRateAsync(
        string sourceCurrency,
        string baseCurrency,
        DateOnly effectiveDate,
        CancellationToken ct)
    {
        if (sourceCurrency == baseCurrency)
            return (1m, null);

        var rate = await _db.TenantExchangeRates.AsNoTracking()
            .Where(item => item.SourceCurrencyCode == sourceCurrency &&
                           item.TargetCurrencyCode == baseCurrency &&
                           item.Status == "Approved" &&
                           item.EffectiveFrom <= effectiveDate)
            .OrderByDescending(item => item.EffectiveFrom)
            .Select(item => new { item.Id, item.Rate })
            .FirstOrDefaultAsync(ct);
        return rate is null ? (null, null) : (rate.Rate, rate.Id);
    }
}
