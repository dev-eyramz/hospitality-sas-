using System.Text.Json;
using HospitalitySaaS.Api.Controllers;
using HospitalitySaaS.Domain.Entities;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class KitchenTicketStatusDtoTests
{
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("InProgress", KitchenTicketStatus.InProgress)]
    [InlineData("Ready", KitchenTicketStatus.Ready)]
    [InlineData("Bumped", KitchenTicketStatus.Bumped)]
    public void Status_dto_accepts_the_string_values_sent_by_the_kitchen_ui(
        string status, KitchenTicketStatus expected)
    {
        var dto = JsonSerializer.Deserialize<UpdateTicketStatusDto>(
            $"{{\"newStatus\":\"{status}\"}}", ApiJsonOptions);

        Assert.NotNull(dto);
        Assert.Equal(expected, dto.NewStatus);
    }
}
