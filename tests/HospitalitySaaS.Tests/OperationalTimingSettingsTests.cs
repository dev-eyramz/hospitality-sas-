using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Application.Kitchen;
using HospitalitySaaS.Application.Reservations;
using HospitalitySaaS.Application.Shifts;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class OperationalTimingSettingsTests
{
    [Fact]
    public void Operational_timing_settings_keep_effective_defaults_when_not_configured()
    {
        var payroll = new TenantPayrollSettings();
        var venue = new Venue();

        Assert.Equal(40m, payroll.OvertimeThresholdHours);
        Assert.Equal(11m, payroll.MinimumRestHours);
        Assert.Equal(120, venue.ReservationDurationMinutes);
        Assert.Equal(30, venue.ReservationAvailabilityIntervalMinutes);
        Assert.Equal(10, venue.KitchenWarningThresholdMinutes);
        Assert.Equal(15, venue.KitchenLateThresholdMinutes);
    }

    [Fact]
    public void Operational_timing_values_map_to_the_migration_columns()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());

        AssertColumn<TenantPayrollSettings>(db, nameof(TenantPayrollSettings.MinimumRestHours), "minimum_rest_hours");
        AssertColumn<Venue>(db, nameof(Venue.ReservationDurationMinutes), "reservation_duration_minutes");
        AssertColumn<Venue>(db, nameof(Venue.ReservationAvailabilityIntervalMinutes), "reservation_availability_interval_minutes");
        AssertColumn<Venue>(db, nameof(Venue.KitchenWarningThresholdMinutes), "kitchen_warning_threshold_minutes");
        AssertColumn<Venue>(db, nameof(Venue.KitchenLateThresholdMinutes), "kitchen_late_threshold_minutes");
        AssertColumn<KitchenStation>(db, nameof(KitchenStation.WarningThresholdMinutes), "warning_threshold_minutes");
        AssertColumn<KitchenStation>(db, nameof(KitchenStation.LateThresholdMinutes), "late_threshold_minutes");
    }

    [Fact]
    public void Reservation_availability_uses_configured_duration_and_interval_or_legacy_defaults()
    {
        Assert.Equal(
            new ReservationAvailabilitySettings(120, 30),
            ReservationService.ResolveAvailabilitySettings(null, null));
        Assert.Equal(
            new ReservationAvailabilitySettings(90, 30),
            ReservationService.ResolveAvailabilitySettings(120, 30, durationOverrideMinutes: 90));
        Assert.Equal(
            new ReservationAvailabilitySettings(120, 20),
            ReservationService.ResolveAvailabilitySettings(120, 20));
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(11, true)]
    public void Shift_rest_eligibility_uses_the_configured_minimum(double hours, bool expected) =>
        Assert.Equal(expected, ShiftSchedulingRules.MeetsMinimumRest(TimeSpan.FromHours(hours), 11m));

    [Theory]
    [InlineData(40, 40, false)]
    [InlineData(40.25, 40, true)]
    [InlineData(44, 45, false)]
    public void Shift_overtime_warning_uses_the_tenant_threshold(
        double projectedHours, decimal thresholdHours, bool expected) =>
        Assert.Equal(expected, ShiftSchedulingRules.IsOvertimeWarning(projectedHours, thresholdHours));

    [Theory]
    [InlineData(4, "OnTime")]
    [InlineData(5, "Warning")]
    [InlineData(9, "Late")]
    public void Kitchen_age_severity_uses_station_thresholds(int elapsedMinutes, string expected) =>
        Assert.Equal(
            expected,
            KitchenTicketService.GetAgeSeverity(TimeSpan.FromMinutes(elapsedMinutes), 5, 9));

    private static void AssertColumn<TEntity>(AppDbContext db, string propertyName, string columnName)
    {
        var entity = db.Model.FindEntityType(typeof(TEntity));
        Assert.NotNull(entity);
        var property = entity!.FindProperty(propertyName);
        Assert.NotNull(property);
        Assert.Equal(columnName, property!.GetColumnName());
    }
}
