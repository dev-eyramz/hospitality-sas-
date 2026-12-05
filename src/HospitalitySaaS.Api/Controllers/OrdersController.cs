using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Kitchen;
using HospitalitySaaS.Application.Ordering;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record OrderLineDto(Guid MenuItemId, int Quantity, string? Notes);
public record DeliveryAddressDto(
    string Street,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country,
    string? Notes,
    [param: Range(-90, 90)] decimal? Latitude = null,
    [param: Range(-180, 180)] decimal? Longitude = null);
public record PlaceOrderDto(
    Guid VenueId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] FulfillmentType FulfillmentType,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] OrderChannel Channel,
    List<OrderLineDto> Lines,
    Guid? DiningTableId,
    [param: Required, StringLength(120)] string CustomerName,
    [param: Required, Phone, StringLength(40)] string CustomerPhone,
    DeliveryAddressDto? DeliveryAddress,
    Guid? ServedByStaffMemberId = null,
    [param: Required, StringLength(20)] string PaymentMethod = "cash");

public record UpdateOrderStatusDto([property: JsonConverter(typeof(JsonStringEnumConverter))] OrderStatus NewStatus);
public record CancelOrderDto(string Reason);
public record SetTipDto(decimal TipAmount);
public record UpdateOrderDto(
    string? CustomerName, string? CustomerPhone, Guid? DiningTableId,
    DeliveryAddressDto? DeliveryAddress, Guid? ServedByStaffMemberId, string? Notes);
public record AddOrderLineDto(Guid MenuItemId, int Quantity, string? Notes);
public record VoidLineDto(string Reason);
public record ApplyDiscountDto(decimal Amount, string Reason);
public record CompOrderDto(Guid CompedByStaffId, string Reason);

[ApiController]
[Route("api/v1/orders")]
[RequireModuleEntitlement("pos_orders")]
public class OrdersController : ControllerBase
{
    private readonly OrderService _orderService;
    private readonly KitchenTicketService _kitchenTicketService;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public OrdersController(OrderService orderService, KitchenTicketService kitchenTicketService, AppDbContext db, ITenantContext tenantContext)
    {
        _orderService = orderService;
        _kitchenTicketService = kitchenTicketService;
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet("workflow-options")]
    public async Task<ActionResult<OrderWorkflowOptionsDto>> WorkflowOptions([FromQuery] Guid? venueId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return BadRequest("No tenant resolved for this request.");

        var tenantCurrency = await _db.Set<Tenant>()
            .AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.CurrencyCode)
            .FirstOrDefaultAsync(ct);
        var currencyCode = tenantCurrency;

        if (venueId is Guid selectedVenueId)
        {
            var venue = await _db.Venues
                .AsNoTracking()
                .Where(item => item.Id == selectedVenueId && item.TenantId == tenantId)
                .Select(item => new { item.CurrencyCode })
                .FirstOrDefaultAsync(ct);
            if (venue is null)
                return NotFound("Venue not found.");

            currencyCode = venue.CurrencyCode ?? tenantCurrency;
        }

