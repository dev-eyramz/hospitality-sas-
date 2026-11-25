using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using HospitalitySaaS.Application.Storefront;
using HospitalitySaaS.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record StorefrontOrderLineDto(
    [property: Required] Guid MenuItemId,
    [property: Range(1, 100)] int Quantity,
    [property: StringLength(500)] string? Notes);

public record StorefrontDeliveryAddressDto(
    [property: Required, StringLength(200)] string Street,
    [property: StringLength(100)] string? City,
    [property: StringLength(100)] string? Region,
    [property: StringLength(20)] string? PostalCode,
    [property: StringLength(100)] string? Country,
    [property: StringLength(500)] string? Notes);

public record StorefrontPlaceOrderDto(
    [property: Required] Guid VenueId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] FulfillmentType FulfillmentType,
    [property: Required, MinLength(1), MaxLength(50)] List<StorefrontOrderLineDto> Lines,
    StorefrontDeliveryAddressDto? DeliveryAddress);

public record StorefrontRecurringTemplateDto(
    [property: Required] Guid VenueId,
    [property: Required, StringLength(100, MinimumLength = 1)] string Name,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] FulfillmentType FulfillmentType,
    [property: Required, MinLength(1), MaxLength(50)] List<StorefrontOrderLineDto> Lines,
    [property: Required, StringLength(100)] string ActiveDays,
    StorefrontDeliveryAddressDto? DeliveryAddress);

[ApiController]
[Authorize(Roles = "Customer")]
[Route("api/v1/storefront/orders")]
[RequireModuleEntitlement("storefront_online_ordering")]
public sealed class StorefrontOrdersController : ControllerBase
{
    private readonly CustomerOrderService _service;

    public StorefrontOrdersController(CustomerOrderService service) => _service = service;

    private Guid AccountId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost]
    public async Task<IActionResult> Place(StorefrontPlaceOrderDto dto, CancellationToken ct)
    {
        var result = await _service.PlaceOrderAsync(AccountId, ToRequest(dto), ct);
        return result.Success ? Ok(new { orderId = result.OrderId }) : BadRequest(new { error = result.Error });
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await _service.ListMyOrdersAsync(AccountId, ct));

    [HttpGet("templates")]
    public async Task<IActionResult> ListTemplates(CancellationToken ct) =>
        Ok(await _service.ListTemplatesAsync(AccountId, ct));

    [HttpPost("templates")]
    public async Task<IActionResult> CreateTemplate(StorefrontRecurringTemplateDto dto, CancellationToken ct)
    {
        var result = await _service.CreateTemplateAsync(AccountId, new CreateRecurringTemplateRequest(
            dto.VenueId, dto.Name.Trim(), dto.FulfillmentType, ToLines(dto.Lines), dto.ActiveDays.Trim(),
            ToAddress(dto.DeliveryAddress)), ct);
        return result.Template is not null ? Ok(result.Template) : BadRequest(new { error = result.Error });
    }

    [HttpPost("templates/{templateId:guid}/place")]
    public async Task<IActionResult> PlaceTemplate(Guid templateId, CancellationToken ct)
    {
        var result = await _service.PlaceFromTemplateAsync(AccountId, templateId, ct);
        return result.Success ? Ok(new { orderId = result.OrderId }) : BadRequest(new { error = result.Error });
    }

    [HttpDelete("templates/{templateId:guid}")]
    public async Task<IActionResult> DeactivateTemplate(Guid templateId, CancellationToken ct)
    {
        var result = await _service.DeactivateTemplateAsync(AccountId, templateId, ct);
        return result.Success ? NoContent() : NotFound(new { error = result.Error });
    }

    private static PlaceStorefrontOrderRequest ToRequest(StorefrontPlaceOrderDto dto) =>
        new(dto.VenueId, dto.FulfillmentType, ToLines(dto.Lines), ToAddress(dto.DeliveryAddress));

    private static List<StorefrontOrderLineRequest> ToLines(IEnumerable<StorefrontOrderLineDto> lines) =>
        lines.Select(line => new StorefrontOrderLineRequest(line.MenuItemId, line.Quantity, line.Notes)).ToList();

    private static StorefrontDeliveryAddressRequest? ToAddress(StorefrontDeliveryAddressDto? address) =>
        address is null ? null : new StorefrontDeliveryAddressRequest(
            address.Street, address.City, address.Region, address.PostalCode, address.Country, address.Notes);
}
