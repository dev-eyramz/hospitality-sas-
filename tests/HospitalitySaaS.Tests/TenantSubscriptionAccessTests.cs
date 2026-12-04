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

    [Fact]
    public void FreePlanRemainsEntitledUntilItsStatusChanges()
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = "active",
            Amount = 0,
            CurrentPeriodStart = instant.AddDays(-30),
            CurrentPeriodEnd = instant.AddDays(-1),
            Plan = new PlatformSubscriptionPlan { PlanType = "free" }
        };

        Assert.True(subscription.HasEntitledPeriodAt(instant));

        subscription.Status = "cancelled";
        Assert.False(subscription.HasEntitledPeriodAt(instant));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    public void TrialAccessIsBoundedByItsConfiguredPeriod(int daysUntilEnd, bool expected)
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = "trialing",
            Amount = 0,
            TrialStartedAt = instant.AddDays(-1),
            CurrentPeriodStart = instant.AddDays(-1),
            CurrentPeriodEnd = instant.AddDays(daysUntilEnd),
            Plan = new PlatformSubscriptionPlan { PlanType = "paid", TrialDays = 14 }
        };

        Assert.Equal(expected, subscription.HasEntitledPeriodAt(instant));
    }

    [Fact]
    public void PaidPlanWithoutVerifiedPaymentDoesNotReceiveAccess()
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = "active",
            Amount = 100,
            CurrentPeriodStart = instant.AddDays(-1),
            CurrentPeriodEnd = instant.AddDays(30),
            Plan = new PlatformSubscriptionPlan { PlanType = "paid" }
        };

        Assert.False(subscription.HasEntitledPeriodAt(instant));
    }

    [Fact]
    public void PaidPlanWithVerifiedPaymentReceivesAccessDuringItsCurrentPeriod()
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = "active",
            Amount = 100,
            LastPaymentAt = instant.AddDays(-1),
            CurrentPeriodStart = instant.AddDays(-1),
            CurrentPeriodEnd = instant.AddDays(30),
            Plan = new PlatformSubscriptionPlan { PlanType = "paid" }
        };

        Assert.True(subscription.HasEntitledPeriodAt(instant));
    }

    [Fact]
    public void PaidSubscriptionScheduledToCancelKeepsAccessThroughPaidPeriod()
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = "active",
            LastPaymentAt = instant.AddDays(-1),
            CurrentPeriodStart = instant.AddDays(-1),
            CurrentPeriodEnd = instant.AddDays(1),
            CancelAtPeriodEnd = true,
            Plan = new PlatformSubscriptionPlan { PlanType = "paid" }
        };

        Assert.True(subscription.HasEntitledPeriodAt(instant));
        Assert.False(subscription.HasEntitledPeriodAt(instant.AddDays(2)));
    }

    [Fact]
    public void TrialScheduledToCancelKeepsAccessUntilTrialEnds()
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = "trialing",
            TrialStartedAt = instant.AddDays(-1),
            CurrentPeriodStart = instant.AddDays(-1),
            CurrentPeriodEnd = instant.AddDays(1),
            CancelAtPeriodEnd = true,
            Plan = new PlatformSubscriptionPlan { PlanType = "paid", TrialDays = 14 }
        };

        Assert.True(subscription.HasEntitledPeriodAt(instant));
        Assert.False(subscription.HasEntitledPeriodAt(instant.AddDays(2)));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    public void ZeroCostPaidPackageIsLimitedToItsCurrentPeriod(int daysUntilEnd, bool expected)
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = "active",
            Amount = 0,
            CurrentPeriodStart = instant.AddDays(-1),
            CurrentPeriodEnd = instant.AddDays(daysUntilEnd),
            Plan = new PlatformSubscriptionPlan { PlanType = "paid" }
        };

        Assert.Equal(expected, subscription.HasEntitledPeriodAt(instant));
    }

    [Fact]
    public void TrialWithoutRecordedStartIsNotEntitled()
    {
        var instant = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var subscription = new TenantSubscription
        {
            Status = "trialing",
            Amount = 0,
            CurrentPeriodStart = instant.AddDays(-1),
            CurrentPeriodEnd = instant.AddDays(1),
            Plan = new PlatformSubscriptionPlan { PlanType = "paid", TrialDays = 14 }
        };

        Assert.False(subscription.HasEntitledPeriodAt(instant));
    }
}
