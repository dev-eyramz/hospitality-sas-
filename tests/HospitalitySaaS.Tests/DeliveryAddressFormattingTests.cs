using HospitalitySaaS.Application.Deliveries;
using HospitalitySaaS.Domain.Entities;
using Xunit;

namespace HospitalitySaaS.Tests;

public class DeliveryAddressFormattingTests
{
    [Fact]
    public void FormatDeliveryAddressOmitsMissingAddressParts()
    {
        var order = new Order
        {
            DeliveryStreet = "12 Market Street",
            DeliveryRegion = "CA",
            DeliveryPostalCode = "94105"
        };

        Assert.Equal("12 Market Street, CA 94105", DeliveryService.FormatDeliveryAddress(order));
    }

    [Fact]
    public void FormatDeliveryAddressReturnsEmptyWhenNoAddressPartsExist()
    {
        Assert.Equal(string.Empty, DeliveryService.FormatDeliveryAddress(new Order()));
    }
}
