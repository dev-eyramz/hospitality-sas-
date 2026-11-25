using HospitalitySaaS.Application.Ordering;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record CreateEvenSplitDto(int Count);
public record LineAllocationDto(Guid OrderLineItemId, int Quantity);
public record ItemizedSplitDto(string Label, List<LineAllocationDto> LineAllocations);
public record CreateItemizedSplitDto(List<ItemizedSplitDto> Splits);

[ApiController]
[Route("api/v1/orders/{orderId:guid}/splits")]
[RequireModuleEntitlement("pos_orders")]
public class OrderSplitsController : ControllerBase
{
    private readonly OrderSplitService _service;

    public OrderSplitsController(OrderSplitService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List(Guid orderId, CancellationToken ct)
    {
        var splits = await _service.ListAsync(orderId, ct);
        return Ok(splits.Select(s => new
        {
            s.Id, s.Label, s.Subtotal, s.Tax, s.TipAmount, s.Total,
            PaymentStatus = s.PaymentStatus.ToString(), s.CreatedAt
        }));
    }

    [HttpPost("even")]
    public async Task<IActionResult> CreateEven(Guid orderId, [FromBody] CreateEvenSplitDto dto, CancellationToken ct)
    {
        var result = await _service.CreateEvenSplitAsync(orderId, dto.Count, ct);
        return result.Success ? Ok(new { splitIds = result.SplitIds }) : Conflict(new { error = result.Error });
    }

    [HttpPost("itemized")]
    public async Task<IActionResult> CreateItemized(Guid orderId, [FromBody] CreateItemizedSplitDto dto, CancellationToken ct)
    {
        var requests = dto.Splits
            .Select(s => new CreateSplitRequest(
                s.Label,
                s.LineAllocations.Select(a => new LineAllocationRequest(a.OrderLineItemId, a.Quantity)).ToList()))
            .ToList();

        var result = await _service.CreateItemizedSplitAsync(orderId, requests, ct);
        return result.Success ? Ok(new { splitIds = result.SplitIds }) : Conflict(new { error = result.Error });
    }
}
