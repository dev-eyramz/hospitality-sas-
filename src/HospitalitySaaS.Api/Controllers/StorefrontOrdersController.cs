using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Application.Storefront;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record StorefrontOrderLineDto(
    [param: Required] Guid MenuItemId,
    [param: Range(1, 100)] int Quantity,
    [param: StringLength(500)] string? Notes);

public record StorefrontDeliveryAddressDto(
    [param: Required, StringLength(200)] string Street,
    [param: StringLength(100)] string? City,
    [param: StringLength(100)] string? Region,
    [param: StringLength(20)] string? PostalCode,
    [param: StringLength(100)] string? Country,
    [param: StringLength(500)] string? Notes,
    [param: Range(-90, 90)] decimal? Latitude = null,
    [param: Range(-180, 180)] decimal? Longitude = null);

public record StorefrontPlaceOrderDto(
    [param: Required] Guid VenueId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] FulfillmentType FulfillmentType,
    [param: Required, MinLength(1), MaxLength(50)] List<StorefrontOrderLineDto> Lines,
    StorefrontDeliveryAddressDto? DeliveryAddress,
    [param: Required, StringLength(120, MinimumLength = 1)] string CustomerName,
    [param: Required, Phone, StringLength(40, MinimumLength = 1)] string CustomerPhone,
    [param: Required, StringLength(20)] string PaymentMethod);

public record StorefrontCollectionPaymentDto(
    [param: Required, StringLength(100)] string PartnerCode,
    [param: Required, StringLength(100)] string AccountNoOrCardNoOrMSISDN,
    [param: StringLength(120)] string? AccountName,
    [param: Range(0, 12)] int ExpiryDateMonth,
    [param: Range(0, 99)] int ExpiryDateYear,
    [param: StringLength(4)] string? Cvv,
    [param: StringLength(160)] string? Narration);

public record StorefrontRecurringTemplateDto(
    [param: Required] Guid VenueId,
    [param: Required, StringLength(100, MinimumLength = 1)] string Name,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] FulfillmentType FulfillmentType,
    [param: Required, MinLength(1), MaxLength(50)] List<StorefrontOrderLineDto> Lines,
    [param: Required, StringLength(100)] string ActiveDays,
    StorefrontDeliveryAddressDto? DeliveryAddress);

[ApiController]
[Authorize(Roles = "Customer")]
[Route("api/v1/storefront/orders")]
[RequireModuleEntitlement("storefront_online_ordering")]
public sealed class StorefrontOrdersController : ControllerBase
{
    private readonly CustomerOrderService _service;
    private readonly PaymentService _paymentService;

    public StorefrontOrdersController(CustomerOrderService service, PaymentService paymentService)
    {
        _service = service;
        _paymentService = paymentService;
    }

    private Guid AccountId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost]
    public async Task<IActionResult> Place(StorefrontPlaceOrderDto dto, CancellationToken ct)
    {
        var result = await _service.PlaceOrderAsync(AccountId, ToRequest(dto), ct);
        return result.Success ? Ok(new { orderId = result.OrderId }) : BadRequest(new { error = result.Error });
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] PageRequest page, CancellationToken ct) =>
        Ok(await _service.ListMyOrdersAsync(AccountId, page.Page, page.PageSize, ct));

    [HttpGet("{orderId:guid}/collection-partners")]
    public async Task<IActionResult> CollectionPartners(Guid orderId, CancellationToken ct)
    {
        var result = await _paymentService.GetCollectionPartnersAsync(orderId, AccountId, ct);
        return result.Success ? Ok(result.Partners) : BadRequest(new { error = result.Error });
    }

    [HttpGet("{orderId:guid}/payment-status")]
    public async Task<IActionResult> PaymentStatus(Guid orderId, CancellationToken ct)
    {
        var status = await _paymentService.GetCustomerPaymentStatusAsync(orderId, AccountId, ct);
        return status is null ? NoContent() : Ok(status);
    }

    [HttpPost("{orderId:guid}/payment")]
    public async Task<IActionResult> InitiatePayment(
        Guid orderId, [FromBody] StorefrontCollectionPaymentDto request, CancellationToken ct)
    {
        var result = await _paymentService.InitiatePaymentAsync(
            orderId, null,
            new EganowCollectionDetails(
                request.PartnerCode, request.AccountNoOrCardNoOrMSISDN, request.AccountName,
                request.Narration, request.ExpiryDateMonth, request.ExpiryDateYear, request.Cvv),
            AccountId, ct);
        return result.Success
            ? Ok(new { paymentId = result.PaymentId, status = result.Status, clientSecret = result.ClientSecret, redirectHtml = result.RedirectHtml })
            : BadRequest(new { error = result.Error });
    }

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
        new(dto.VenueId, dto.FulfillmentType, ToLines(dto.Lines), ToAddress(dto.DeliveryAddress),
            dto.CustomerName, dto.CustomerPhone, dto.PaymentMethod);

    private static List<StorefrontOrderLineRequest> ToLines(IEnumerable<StorefrontOrderLineDto> lines) =>
        lines.Select(line => new StorefrontOrderLineRequest(line.MenuItemId, line.Quantity, line.Notes)).ToList();

    private static StorefrontDeliveryAddressRequest? ToAddress(StorefrontDeliveryAddressDto? address) =>
        address is null ? null : new StorefrontDeliveryAddressRequest(
            address.Street, address.City, address.Region, address.PostalCode, address.Country, address.Notes,
            address.Latitude, address.Longitude);
}
