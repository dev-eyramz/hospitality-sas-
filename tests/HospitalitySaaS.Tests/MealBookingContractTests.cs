using HospitalitySaaS.Application.MealBooking;
using HospitalitySaaS.Domain.Entities;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class MealBookingContractTests
{
    [Fact]
    public void ContractPlanValidationSupportsOtherDedicatedPostpaidCustomers()
    {
        var request = new ContractMealPlanService.SaveContractMealPlanRequest(
            "Institution Postpaid", null, "OTHER", "POSTPAID", 2500, "GHS",
            25, "DAILY", false, 14, 5, 20, "MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY");

        Assert.Null(ContractMealPlanService.Validate(request));
    }

    [Fact]
    public void ContractPlanValidationSupportsPayAsYouEat()
    {
        var request = new ContractMealPlanService.SaveContractMealPlanRequest(
            "Pay as you eat", null, "CORPORATE", "PAY_AS_YOU_EAT", 0, "GHS",
            0, null, false, 14, null, null, "MONDAY");

        Assert.Null(ContractMealPlanService.Validate(request));
    }

    [Theory]
    [InlineData("PAY_AS_YOU_EAT")]
    [InlineData("PayAsYouEat")]
    public void BillingModeParserAcceptsPayAsYouEatTokens(string value)
    {
        Assert.True(ContractMealPlanService.TryParseBillingMode(value, out var billingMode));
        Assert.Equal(BillingMode.PayAsYouEat, billingMode);
    }

    [Fact]
    public void BillingModeParserRejectsUnknownTokens()
    {
        Assert.False(ContractMealPlanService.TryParseBillingMode("PAY_AS_YOU_EAT_LATER", out _));
    }

    [Fact]
    public void CustomContractProposalMustMatchItsEntityTypeAndCurrency()
    {
        var terms = new ContractMealPlanService.SaveContractMealPlanRequest(
            "Weekday lunch", null, "CORPORATE", "POSTPAID", 2500, "GHS",
            25, "DAILY", false, 14, 5, 20, "MONDAY,TUESDAY,WEDNESDAY,THURSDAY,FRIDAY");

        Assert.Null(EntityContractProposalService.Validate(terms, ContractEntityType.Corporate, "GHS"));
        Assert.Contains("entity's type",
            EntityContractProposalService.Validate(terms with { EntityType = "FAMILY" }, ContractEntityType.Corporate, "GHS"));
        Assert.Contains("Currency",
            EntityContractProposalService.Validate(terms with { Currency = "USD" }, ContractEntityType.Corporate, "GHS"));
    }

    [Fact]
    public void InvoiceLinesAggregateMatchingOrdersAndPreserveDifferentPrices()
    {
        var orders = new[]
        {
            new MealOrder { MealType = "LUNCH", MenuItemName = "Rice", Quantity = 2, UnitPrice = 10, TotalPrice = 20 },
            new MealOrder { MealType = "LUNCH", MenuItemName = "Rice", Quantity = 1, UnitPrice = 10, TotalPrice = 10 },
            new MealOrder { MealType = "LUNCH", MenuItemName = "Rice", Quantity = 1, UnitPrice = 12, TotalPrice = 12 },
        };

        var lines = ContractInvoiceService.BuildInvoiceLines(orders);

        Assert.Equal(2, lines.Count);
        Assert.Equal(3, lines[0].Quantity);
        Assert.Equal(10, lines[0].UnitPrice);
        Assert.Equal(30, lines[0].Total);
        Assert.Equal(12, lines[1].Total);
    }

    [Theory]
    [InlineData("  Brunch + Bites  ", "BRUNCH_BITES")]
    [InlineData("24-hour meal", "24_HOUR_MEAL")]
    public void MealTypeCodesAreGeneratedFromTenantLabels(string displayName, string expectedCode)
    {
        Assert.Equal(expectedCode, MealTypeCatalogService.GenerateCode(displayName));
    }

    [Fact]
    public void MealTypeCodeGenerationRejectsNamesWithoutLettersOrNumbers()
    {
        Assert.Throws<InvalidOperationException>(() => MealTypeCatalogService.GenerateCode("---"));
    }
}
