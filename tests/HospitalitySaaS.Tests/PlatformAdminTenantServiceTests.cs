using HospitalitySaaS.Application.PlatformAdmin;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class PlatformAdminTenantServiceTests
{
    [Theory]
    [InlineData(" gh ", "GH")]
    [InlineData("US", "US")]
    [InlineData("GHA", null)]
    [InlineData("1A", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OperatingJurisdictionCodeRequiresAndNormalizesAnIsoAlpha2Code(
        string? input,
        string? expected)
    {
        var result = PlatformAdminTenantService.NormalizeOperatingJurisdictionCode(input);

        Assert.Equal(expected, result);
    }
}
