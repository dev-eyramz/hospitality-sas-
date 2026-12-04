using System.ComponentModel.DataAnnotations;
using System.Reflection;
using HospitalitySaaS.Application.Payments;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class TenantPaymentAccountsRequestValidationTests
{
    [Fact]
    public void PayoutDestinationValidationAttributesAreOnRecordConstructorParameters()
    {
        AssertValidationAttributesAreOnParameters(
            typeof(TenantPaymentAccountsService.PayoutDestinationRequest),
            requiredCount: 4,
            stringLengthCount: 5);
    }

    [Fact]
    public void BeneficiaryValidationAttributesAreOnRecordConstructorParameters()
    {
        AssertValidationAttributesAreOnParameters(
            typeof(TenantPaymentAccountsService.BeneficiaryRequest),
            requiredCount: 5,
            stringLengthCount: 7);
    }

    private static void AssertValidationAttributesAreOnParameters(
        Type dtoType, int requiredCount, int stringLengthCount)
    {
        var parameters = dtoType.GetConstructors().Single().GetParameters();
        Assert.Equal(requiredCount, parameters.Sum(parameter =>
            parameter.GetCustomAttributes<RequiredAttribute>().Count()));
        Assert.Equal(stringLengthCount, parameters.Sum(parameter =>
            parameter.GetCustomAttributes<StringLengthAttribute>().Count()));

        foreach (var parameter in parameters)
        {
            var property = dtoType.GetProperty(parameter.Name!, BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(property);
            Assert.Empty(property!.GetCustomAttributes<ValidationAttribute>());
        }
    }
}
