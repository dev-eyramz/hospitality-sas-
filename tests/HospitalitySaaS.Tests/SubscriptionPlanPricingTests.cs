using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Domain.Entities;
using Xunit;

namespace HospitalitySaaS.Tests;

public class SubscriptionPlanPricingTests
{
    [Theory]
    [InlineData("percentage", 15, 100, 85)]
    [InlineData("fixed", 12.5, 100, 87.5)]
    [InlineData("percentage", 100, 100, 0)]
    [InlineData("none", 0, 100, 100)]
    public void ApplyPlanDiscountCalculatesPrice(string type, decimal value, decimal listedPrice, decimal expected)
    {
        var plan = new PlatformSubscriptionPlan
        {
            DiscountType = type,
            DiscountValue = value
        };

        Assert.Equal(expected, PlatformSubscriptionService.ApplyPlanDiscount(plan, listedPrice));
    }

    [Fact]
    public void ApplyPercentageDiscountRoundsToCurrencyPrecision()
    {
        var plan = new PlatformSubscriptionPlan
        {
            DiscountType = "percentage",
            DiscountValue = 15
        };

        Assert.Equal(84.99m, PlatformSubscriptionService.ApplyPlanDiscount(plan, 99.99m));
    }
}
