using HospitalitySaaS.Domain.Entities;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class TenantSubscriptionAccessTests
{
    [Theory]
    [InlineData("pending", true, false)]
    [InlineData("payment_failed", true, false)]
    [InlineData("past_due", true, false)]
    [InlineData("cancelled", true, false)]
    [InlineData("active", false, false)]
    [InlineData("active", true, true)]
    public void PaidActiveStatusAndPaymentDetermineModuleAccess(
        string status, bool hasPayment, bool expected)
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = status,
            LastPaymentAt = hasPayment ? instant.AddDays(-1) : null,
            CurrentPeriodStart = instant.AddDays(-2),
            CurrentPeriodEnd = instant.AddDays(30)
        };

        Assert.Equal(expected, subscription.HasPaidActivePeriodAt(instant));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(1, false)]
    public void ActivePaidSubscriptionOutsideCurrentPeriodIsNotEntitled(
        int periodOffsetDays, bool expected)
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = "active",
            LastPaymentAt = instant.AddDays(-1),
            CurrentPeriodStart = periodOffsetDays > 0 ? instant.AddDays(periodOffsetDays) : instant.AddDays(-30),
            CurrentPeriodEnd = periodOffsetDays < 0 ? instant.AddDays(periodOffsetDays) : instant.AddDays(30)
        };

        Assert.Equal(expected, subscription.HasPaidActivePeriodAt(instant));
    }
}
