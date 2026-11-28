using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HospitalitySaaS.Application.Storefront;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record TeamMealOrderDto(
    DateOnly MealDate,
    [property: Required, StringLength(20)] string MealType,
    [property: Required, StringLength(200)] string MenuItemName,
    Guid? MenuItemId,
    [property: Range(1, 20)] int Quantity = 1);
public record DeclineTeamOrderRequestDto([property: StringLength(500)] string? Reason);

/// <summary>
/// Team (Institution/Group) ordering and administration on the storefront.
/// All routes need a Customer token; whether the caller is an active Team
/// member / the team admin is decided in TeamOrderService from the
/// database, not from token claims.
/// </summary>
[ApiController]
[Authorize(Roles = "Customer")]
[Route("api/v1/storefront/team")]
[RequireModuleEntitlement("storefront_online_ordering")]
public class StorefrontTeamOrdersController : ControllerBase
{
    private readonly TeamOrderService _service;
    public StorefrontTeamOrdersController(TeamOrderService service) { _service = service; }

    private Guid AccountId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private IActionResult Fail<T>(TeamResult<T> r) =>
        r.Error is "This action is only available to active team accounts." or "Only the team administrator can do this."
            ? StatusCode(403, new { error = r.Error })
            : BadRequest(new { error = r.Error });

    [HttpGet("menu")]
    public async Task<IActionResult> Menu([FromQuery] DateOnly date, [FromQuery] string? mealType, CancellationToken ct)
    {
        var r = await _service.GetMenuAsync(AccountId, date, mealType, ct);
        return r.Success ? Ok(r.Value) : Fail(r);
    }

    [HttpPost("meal-orders")]
    public async Task<IActionResult> Place(TeamMealOrderDto dto, CancellationToken ct)
    {
        var r = await _service.PlaceOrderAsync(AccountId,
            new TeamMealOrderInput(dto.MealDate, dto.MealType.Trim().ToUpperInvariant(), dto.MenuItemName, dto.MenuItemId, dto.Quantity), ct);
        return r.Success ? Ok(r.Value) : Fail(r);
    }

    [HttpGet("order-requests")]
    public async Task<IActionResult> OrderRequests([FromQuery] bool wholeTeam, CancellationToken ct)
    {
        var r = await _service.ListOrderRequestsAsync(AccountId, wholeTeam, ct);
        return r.Success ? Ok(r.Value) : Fail(r);
    }

    [HttpPost("order-requests/{requestId:guid}/approve")]
    public async Task<IActionResult> ApproveOrderRequest(Guid requestId, CancellationToken ct)
    {
        var r = await _service.ApproveOrderRequestAsync(AccountId, requestId, ct);
        return r.Success ? Ok(r.Value) : Fail(r);
    }

    [HttpPost("order-requests/{requestId:guid}/decline")]
    public async Task<IActionResult> DeclineOrderRequest(
        Guid requestId, [FromBody] DeclineTeamOrderRequestDto dto, CancellationToken ct)
    {
        var r = await _service.DeclineOrderRequestAsync(AccountId, requestId, dto.Reason, ct);
        return r.Success ? NoContent() : Fail(r);
    }

    [HttpDelete("order-requests/{requestId:guid}")]
    public async Task<IActionResult> CancelOrderRequest(Guid requestId, CancellationToken ct)
    {
        var r = await _service.CancelOrderRequestAsync(AccountId, requestId, ct);
        return r.Success ? NoContent() : Fail(r);
    }

    [HttpGet("meal-orders")]
    public async Task<IActionResult> List([FromQuery] bool wholeTeam, [FromQuery] DateOnly? date, CancellationToken ct)
    {
        var r = await _service.ListOrdersAsync(AccountId, wholeTeam, date, ct);
        return r.Success ? Ok(r.Value) : Fail(r);
    }

    [HttpDelete("meal-orders/{orderId:guid}")]
    public async Task<IActionResult> Cancel(Guid orderId, CancellationToken ct)
    {
        var r = await _service.CancelOrderAsync(AccountId, orderId, ct);
        return r.Success ? NoContent() : Fail(r);
    }

    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        var r = await _service.GetSummaryAsync(AccountId, ct);
        return r.Success ? Ok(r.Value) : Fail(r);
    }

    [HttpGet("invoices")]
    public async Task<IActionResult> Invoices(CancellationToken ct)
    {
        var r = await _service.ListInvoicesAsync(AccountId, ct);
        return r.Success ? Ok(r.Value) : Fail(r);
    }

    [HttpGet("member-allocations")]
    public async Task<IActionResult> GetMemberAllocations(CancellationToken ct)
    {
        var r = await _service.GetBudgetAllocationsAsync(AccountId, ct);
        return r.Success ? Ok(r.Value) : Fail(r);
    }

    [HttpPut("member-allocations")]
    public async Task<IActionResult> SaveMemberAllocations(
        [FromBody] SaveTeamBudgetAllocationsRequest request, CancellationToken ct)
    {
        var r = await _service.SaveBudgetAllocationsAsync(AccountId, request, ct);
        return r.Success ? Ok(r.Value) : Fail(r);
    }

    [HttpPost("members/{accountId:guid}/suspend")]
    public async Task<IActionResult> Suspend(Guid accountId, CancellationToken ct)
    {
        var r = await _service.SetMemberActiveAsync(AccountId, accountId, false, ct);
        return r.Success ? NoContent() : Fail(r);
    }

    [HttpPost("members/{accountId:guid}/reactivate")]
    public async Task<IActionResult> Reactivate(Guid accountId, CancellationToken ct)
    {
        var r = await _service.SetMemberActiveAsync(AccountId, accountId, true, ct);
        return r.Success ? NoContent() : Fail(r);
    }
}
