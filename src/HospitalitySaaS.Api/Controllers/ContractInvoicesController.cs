using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Application.MealBooking;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

[ApiController]
[Route("api/v1/meal-booking/entities/{entityId:guid}/invoices")]
[Authorize]
[RequireModuleEntitlement("corporate_meal_portal")]
public sealed class ContractInvoicesController : ControllerBase
{
    private readonly ContractInvoiceService _service;
    private readonly ITenantContext _tenantContext;

    public ContractInvoicesController(ContractInvoiceService service, ITenantContext tenantContext)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    private Guid RequireTenantId() => _tenantContext.TenantId
        ?? throw new UnauthorizedAccessException("Tenant context not resolved.");

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ContractInvoiceService.ContractInvoiceDto>>> List(
        Guid entityId, CancellationToken ct)
        => Ok(await _service.ListAsync(RequireTenantId(), entityId, ct));

    [HttpPost("generate")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Generate(
        Guid entityId, [FromBody] ContractInvoiceService.GenerateInvoiceRequest request, CancellationToken ct)
    {
        try
        {
            var invoice = await _service.GenerateAsync(RequireTenantId(), entityId, request, ct);
            return StatusCode(StatusCodes.Status201Created, invoice);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("{invoiceId:guid}/mark-paid")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> MarkPaid(
        Guid entityId, Guid invoiceId,
        [FromBody] ContractInvoiceService.MarkInvoicePaidRequest request, CancellationToken ct)
    {
        try
        {
            var invoice = await _service.MarkPaidAsync(
                RequireTenantId(), entityId, invoiceId, request.PaymentReference, ct);
            return invoice is null ? NotFound() : Ok(invoice);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("{invoiceId:guid}/cancel")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Cancel(Guid entityId, Guid invoiceId, CancellationToken ct)
    {
        try
        {
            var cancelled = await _service.CancelAsync(RequireTenantId(), entityId, invoiceId, ct);
            return cancelled ? NoContent() : NotFound();
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }
}
