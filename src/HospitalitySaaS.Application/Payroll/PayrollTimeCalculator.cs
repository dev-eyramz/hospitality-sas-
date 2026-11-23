using HospitalitySaaS.Domain.Entities;

namespace HospitalitySaaS.Application.Payroll;

public sealed record PayrollWorkSegment(DateOnly WorkDate, decimal RegularHours, decimal OvertimeHours);

public sealed record PayrollTimeCalculation(
    decimal RegularHours,
    decimal OvertimeHours,
    int OpenEntryCount,
    int UnapprovedEntryCount,
    IReadOnlyList<PayrollWorkSegment> Segments);

public sealed record PayrollGrossCalculation(
    bool Success,
    string? Error,
    decimal GrossPay,
    decimal RegularHours,
    decimal OvertimeHours,
    decimal BasicPay,
    decimal OvertimePay);

public static class PayrollTimeCalculator
{
    public static PayrollGrossCalculation CalculateGrossPay(
        IReadOnlyList<PayrollWorkSegment> segments,
        IReadOnlyList<StaffCompensation> compensations,
        DateOnly periodStart,
        DateOnly periodEnd,
        decimal salaryDivisor,
        decimal overtimeMultiplier,
        Guid staffMemberId)
    {
        decimal hourlyGross = 0;
        decimal hourlyRegularGross = 0;
        decimal hourlyOvertimeGross = 0;
        decimal regularHours = 0;
        decimal overtimeHours = 0;

        foreach (var segment in segments)
        {
            if (segment.RegularHours + segment.OvertimeHours == 0)
                continue;

            var rate = FindEffectiveCompensation(compensations, segment.WorkDate);
            if (rate?.PayType != PayType.Hourly || rate.HourlyRate is null)
                return new PayrollGrossCalculation(
                    false,
                    $"No hourly compensation is effective for staff member {staffMemberId} on {segment.WorkDate:yyyy-MM-dd}.",
                    0, 0, 0, 0, 0);

            var regularGross = segment.RegularHours * rate.HourlyRate.Value;
            var overtimeGross = segment.OvertimeHours * rate.HourlyRate.Value * overtimeMultiplier;
            hourlyRegularGross += regularGross;
            hourlyOvertimeGross += overtimeGross;
            hourlyGross += regularGross + overtimeGross;
            regularHours += segment.RegularHours;
            overtimeHours += segment.OvertimeHours;
        }

        var periodDays = periodEnd.DayNumber - periodStart.DayNumber + 1;
        decimal salaryGross = 0;
        for (var date = periodStart; date <= periodEnd; date = date.AddDays(1))
        {
            var rate = FindEffectiveCompensation(compensations, date);
            if (rate?.PayType == PayType.Salary && rate.AnnualSalary is not null)
                salaryGross += rate.AnnualSalary.Value / salaryDivisor / periodDays;
        }

        return new PayrollGrossCalculation(
            true,
            null,
            Math.Round(hourlyGross + salaryGross, 2),
            regularHours,
            overtimeHours,
            Math.Round(hourlyRegularGross + salaryGross, 2),
            Math.Round(hourlyOvertimeGross, 2));
    }

    public static StaffCompensation? FindEffectiveCompensation(
        IEnumerable<StaffCompensation> compensations,
        DateOnly date) =>
        compensations.FirstOrDefault(compensation =>
            compensation.EffectiveFrom <= date &&
            (compensation.EffectiveTo is null || compensation.EffectiveTo >= date));

    public static (DateTimeOffset Start, DateTimeOffset EndExclusive) GetPeriodWindow(
        DateOnly periodStart,
        DateOnly periodEnd,
        TimeZoneInfo timeZone)
    {
        if (periodEnd < periodStart)
            throw new ArgumentException("Period end must be on or after period start.");

        return (GetLocalDayStart(periodStart, timeZone), GetLocalDayStart(periodEnd.AddDays(1), timeZone));
    }

    public static (DateTimeOffset Start, DateTimeOffset EndExclusive) GetOvertimeInputWindow(
        DateOnly periodStart,
        DateOnly periodEnd,
        TimeZoneInfo timeZone,
        DayOfWeek weekStart)
    {
        var (_, periodWindowEnd) = GetPeriodWindow(periodStart, periodEnd, timeZone);
        var daysFromWeekStart = ((int)periodStart.DayOfWeek - (int)weekStart + 7) % 7;
        var weekWindowStart = GetLocalDayStart(periodStart.AddDays(-daysFromWeekStart), timeZone);
        return (weekWindowStart, periodWindowEnd);
    }

