using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Payroll;

public record RunPayrollRequest(DateOnly PeriodStart, DateOnly PeriodEnd);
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
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public PayrollService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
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
    /// Reads the tenant's overtime, week-start, and tip settings, falling back to defaults for an unconfigured tenant.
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
        if (_tenantContext.TenantId is null)
            throw new InvalidOperationException("No tenant resolved for this request.");
        if (weekStartDay is < 0 or > 6)
            throw new ArgumentOutOfRangeException(nameof(weekStartDay));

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
        var currencyCode = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.CurrencyCode)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(currencyCode))
            return new PayrollOperationResult(false, "Tenant base currency is not configured.");

        var existing = await _db.Set<PayrollRun>().AsNoTracking()
            .AnyAsync(r => r.PeriodStart == request.PeriodStart && r.PeriodEnd == request.PeriodEnd, ct);
        if (existing)
            return new PayrollOperationResult(false, "A payroll run already exists for this exact period.");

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

        var profileByStaff = profiles.ToDictionary(profile => profile.StaffMemberId);
        var jurisdictions = await _db.PayrollJurisdictions.AsNoTracking()
            .Where(jurisdiction => profiles.Select(profile => profile.PayrollJurisdictionId).Contains(jurisdiction.Id))
            .ToDictionaryAsync(jurisdiction => jurisdiction.Id, ct);
        foreach (var profile in profiles)
        {
            if (!jurisdictions.TryGetValue(profile.PayrollJurisdictionId, out var jurisdiction) ||
                jurisdiction.Status != PayrollJurisdictionStatus.Approved ||
                !jurisdiction.IsActive ||
                jurisdiction.TaxYear != request.PeriodEnd.Year ||
                jurisdiction.CurrencyCode != currencyCode ||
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
            Status = PayrollRunStatus.Draft,
            InputSnapshotHash = await ComputeInputSnapshotHashAsync(
                request.PeriodStart, request.PeriodEnd, timeZone, settings, ct),
            CreatedAt = DateTimeOffset.UtcNow,
            LineItems = lineItems
        };
        _db.PayrollRuns.Add(run);

        _db.PublishOutboxEvent(tenantId, "Payroll.RunCreated", new
        {
            PayrollRunId = run.Id,
            request.PeriodStart,
            request.PeriodEnd,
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

        var timeZone = await GetTenantTimeZoneAsync(ct);
        if (timeZone is null)
            return new PayrollOperationResult(false, "Tenant payroll timezone is not configured.");
        var settings = await GetPayrollSettingsAsync(ct);
        var currentSnapshotHash = await ComputeInputSnapshotHashAsync(
            run.PeriodStart, run.PeriodEnd, timeZone, settings, ct);
        if (!string.Equals(run.InputSnapshotHash, currentSnapshotHash, StringComparison.Ordinal))
            return new PayrollOperationResult(false, "Payroll inputs changed after this draft was calculated. Delete the draft and create a new run before finalizing.");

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

        var issuedAt = DateTimeOffset.UtcNow;
        _db.PayrollPayslips.AddRange(lines.Select(line => new PayrollPayslip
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
            })
        }));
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

    public async Task<PayrollOperationResult> MarkPaidAsync(Guid payrollRunId, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == payrollRunId, ct);
        if (run is null)
            return new PayrollOperationResult(false, "Payroll run not found.");
        if (run.Status != PayrollRunStatus.Finalized)
            return new PayrollOperationResult(false, $"Cannot mark paid a run in status {run.Status}; finalize it first.");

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
        var currencyCode = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == _tenantContext.TenantId)
            .Select(tenant => tenant.CurrencyCode)
            .FirstOrDefaultAsync(ct);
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
}
