using HospitalitySaaS.Application.PlatformAdmin;
using Xunit;

namespace HospitalitySaaS.Tests;

public class SubscriptionPaymentRoutingTests
{
    [Theory]
    [InlineData("tenant_payout", "tenant_payout")]
    [InlineData("external", "external")]
    [InlineData("third_party_payout", "tenant_payout")]
    [InlineData("eganow", "tenant_payout")]
    [InlineData("mobile_money", "external")]
    [InlineData("card", "external")]
    [InlineData(null, "external")]
    public void RenewalPaymentMethodNeverUsesLegacyCollectionOrPlatformBeneficiaryRoute(
        string? storedMethod, string expectedMethod)
    {
        Assert.Equal(expectedMethod, PlatformSubscriptionService.NormalizeRenewalPaymentMethod(storedMethod));
    }
}
