using HospitalitySaaS.Application.MealBooking;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

[ApiController]
[Route("api/v1/meal-booking/meal-types")]
[Authorize]
[RequireModuleEntitlement("corporate_meal_portal")]
public sealed class MealTypeOptionsController : ControllerBase
{
    private readonly MealTypeCatalogService _service;
    private readonly ITenantContext _tenantContext;

    public MealTypeOptionsController(MealTypeCatalogService service, ITenantContext tenantContext)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        return Ok(await _service.ListAsync(tenantId, ct));
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create(
        [FromBody] MealTypeCatalogService.CreateMealTypeRequest request,
        CancellationToken ct)
    {
        try
        {
            var option = await _service.CreateAsync(RequireTenantId(), request, ct);
            return CreatedAtAction(nameof(List), new { }, option);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] MealTypeCatalogService.UpdateMealTypeRequest request,
        CancellationToken ct)
    {
        try
        {
            var option = await _service.UpdateAsync(RequireTenantId(), id, request, ct);
            return option is null ? NotFound() : Ok(option);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    private Guid RequireTenantId() => _tenantContext.TenantId
        ?? throw new UnauthorizedAccessException("Tenant context not resolved.");
}
