using HospitalitySaaS.Application.Ordering;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class OrderWorkflowOptionsTests
{
    [Fact]
    public void Workflow_options_match_supported_order_transitions_and_line_mutability()
    {
        var options = OrderService.GetWorkflowOptions("GHS");

        Assert.Equal(new[] { "Completed" }, options.AllowedTransitions["OutForDelivery"]);
        Assert.Equal(new[] { "Placed", "Confirmed", "Preparing" }, options.LineMutableStatuses);
        Assert.Contains("Delivery", options.FulfillmentTypes);
        Assert.Contains("Online", options.Channels);
        Assert.Equal("GHS", options.CurrencyCode);
    }
}
