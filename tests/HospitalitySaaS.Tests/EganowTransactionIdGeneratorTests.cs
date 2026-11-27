using HospitalitySaaS.Application.Payments;
using Xunit;

namespace HospitalitySaaS.Tests;

public class EganowTransactionIdGeneratorTests
{
    [Theory]
    [InlineData(EganowTransactionDirection.Collection, "COL")]
    [InlineData(EganowTransactionDirection.Payout, "PO")]
    public void TenantIdUsesNameAbbreviationsTimeDateAndDirection(
        EganowTransactionDirection direction, string marker)
    {
        var id = EganowTransactionIdGenerator.ForTenant(
            "Harbor House", "Oak Kitchen", direction,
            new DateTimeOffset(2026, 11, 27, 8, 9, 10, TimeSpan.Zero));

        Assert.Matches($"^HAROAK{marker}08091020261127\\d{{3}}$", id);
    }

    [Theory]
    [InlineData(EganowTransactionDirection.Collection, "COL")]
    [InlineData(EganowTransactionDirection.Payout, "PO")]
    public void PlatformIdUsesPlatformPrefixDateTimeProductTypeAndDirection(
        EganowTransactionDirection direction, string marker)
    {
        var id = EganowTransactionIdGenerator.ForPlatform(
            "professional renewal", direction,
            new DateTimeOffset(2026, 11, 27, 8, 9, 10, TimeSpan.Zero));

        Assert.Matches($"^BOF20261127080910PROFESSIONALRENEWAL{marker}\\d{{3}}$", id);
    }
}
