using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Application.MealBooking;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

[ApiController]
[Route("api/v1/meal-booking/plans")]
[Authorize]
[RequireModuleEntitlement("corporate_meal_portal")]
public sealed class ContractMealPlansController : ControllerBase
{
    private readonly ContractMealPlanService _service;
    private readonly ITenantContext _tenantContext;

    public ContractMealPlansController(ContractMealPlanService service, ITenantContext tenantContext)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    private Guid RequireTenantId() => _tenantContext.TenantId
        ?? throw new UnauthorizedAccessException("Tenant context not resolved.");

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ContractMealPlanService.ContractMealPlanDto>>> List(CancellationToken ct)
        => Ok(await _service.ListAsync(RequireTenantId(), ct));

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create(
        [FromBody] ContractMealPlanService.SaveContractMealPlanRequest request, CancellationToken ct)
    {
        var validationError = ContractMealPlanService.Validate(request);
        if (validationError is not null)
            return BadRequest(new { message = validationError });

        try
        {
            var plan = await _service.CreateAsync(RequireTenantId(), request, ct);
            return StatusCode(StatusCodes.Status201Created, plan);
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(
        Guid id, [FromBody] ContractMealPlanService.SaveContractMealPlanRequest request, CancellationToken ct)
    {
        var validationError = ContractMealPlanService.Validate(request);
        if (validationError is not null)
            return BadRequest(new { message = validationError });

        try
        {
            var plan = await _service.UpdateAsync(RequireTenantId(), id, request, ct);
            return plan is null ? NotFound() : Ok(plan);
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }

    [HttpPost("{id:guid}/deactivate")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        var deactivated = await _service.DeactivateAsync(RequireTenantId(), id, ct);
        return deactivated ? NoContent() : NotFound();
    }
}