    public static PayrollTimeCalculation Calculate(
        IEnumerable<TimeClockEntry> sourceEntries,
        DateOnly periodStart,
        DateOnly periodEnd,
        TimeZoneInfo timeZone,
        DayOfWeek weekStart,
        decimal overtimeThresholdHours)
    {
        if (overtimeThresholdHours <= 0)
            throw new ArgumentOutOfRangeException(nameof(overtimeThresholdHours));

        var (periodWindowStart, periodWindowEnd) = GetPeriodWindow(periodStart, periodEnd, timeZone);
        var daysBeforePeriodWeekStart = ((int)periodStart.DayOfWeek - (int)weekStart + 7) % 7;
        var calculationStart = GetLocalDayStart(periodStart.AddDays(-daysBeforePeriodWeekStart), timeZone);
        var entries = sourceEntries
            .Where(entry => entry.ClockInTime < periodWindowEnd &&
                            (entry.ClockOutTime is null || entry.ClockOutTime > calculationStart))
            .ToList();
        var periodEntries = entries
            .Where(entry => entry.ClockInTime < periodWindowEnd &&
                            (entry.ClockOutTime is null || entry.ClockOutTime > periodWindowStart))
            .ToList();
        var openEntryCount = periodEntries.Count(entry => entry.ClockOutTime is null);
        var completed = entries.Where(entry => entry.ClockOutTime is not null).ToList();
        var unapprovedCount = periodEntries.Count(entry => entry.ClockOutTime is not null && entry.ApprovedAt is null);
        var dailyHours = new SortedDictionary<DateOnly, decimal>();

        foreach (var entry in completed)
        {
            var cursor = entry.ClockInTime > calculationStart ? entry.ClockInTime : calculationStart;
            var clippedEnd = entry.ClockOutTime!.Value < periodWindowEnd ? entry.ClockOutTime.Value : periodWindowEnd;

            while (cursor < clippedEnd)
            {
                var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(cursor, timeZone).DateTime);
                var nextLocalDay = GetLocalDayStart(localDate.AddDays(1), timeZone);
                var segmentEnd = nextLocalDay < clippedEnd ? nextLocalDay : clippedEnd;
                var hours = (decimal)(segmentEnd - cursor).TotalHours;
                dailyHours[localDate] = dailyHours.GetValueOrDefault(localDate) + hours;
                cursor = segmentEnd;
            }
        }

        var weekHours = new Dictionary<DateOnly, decimal>();
        var segments = new List<PayrollWorkSegment>();
        decimal regularHours = 0;
        decimal overtimeHours = 0;

        foreach (var (workDate, hours) in dailyHours)
        {
            var daysFromWeekStart = ((int)workDate.DayOfWeek - (int)weekStart + 7) % 7;
            var weekDate = workDate.AddDays(-daysFromWeekStart);
            var hoursBeforeSegment = weekHours.GetValueOrDefault(weekDate);
            var regular = Math.Min(hours, Math.Max(0, overtimeThresholdHours - hoursBeforeSegment));
            var overtime = hours - regular;

            weekHours[weekDate] = hoursBeforeSegment + hours;
            if (workDate >= periodStart && workDate <= periodEnd)
            {
                regularHours += regular;
                overtimeHours += overtime;
                segments.Add(new PayrollWorkSegment(workDate, regular, overtime));
            }
        }

        return new PayrollTimeCalculation(
            Math.Round(regularHours, 2),
            Math.Round(overtimeHours, 2),
            openEntryCount,
            unapprovedCount,
            segments);
    }

    private static DateTimeOffset GetLocalDayStart(DateOnly date, TimeZoneInfo timeZone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        while (timeZone.IsInvalidTime(local))
            local = local.AddMinutes(1);

        if (timeZone.IsAmbiguousTime(local))
        {
            var earliestOffset = timeZone.GetAmbiguousTimeOffsets(local).Max();
            return new DateTimeOffset(local, earliestOffset).ToUniversalTime();
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, timeZone), TimeSpan.Zero);
    }
}
