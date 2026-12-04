using HospitalitySaaS.Application.PlatformAdmin;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Payments;
using Xunit;

namespace HospitalitySaaS.Tests;

public class SubscriptionPaymentOptionsTests
{
    [Fact]
    public void EganowPlatformCollectionOffersExternalMobileMoneyNotTenantPayout()
    {
        var options = PlatformSubscriptionService.BuildSubscriptionPaymentOptions(
            new PlatformBillingConfig { Provider = "eganow" },
            [new PaymentPartner("MTN", "momo", "MTN Mobile Money")]);

        Assert.False(options.SupportsEganowPayout);
        Assert.True(options.SupportsMobileMoney);
        Assert.True(options.SupportsAutoRenew);
        Assert.False(options.SupportsHostedCardCheckout);
        Assert.Single(options.Partners);
    }

    [Fact]
    public void PaystackPlatformCollectionOffersHostedCardWithoutAutomaticRenewal()
    {
        var options = PlatformSubscriptionService.BuildSubscriptionPaymentOptions(
            new PlatformBillingConfig { Provider = "Paystack" },
            [new PaymentPartner("MTN", "momo", "MTN Mobile Money")]);

        Assert.False(options.SupportsEganowPayout);
        Assert.True(options.SupportsMobileMoney);
        Assert.True(options.SupportsHostedCardCheckout);
        Assert.False(options.SupportsAutoRenew);
        Assert.Equal("paystack", options.Provider);
    }
}