        currencyCode = currencyCode?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(currencyCode)
            || !await _db.IsoCurrencies.AsNoTracking().AnyAsync(currency => currency.Code == currencyCode, ct))
            return Conflict("A supported currency must be configured for this tenant or venue.");

        return Ok(OrderService.GetWorkflowOptions(currencyCode));
    }

    [HttpPost]
    public async Task<IActionResult> Place([FromBody] PlaceOrderDto dto, CancellationToken ct)
    {
        var request = new PlaceOrderRequest(
            dto.VenueId,
            dto.FulfillmentType,
            dto.Channel,
            dto.Lines.Select(l => new OrderLineRequest(l.MenuItemId, l.Quantity, l.Notes)).ToList(),
            dto.DiningTableId,
            dto.CustomerName,
            dto.CustomerPhone,
            dto.DeliveryAddress is null ? null : new DeliveryAddressRequest(
                dto.DeliveryAddress.Street, dto.DeliveryAddress.City, dto.DeliveryAddress.Region,
                dto.DeliveryAddress.PostalCode, dto.DeliveryAddress.Country, dto.DeliveryAddress.Notes,
                dto.DeliveryAddress.Latitude, dto.DeliveryAddress.Longitude),
            dto.ServedByStaffMemberId,
            PaymentMethod: dto.PaymentMethod);

        var result = await _orderService.PlaceOrderAsync(request, ct);
        return result.Success
            ? Ok(new { id = result.OrderId, total = result.Total, orderNumber = result.OrderNumber })
            : Conflict(new { error = result.Error });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var order = await _db.Set<Order>().AsNoTracking()
            .Include(o => o.LineItems)
            .FirstOrDefaultAsync(o => o.Id == id, ct);

        if (order is null)
            return NotFound();

        var latestPaymentStatus = await _db.Set<Payment>().AsNoTracking()
            .Where(payment => payment.OrderId == order.Id && payment.OrderSplitId == null)
            .OrderByDescending(payment => payment.CreatedAt)
            .Select(payment => payment.Status.ToString())
            .FirstOrDefaultAsync(ct);

        return Ok(new
        {
            order.Id,
            order.OrderNumber,
            FulfillmentType = order.FulfillmentType.ToString(),
            Channel = order.Channel.ToString(),
            Status = order.Status.ToString(),
            order.Subtotal,
            order.Tax,
            order.TipAmount,
            order.DiscountAmount,
            order.DiscountReason,
            order.Notes,
            order.Total,
            order.CustomerName,
            order.CustomerPhone,
            PaymentStatus = order.PaymentStatus.ToString(),
            LatestPaymentStatus = latestPaymentStatus,
            order.PaymentMethod,
            order.PlacedAt,
            Lines = order.LineItems.Select(l => new
            {
                l.Id, l.MenuItemNameSnapshot, l.Quantity, l.UnitPrice, l.LineTotal,
                l.TaxAmount, l.IsVoided, l.VoidReason, l.Notes
            })
        });
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid venueId, [FromQuery] OrderStatus? status, [FromQuery] DateOnly? date,
        [FromQuery] PageRequest page, CancellationToken ct)
    {
        var query = _db.Set<Order>().AsNoTracking().Where(o => o.VenueId == venueId);
        if (status is not null)
            query = query.Where(o => o.Status == status);
        if (date is not null)
            query = query.Where(o => o.OrderDate == date);

        var pageResult = await query
            .OrderByDescending(o => o.PlacedAt)
            .Select(o => new
            {
                o.Id, o.OrderNumber,
                o.FulfillmentType,
                o.Status,
                o.Total, o.PlacedAt, o.CustomerName, o.CustomerPhone, o.PaymentMethod, o.PaymentStatus
            })
            .ToPagedResultAsync(page, ct);

        var result = new PagedResult<object>(
            pageResult.Items.Select(o => (object)new
            {
                o.Id, o.OrderNumber,
                FulfillmentType = o.FulfillmentType.ToString(),
                Status = o.Status.ToString(),
                o.Total, o.PlacedAt, o.CustomerName, o.CustomerPhone, o.PaymentMethod,
                PaymentStatus = o.PaymentStatus.ToString()
            }).ToList(),
            pageResult.Page, pageResult.PageSize, pageResult.TotalCount);

        return Ok(result);
    }

    [HttpPost("{id:guid}/tip")]
    public async Task<IActionResult> SetTip(Guid id, [FromBody] SetTipDto dto, CancellationToken ct)
    {
        var result = await _orderService.SetTipAsync(id, dto.TipAmount, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateOrderStatusDto dto, CancellationToken ct)
    {
        if (dto.NewStatus == OrderStatus.Cancelled)
        {
            var canCancel = User.IsInRole("Owner") || User.IsInRole("Manager");
            if (!canCancel && Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                canCancel = await _db.Set<UserAccountJobRole>()
                    .AnyAsync(assignment => assignment.UserAccountId == userId
                        && assignment.JobRole == TenantJobRole.RestaurantOperations.ToString(), ct);
            }
            if (!canCancel)
                return Forbid();

            return await CancelAndVoidTicketsAsync(id, "Cancelled via status update", ct);
        }

        if (dto.NewStatus == OrderStatus.Confirmed)
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            var confirmation = await _orderService.UpdateStatusAsync(id, dto.NewStatus, ct);
            if (!confirmation.Success)
            {
                await transaction.RollbackAsync(ct);
                return Conflict(new { error = confirmation.Error });
            }

            var ticketResult = await _kitchenTicketService.GenerateTicketsForOrderAsync(id, ct);
            if (!ticketResult.Success)
            {
                await transaction.RollbackAsync(ct);
                return Conflict(new { error = $"Order confirmation failed; no kitchen tickets were created: {ticketResult.Error}" });
            }

            await transaction.CommitAsync(ct);
            return Ok();
        }

        var result = await _orderService.UpdateStatusAsync(id, dto.NewStatus, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });

        return Ok();
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] CancelOrderDto dto, CancellationToken ct)
    {
        return await CancelAndVoidTicketsAsync(id, dto.Reason, ct);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateOrderDto dto, CancellationToken ct)
    {
        var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null)
            return NotFound();

        if (order.Status != OrderStatus.Placed && order.Status != OrderStatus.Confirmed)
            return Conflict(new { error = $"Cannot update order in '{order.Status}' status." });

        if (dto.CustomerName is not null)
            order.CustomerName = dto.CustomerName;
        if (dto.CustomerPhone is not null)
            order.CustomerPhone = dto.CustomerPhone;
        if (dto.DiningTableId is not null)
            order.DiningTableId = dto.DiningTableId;
        if (dto.ServedByStaffMemberId is not null)
            order.ServedByStaffMemberId = dto.ServedByStaffMemberId;
        if (dto.Notes is not null)
            order.Notes = dto.Notes;
        if (dto.DeliveryAddress is not null)
        {
            order.DeliveryStreet = dto.DeliveryAddress.Street;
            order.DeliveryCity = dto.DeliveryAddress.City;
            order.DeliveryRegion = dto.DeliveryAddress.Region;
            order.DeliveryPostalCode = dto.DeliveryAddress.PostalCode;
            order.DeliveryCountry = dto.DeliveryAddress.Country;
            order.DeliveryNotes = dto.DeliveryAddress.Notes;
        }

        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpPost("{id:guid}/lines")]
    public async Task<IActionResult> AddLine(Guid id, [FromBody] AddOrderLineDto dto, CancellationToken ct)
    {
        var result = await _orderService.AddLineAsync(id, new OrderLineRequest(dto.MenuItemId, dto.Quantity, dto.Notes), ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });

        // Orchestration point (same pattern as UpdateStatus->
        // GenerateTicketsForOrderAsync): find the line we just added
        // and push it onto the right kitchen ticket. The order write
        // already committed above, so a failure here means "order has
        // the item, kitchen wasn't told" rather than losing the order
        // change — same known-gap shape as the Confirm path, not a new
        // one.
        var addedLine = await _db.Set<OrderLineItem>().AsNoTracking()
            .Where(l => l.OrderId == id).OrderByDescending(l => l.Id).FirstOrDefaultAsync(ct);
        if (addedLine is not null)
        {
            var ticketResult = await _kitchenTicketService.AddLineToTicketAsync(id, addedLine.Id, ct);
            if (!ticketResult.Success)
                return Ok(new { warning = $"Order line added but kitchen ticket update failed: {ticketResult.Error}" });
        }

        return Ok();
    }

    [HttpPost("{id:guid}/lines/{lineId:guid}/void")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> VoidLine(Guid id, Guid lineId, [FromBody] VoidLineDto dto, CancellationToken ct)
    {
        var result = await _orderService.VoidLineAsync(id, lineId, dto.Reason, ct);
        if (!result.Success)
            return Conflict(new { error = result.Error });

        await _kitchenTicketService.VoidLineOnTicketAsync(lineId, ct);
        return Ok();
    }

    [HttpPost("{id:guid}/discount")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Discount(Guid id, [FromBody] ApplyDiscountDto dto, CancellationToken ct)
    {
        var result = await _orderService.ApplyDiscountAsync(id, dto.Amount, dto.Reason, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/comp")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Comp(Guid id, [FromBody] CompOrderDto dto, CancellationToken ct)
    {
        var result = await _orderService.CompAsync(id, dto.CompedByStaffId, dto.Reason, ct);
        return result.Success ? Ok() : Conflict(new { error = result.Error });
    }

    /// <summary>
    /// Structured receipt data, not a rendered/printed document — this
    /// codebase has no printer integration (audit gap: "Printer
    /// integration"), so this returns exactly what a print template or
    /// PDF renderer downstream would need, and nothing this API can't
    /// actually back.
    /// </summary>
    [HttpGet("{id:guid}/receipt")]
    public async Task<IActionResult> GetReceipt(Guid id, CancellationToken ct)
    {
        var order = await _db.Set<Order>().AsNoTracking()
            .Include(o => o.LineItems)
            .FirstOrDefaultAsync(o => o.Id == id, ct);

        if (order is null)
            return NotFound();

        return Ok(new
        {
            order.Id,
            order.OrderNumber,
            order.OrderDate,
            order.PlacedAt,
            order.CustomerName,
            order.CustomerPhone,
            Lines = order.LineItems.Where(l => !l.IsVoided)
                .Select(l => new { l.MenuItemNameSnapshot, l.Quantity, l.UnitPrice, l.LineTotal }),
            order.Subtotal,
            order.Tax,
            order.DiscountAmount,
            order.TipAmount,
            order.Total,
            PaymentStatus = order.PaymentStatus.ToString(),
            order.PaymentMethod
        });
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null)
            return NotFound();

        if (order.Status != OrderStatus.Placed && order.Status != OrderStatus.Cancelled)
            return Conflict(new { error = $"Cannot delete order in '{order.Status}' status." });

        _db.Set<OrderLineItem>().RemoveRange(order.LineItems);
        _db.Set<Order>().Remove(order);
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    private async Task<IActionResult> CancelAndVoidTicketsAsync(Guid orderId, string reason, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var result = await _orderService.CancelAsync(orderId, reason, ct);
        if (!result.Success)
        {
            await transaction.RollbackAsync(ct);
            return Conflict(new { error = result.Error });
        }

        await _kitchenTicketService.VoidTicketsForOrderAsync(orderId, ct);
        await transaction.CommitAsync(ct);
        return Ok();
    }
}
