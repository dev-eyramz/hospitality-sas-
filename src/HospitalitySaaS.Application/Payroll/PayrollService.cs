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
/// GROSS pay computation only. No tax withholding, no net pay — see
/// 024_payroll.sql's file header for why that's a deliberate boundary,
/// not a missing feature to apologize for. What this DOES compute
/// correctly: actual hours worked (from clock-in/clock-out pairs, not
/// scheduled hours — someone who stayed late or left early gets paid
/// for what they actually worked), weekly overtime at 1.5x (the FLSA
/// federal US default; other jurisdictions have different rules —
/// California daily overtime and double-time, for instance, aren't
/// modeled), and salary proration by pay period type.
///
/// KNOWN SIMPLIFICATION: if an hourly employee's rate changes mid-
/// period (a raise effective partway through the pay period), this
/// uses the rate in effect at period end for the WHOLE period rather
/// than splitting the line item across both rates. A fully correct
/// implementation would produce two line items in that case. Stated
/// limitation, not a silent one — see RunPayrollAsync.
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
        var periodStartUtc = new DateTimeOffset(periodStart.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var periodEndUtc = new DateTimeOffset(periodEnd.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);

        var entries = await _db.Set<TimeClockEntry>().AsNoTracking()
            .Where(e => e.StaffMemberId == staffMemberId)
            .Where(e => e.ClockInTime >= periodStartUtc && e.ClockInTime <= periodEndUtc)
            .ToListAsync(ct);

        var openCount = entries.Count(e => e.ClockOutTime is null);
        var completed = entries.Where(e => e.ClockOutTime is not null).ToList();
        var unapprovedCount = completed.Count(e => e.ApprovedAt is null);

        var byWeek = completed
            .GroupBy(e => e.ClockInTime.Date.AddDays(-(int)e.ClockInTime.DayOfWeek))
            .Select(g => g.Sum(e => (decimal)(e.ClockOutTime!.Value - e.ClockInTime).TotalHours));

        decimal regular = 0, overtime = 0;
        foreach (var weekHours in byWeek)
        {
            if (weekHours <= overtimeThresholdHours)
            {
                regular += weekHours;
            }
            else
            {
                regular += overtimeThresholdHours;
                overtime += weekHours - overtimeThresholdHours;
            }
        }

        return new TimesheetLine(Math.Round(regular, 2), Math.Round(overtime, 2), openCount, unapprovedCount);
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

    public async Task UpdatePayrollSettingsAsync(decimal overtimeThresholdHours, decimal overtimeMultiplier, bool includeTipsInPayroll, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return;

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
        var periodStartUtc = new DateTimeOffset(periodStart.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var periodEndUtc = new DateTimeOffset(periodEnd.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);

        return await _db.Set<Order>().AsNoTracking()
            .Where(o => o.ServedByStaffMemberId == staffMemberId && o.Status == OrderStatus.Completed)
            .Where(o => o.PlacedAt >= periodStartUtc && o.PlacedAt <= periodEndUtc)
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

        var periodStartUtc = new DateTimeOffset(request.PeriodStart.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var periodEndUtc = new DateTimeOffset(request.PeriodEnd.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);

        var staffWithClockedHours = await _db.Set<TimeClockEntry>().AsNoTracking()
            .Where(e => e.ClockInTime >= periodStartUtc && e.ClockInTime <= periodEndUtc)
            .Select(e => e.StaffMemberId)
            .Distinct()
            .ToListAsync(ct);

        var staffWithSalary = await _db.Set<StaffCompensation>().AsNoTracking()
            .Where(c => c.PayType == PayType.Salary)
            .Where(c => c.EffectiveFrom <= request.PeriodEnd && (c.EffectiveTo == null || c.EffectiveTo >= request.PeriodStart))
            .Select(c => c.StaffMemberId)
            .Distinct()
            .ToListAsync(ct);

        var staffMemberIds = staffWithClockedHours.Union(staffWithSalary).ToList();
        if (staffMemberIds.Count == 0)
            return new PayrollOperationResult(false, "No staff had clocked hours or active salary compensation in this period.");

        var run = new PayrollRun
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PeriodStart = request.PeriodStart,
            PeriodEnd = request.PeriodEnd,
            Status = PayrollRunStatus.Draft,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.Set<PayrollRun>().Add(run);

        var settings = await GetPayrollSettingsAsync(ct);

        foreach (var staffMemberId in staffMemberIds)
        {
            var compensation = await GetCompensationEffectiveOnAsync(staffMemberId, request.PeriodEnd, ct);
            if (compensation is null)
                continue; // worked/paid in this window but has no compensation record at all — a data-entry gap for a manager to fix, not this run's job to guess at

            var lineItem = new PayrollLineItem
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PayrollRunId = run.Id,
                StaffMemberId = staffMemberId,
                PayTypeSnapshot = compensation.PayType,
                HourlyRateSnapshot = compensation.HourlyRate,
                SalarySnapshot = compensation.AnnualSalary,
                CreatedAt = DateTimeOffset.UtcNow
            };

            if (compensation.PayType == PayType.Hourly)
            {
                var timesheet = await ComputeTimesheetAsync(staffMemberId, request.PeriodStart, request.PeriodEnd, settings.OvertimeThresholdHours, ct);
                lineItem.RegularHours = timesheet.RegularHours;
                lineItem.OvertimeHours = timesheet.OvertimeHours;
                lineItem.OpenEntryCount = timesheet.OpenEntryCount;
                lineItem.UnapprovedEntryCount = timesheet.UnapprovedEntryCount;
                lineItem.GrossPay = Math.Round(
                    timesheet.RegularHours * compensation.HourlyRate!.Value +
                    timesheet.OvertimeHours * compensation.HourlyRate.Value * settings.OvertimeMultiplier, 2);
            }
            else
            {
                lineItem.GrossPay = await ProrateSalaryAsync(compensation.AnnualSalary!.Value, request.PeriodStart, request.PeriodEnd, ct);
            }

            lineItem.TipsAllocated = await ComputeTipsAllocatedAsync(staffMemberId, request.PeriodStart, request.PeriodEnd, ct);
            if (settings.IncludeTipsInPayroll)
                lineItem.GrossPay += lineItem.TipsAllocated;

            _db.Set<PayrollLineItem>().Add(lineItem);
        }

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

    /// <summary>
    /// Prorates by the tenant's configured pay period convention when
    /// one exists (annual/26 for biweekly, annual/24 for semi-monthly,
    /// etc. — NOT by counting actual calendar days, since a biweekly
    /// salaried employee's paycheck is the same amount regardless of
    /// whether that particular period happens to span a leap day).
    /// Falls back to a day-count approximation (annual/365 × days) if
    /// the tenant hasn't configured a pay period type — stated as an
    /// approximation, not hidden as if it were exact.
    /// </summary>
    private async Task<decimal> ProrateSalaryAsync(decimal annualSalary, DateOnly periodStart, DateOnly periodEnd, CancellationToken ct)
    {
        var config = await _db.Set<TenantPayPeriodConfig>().AsNoTracking()
            .FirstOrDefaultAsync(c => c.TenantId == _tenantContext.TenantId, ct);

        if (config is not null)
        {
            var divisor = config.PeriodType switch
            {
                PayPeriodType.Weekly => 52m,
                PayPeriodType.Biweekly => 26m,
                PayPeriodType.SemiMonthly => 24m,
                PayPeriodType.Monthly => 12m,
                _ => 12m
            };
            return Math.Round(annualSalary / divisor, 2);
        }

        var days = periodEnd.DayNumber - periodStart.DayNumber + 1;
        return Math.Round(annualSalary / 365m * days, 2);
    }
}
