using HospitalitySaaS.Application.Payroll;
using HospitalitySaaS.Domain.Entities;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class PayrollCorrectnessTests
{
    [Fact]
    public void PeriodSelectionClipsEntriesThatOverlapEitherBoundary()
    {
        var entries = new[]
        {
            Entry(new DateTimeOffset(2026, 1, 4, 22, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 5, 2, 0, 0, TimeSpan.Zero)),
            Entry(new DateTimeOffset(2026, 1, 5, 22, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 6, 3, 0, 0, TimeSpan.Zero))
        };

        var result = PayrollTimeCalculator.Calculate(
            entries, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 5),
            TimeZoneInfo.Utc, DayOfWeek.Sunday, 40);

        Assert.Equal(4m, result.RegularHours);
        Assert.Equal(0m, result.OvertimeHours);
    }

    [Fact]
    public void WeeklyOvertimeUsesConfiguredWeekStartAndSplitsCrossBoundaryShift()
    {
        var entries = new[]
        {
            Entry(new DateTimeOffset(2026, 1, 4, 20, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 5, 4, 0, 0, TimeSpan.Zero)),
            Entry(new DateTimeOffset(2026, 1, 5, 8, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 5, 16, 0, 0, TimeSpan.Zero))
        };

        var result = PayrollTimeCalculator.Calculate(
            entries, new DateOnly(2026, 1, 4), new DateOnly(2026, 1, 5),
            TimeZoneInfo.Utc, DayOfWeek.Monday, 6);

        Assert.Equal(10m, result.RegularHours);
        Assert.Equal(6m, result.OvertimeHours);
        Assert.Equal(new DateOnly(2026, 1, 4), result.Segments[0].WorkDate);
        Assert.Equal(new DateOnly(2026, 1, 5), result.Segments[1].WorkDate);
    }

    [Fact]
    public void HoursBeforePeriodStartCountTowardWeeklyOvertime()
    {
        var entries = new[]
        {
            Entry(new DateTimeOffset(2026, 1, 5, 8, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 5, 16, 0, 0, TimeSpan.Zero)),
            Entry(new DateTimeOffset(2026, 1, 6, 8, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 6, 16, 0, 0, TimeSpan.Zero)),
            Entry(new DateTimeOffset(2026, 1, 7, 8, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 7, 16, 0, 0, TimeSpan.Zero))
        };

        var result = PayrollTimeCalculator.Calculate(
            entries, new DateOnly(2026, 1, 7), new DateOnly(2026, 1, 7),
            TimeZoneInfo.Utc, DayOfWeek.Monday, 20);

        Assert.Equal(4m, result.RegularHours);
        Assert.Equal(4m, result.OvertimeHours);
    }

    [Fact]
    public void PeriodWindowAndHoursRespectDaylightSavingTransition()
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var entries = new[]
        {
            Entry(new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.FromHours(-5)),
                new DateTimeOffset(2026, 3, 8, 4, 0, 0, TimeSpan.FromHours(-4)))
        };

        var result = PayrollTimeCalculator.Calculate(
            entries, new DateOnly(2026, 3, 8), new DateOnly(2026, 3, 8),
            timeZone, DayOfWeek.Sunday, 40);

        Assert.Equal(3m, result.RegularHours);
    }

    [Fact]
    public void HourlyGrossUsesRateInEffectForEachWorkDate()
    {
        var compensations = new[]
        {
            Compensation(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 3), 10m),
            Compensation(new DateOnly(2026, 1, 4), null, 20m)
        };
        var segments = Enumerable.Range(1, 6)
            .Select(day => new PayrollWorkSegment(new DateOnly(2026, 1, day), 6m, 0m))
            .ToArray();

        var result = PayrollTimeCalculator.CalculateGrossPay(
            segments, compensations, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 6),
            12m, 1.5m, Guid.NewGuid());

        Assert.True(result.Success, result.Error);
        Assert.Equal(540m, result.GrossPay);
        Assert.Equal(36m, result.RegularHours);
    }

    [Fact]
    public void SalaryIsWeightedAcrossEffectiveDatedRateChange()
    {
        var compensations = new[]
        {
            new StaffCompensation
            {
                PayType = PayType.Salary,
                AnnualSalary = 36_500m,
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = new DateOnly(2026, 1, 7)
            },
            new StaffCompensation
            {
                PayType = PayType.Salary,
                AnnualSalary = 73_000m,
                EffectiveFrom = new DateOnly(2026, 1, 8)
            }
        };

        var result = PayrollTimeCalculator.CalculateGrossPay(
            Array.Empty<PayrollWorkSegment>(), compensations,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 14),
            26m, 1.5m, Guid.NewGuid());

        Assert.True(result.Success, result.Error);
        Assert.Equal(2_105.77m, result.GrossPay);
    }

    private static TimeClockEntry Entry(DateTimeOffset clockIn, DateTimeOffset clockOut) =>
        new()
        {
            ClockInTime = clockIn,
            ClockOutTime = clockOut
        };

    private static StaffCompensation Compensation(DateOnly start, DateOnly? end, decimal hourlyRate) =>
        new()
        {
            PayType = PayType.Hourly,
            HourlyRate = hourlyRate,
            EffectiveFrom = start,
            EffectiveTo = end
        };
}
