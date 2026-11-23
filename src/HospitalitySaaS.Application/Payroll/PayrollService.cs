using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HospitalitySaaS.Application.Shifts;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Payroll;

public record RunPayrollRequest(DateOnly PeriodStart, DateOnly PeriodEnd);
public record PayrollOperationResult(bool Success, string? Error, Guid? PayrollRunId = null);

public record TimesheetLine(decimal RegularHours, decimal OvertimeHours, int OpenEntryCount, int UnapprovedEntryCount);

/// <summary>
/// Calculates gross payroll from timezone-aware clock-time overlaps and effective-dated compensation.
/// Jurisdiction-specific withholding remains separate until an approved ruleset is configured.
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
    /// Sums completed (clocked-out) time entries within [periodStart,
    /// periodEnd], splitting into regular/overtime using the SAME
    /// Sunday-starting week boundary ShiftSchedulingRules uses for its
    /// scheduling-time overtime warning — so a shift that triggered an
    /// overtime warning when it was scheduled lands in the same week
    /// bucket when it's actually paid. Entries still open (no
    /// clock-out) or not yet manager-approved (see
    /// 044_time_clock_approval.sql) within the period are surfaced as
    /// counts, not silently included, excluded, or blocked — hours are
    /// computed from EVERY completed entry regardless of approval
    /// status (an unapproved entry's hours still count toward the
    /// total), and UnapprovedEntryCount exists so whoever finalizes
    /// the run can see "12 of these entries haven't been approved yet"
    /// and decide whether that's fine or worth chasing down first —
    /// same "flag for a human, don't guess or silently gate" posture
    /// OpenEntryCount already established for missing clock-outs.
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
    /// Closes "Overtime rules configuration" — reads
    /// tenant_payroll_settings (050_payroll_overtime_rules_and_tip_allocation.sql),
    /// falling back to this class's original built-in defaults
    /// (40hrs/1.5x, tips excluded) when a tenant has never configured
    /// their own. Public so PayrollSettingsController can show/edit the
    /// resolved values (including the fallback case) without
    /// duplicating this logic.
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
                OpenEntryCount = time.OpenEntryCount,
                UnapprovedEntryCount = time.UnapprovedEntryCount,
                GrossPay = gross.GrossPay,
                TipsAllocated = await ComputeTipsAllocatedAsync(staffMemberId, request.PeriodStart, request.PeriodEnd, ct),
                CreatedAt = DateTimeOffset.UtcNow
            };

            if (settings.IncludeTipsInPayroll)
                lineItem.GrossPay += lineItem.TipsAllocated;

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

        run.Status = PayrollRunStatus.Finalized;
        run.FinalizedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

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
        await _db.SaveChangesAsync(ct);

        return new PayrollOperationResult(true, null, run.Id);
    }

    public async Task<PayrollOperationResult> VoidAsync(Guid payrollRunId, CancellationToken ct)
    {
        var run = await _db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == payrollRunId, ct);
        if (run is null)
            return new PayrollOperationResult(false, "Payroll run not found.");
        if (run.Status == PayrollRunStatus.Paid)
            return new PayrollOperationResult(false, "Cannot void a run that has already been marked as paid.");

        run.Status = PayrollRunStatus.Voided;
        await _db.SaveChangesAsync(ct);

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

        var snapshot = JsonSerializer.Serialize(new
        {
            periodStart,
            periodEnd,
            timeZone = timeZone.Id,
            settings.OvertimeThresholdHours,
            settings.OvertimeMultiplier,
            settings.IncludeTipsInPayroll,
            settings.WeekStartDay,
            PayPeriodType = payPeriod?.PeriodType,
            AnchorStartDate = payPeriod?.AnchorStartDate,
            Entries = entries,
            Compensation = compensation,
            Tips = tips
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)));
    }
}
