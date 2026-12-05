using System.Security.Claims;
using HospitalitySaaS.Application.MealBooking;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Tenant-facing endpoints for managing contract entities (Corporate/Family)
/// in the meal booking system.
/// </summary>
[ApiController]
[Route("api/v1/meal-booking/entities")]
[Authorize]
[RequireModuleEntitlement("corporate_meal_portal")]
public class ContractEntitiesController : ControllerBase
{
    private readonly ContractEntityService _service;
    private readonly EntityAdminPortalService _adminPortalService;
    private readonly EntityContractProposalService _proposalService;
    private readonly ITenantContext _tenantContext;

    public ContractEntitiesController(
        ContractEntityService service,
        EntityAdminPortalService adminPortalService,
        EntityContractProposalService proposalService,
        ITenantContext tenantContext)
    {
        _service = service;
        _adminPortalService = adminPortalService;
        _proposalService = proposalService;
        _tenantContext = tenantContext;
    }
    private Guid RequireTenantId() => _tenantContext.TenantId
        ?? throw new UnauthorizedAccessException("Tenant context not resolved.");

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var entities = await _service.ListAsync(tenantId, ct);
        return Ok(entities);
    }
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var entity = await _service.GetAsync(RequireTenantId(), id, ct);
        if (entity is null) return NotFound();
        return Ok(entity);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] ContractEntityService.CreateEntityRequest request, CancellationToken ct)
    {
        try
        {
            var tenantId = RequireTenantId();
            var entity = await _service.CreateAsync(tenantId, request, ct);
            return CreatedAtAction(nameof(Get), new { id = entity.Id }, entity);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ContractEntityService.UpdateEntityRequest request, CancellationToken ct)
    {
        try
        {
            var entity = await _service.UpdateAsync(RequireTenantId(), id, request, ct);
            if (entity is null) return NotFound();
            return Ok(entity);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var deleted = await _service.DeleteAsync(RequireTenantId(), id, ct);
        if (!deleted) return NotFound();
        return NoContent();
    }

    [HttpGet("{id:guid}/dashboard")]
    public async Task<IActionResult> GetDashboard(Guid id, CancellationToken ct)
    {
        var dashboard = await _service.GetDashboardAsync(RequireTenantId(), id, ct);
        if (dashboard is null) return NotFound();
        return Ok(dashboard);
    }

    [HttpGet("{id:guid}/contract-proposals")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListContractProposals(Guid id, CancellationToken ct)
    {
        var proposals = await _proposalService.ListForTenantAsync(RequireTenantId(), id, ct);
        return Ok(proposals);
    }

    [HttpPost("{id:guid}/contract-proposals/{proposalId:guid}/review")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ReviewContractProposal(
        Guid id, Guid proposalId,
        [FromBody] ReviewEntityContractProposalRequest request, CancellationToken ct)
    {
        try
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            Guid? reviewerId = Guid.TryParse(userId, out var parsedUserId) ? parsedUserId : null;
            var proposal = await _proposalService.ReviewAsync(
                RequireTenantId(), id, proposalId, request, reviewerId, ct);
            return proposal is null ? NotFound() : Ok(proposal);
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }

    [HttpGet("{id:guid}/admin-access-links")]
    public async Task<IActionResult> ListAdminAccessLinks(Guid id, CancellationToken ct) =>
        Ok(await _adminPortalService.ListLinksAsync(RequireTenantId(), id, ct));

    [HttpPost("{id:guid}/admin-access-links")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreateAdminAccessLink(
        Guid id, [FromBody] CreateEntityAdminAccessLinkRequest request, CancellationToken ct)
    {
        try
        {
            var link = await _adminPortalService.CreateLinkAsync(RequireTenantId(), id, request, ct);
            return link is null ? NotFound() : Ok(link);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpDelete("{id:guid}/admin-access-links/{linkId:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RevokeAdminAccessLink(Guid id, Guid linkId, CancellationToken ct)
    {
        var revoked = await _adminPortalService.RevokeLinkAsync(RequireTenantId(), id, linkId, ct);
        return revoked ? NoContent() : NotFound();
    }
}

/// <summary>
/// Tenant-facing endpoints for managing entity members (staff/family).
/// </summary>
[ApiController]
[Route("api/v1/meal-booking/entities/{entityId:guid}/members")]
[Authorize]
public class EntityMembersController : ControllerBase
{
    private readonly EntityMemberService _service;
    private readonly ITenantContext _tenantContext;

    public EntityMembersController(EntityMemberService service, ITenantContext tenantContext)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List(Guid entityId, CancellationToken ct)
    {
        var members = await _service.ListAsync(entityId, ct);
        return Ok(members);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid entityId, Guid id, CancellationToken ct)
    {
        var member = await _service.GetAsync(id, ct);
        if (member is null || member.ContractEntityId != entityId) return NotFound();
        return Ok(member);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create(Guid entityId, [FromBody] EntityMemberService.CreateMemberRequest request, CancellationToken ct)
    {
        var member = await _service.CreateAsync(entityId, request, ct);
        return CreatedAtAction(nameof(Get), new { entityId, id = member.Id }, member);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid entityId, Guid id, [FromBody] EntityMemberService.UpdateMemberRequest request, CancellationToken ct)
    {
        var member = await _service.UpdateAsync(id, request, ct);
        if (member is null) return NotFound();
        return Ok(member);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid entityId, Guid id, CancellationToken ct)
    {
        var deleted = await _service.DeleteAsync(id, ct);
        if (!deleted) return NotFound();
        return NoContent();
    }

    [HttpPut("{id:guid}/preferences")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdatePreferences(Guid entityId, Guid id, [FromBody] EntityMemberService.UpdatePreferencesRequest request, CancellationToken ct)
    {
        var prefs = await _service.UpdatePreferencesAsync(id, request, ct);
        if (prefs is null) return NotFound();
        return Ok(prefs);
    }

    [HttpPost("bulk-import")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> BulkImport(Guid entityId, [FromBody] List<EntityMemberService.BulkImportMemberRequest> members, CancellationToken ct)
    {
        var imported = await _service.BulkImportAsync(entityId, members, ct);
        return Ok(imported);
    }
}

/// <summary>
/// Tenant-facing endpoints for managing meal plan schedules.
/// </summary>
[ApiController]
[Route("api/v1/meal-booking/schedules")]
[Authorize]
public class MealPlanSchedulesController : ControllerBase
{
    private readonly MealPlanScheduleService _service;
    private readonly ITenantContext _tenantContext;

    public MealPlanSchedulesController(MealPlanScheduleService service, ITenantContext tenantContext)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    private Guid RequireTenantId() => _tenantContext.TenantId
        ?? throw new UnauthorizedAccessException("Tenant context not resolved.");

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var schedules = await _service.ListAsync(tenantId, ct);
        return Ok(schedules);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var schedule = await _service.GetAsync(id, ct);
        if (schedule is null) return NotFound();
        return Ok(schedule);
    }

    [HttpGet("available")]
    public async Task<IActionResult> GetAvailable([FromQuery] DateOnly date, [FromQuery] string? mealType, CancellationToken ct)
    {
        var tenantId = RequireTenantId();
        var schedules = await _service.GetAvailableAsync(tenantId, date, mealType, ct);
        return Ok(schedules);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Create([FromBody] MealPlanScheduleService.CreateScheduleRequest request, CancellationToken ct)
    {
        try
        {
            var tenantId = RequireTenantId();
            var schedule = await _service.CreateAsync(tenantId, request, ct);
            return CreatedAtAction(nameof(Get), new { id = schedule.Id }, schedule);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Update(Guid id, [FromBody] MealPlanScheduleService.UpdateScheduleRequest request, CancellationToken ct)
    {
        try
        {
            var schedule = await _service.UpdateAsync(id, request, ct);
            if (schedule is null) return NotFound();
            return Ok(schedule);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("{id:guid}/publish")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Publish(Guid id, CancellationToken ct)
    {
        try
        {
            var published = await _service.PublishAsync(id, ct);
            if (!published) return NotFound();
            return Ok(new { message = "Schedule published." });
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var deleted = await _service.DeleteAsync(id, ct);
        if (!deleted) return NotFound();
        return NoContent();
    }
}

/// <summary>
/// Tenant-facing endpoints for managing meal orders and kitchen reports.
/// </summary>
[ApiController]
[Route("api/v1/meal-booking/entities/{entityId:guid}/orders")]
[Authorize]
public class MealOrdersController : ControllerBase
{
    private readonly MealOrderService _service;
    private readonly ITenantContext _tenantContext;

    public MealOrdersController(MealOrderService service, ITenantContext tenantContext)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    [HttpGet("~/api/v1/meal-booking/orders")]
    [RequireModuleEntitlement("corporate_meal_portal")]
    public async Task<IActionResult> ListTenantBookings([FromQuery] DateOnly date, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            return BadRequest(new { error = "No tenant resolved for this request." });

        return Ok(await _service.ListTenantBookingsAsync(tenantId, date, ct));
    }

    [HttpGet]
    public async Task<IActionResult> List(Guid entityId, [FromQuery] DateOnly? date, [FromQuery] string? status, CancellationToken ct)
    {
        var orders = await _service.ListOrdersAsync(entityId, date, status, ct);
        return Ok(orders);
    }

    [HttpPost]
    public async Task<IActionResult> Place(Guid entityId, [FromBody] MealOrderService.PlaceOrderRequest request, CancellationToken ct)
    {
        try
        {
            var order = await _service.PlaceOrderAsync(entityId, request, ct);
            return Ok(order);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("bulk")]
    public async Task<IActionResult> BulkPlace(Guid entityId, [FromBody] MealOrderService.BulkPlaceOrderRequest request, CancellationToken ct)
    {
        try
        {
            var orders = await _service.BulkPlaceOrdersAsync(entityId, request, ct);
            return Ok(orders);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPut("{id:guid}/status")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> UpdateStatus(Guid entityId, Guid id, [FromBody] string status, CancellationToken ct)
    {
        var order = await _service.UpdateStatusAsync(id, status, null, ct);
        if (order is null) return NotFound();
        return Ok(order);
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid entityId, Guid id, [FromBody] string? reason, CancellationToken ct)
    {
        try
        {
            var cancelled = await _service.CancelOrderAsync(id, reason, ct);
            if (!cancelled) return BadRequest(new { message = "Cannot cancel this order." });
            return Ok(new { message = "Order cancelled." });
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }
}

/// <summary>
/// Tenant-facing endpoint for kitchen production reports.
/// </summary>
[ApiController]
[Route("api/v1/meal-booking/kitchen")]
[Authorize(Roles = "Owner,Manager")]
public class KitchenReportsController : ControllerBase
{
    private readonly MealOrderService _service;
    private readonly ITenantContext _tenantContext;

    public KitchenReportsController(MealOrderService service, ITenantContext tenantContext)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary([FromQuery] DateOnly date, CancellationToken ct)
    {
        var tenantId = _tenantContext.TenantId
            ?? throw new UnauthorizedAccessException("Tenant context not resolved.");
        var summary = await _service.GetKitchenSummaryAsync(tenantId, date, ct);
        if (summary is null) return NotFound(new { message = "No orders for this date." });
        return Ok(summary);
    }
}

/// <summary>
/// Tenant-facing endpoints for managing access links and credit ledger.
/// </summary>
[ApiController]
[Route("api/v1/meal-booking/entities/{entityId:guid}")]
[Authorize]
public class EntityAccessAndLedgerController : ControllerBase
{
    private readonly AccessLinkService _linkService;
    private readonly CreditLedgerService _ledgerService;
    private readonly EntityCreditTopUpService _creditTopUpService;

    public EntityAccessAndLedgerController(
        AccessLinkService linkService,
        CreditLedgerService ledgerService,
        EntityCreditTopUpService creditTopUpService)
    {
        _linkService = linkService;
        _ledgerService = ledgerService;
        _creditTopUpService = creditTopUpService;
    }

    // Access Links
    [HttpGet("access-links")]
    public async Task<IActionResult> ListLinks(Guid entityId, CancellationToken ct)
    {
        var links = await _linkService.ListLinksAsync(entityId, ct);
        return Ok(links);
    }

    [HttpPost("access-links")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreateLink(Guid entityId, [FromBody] AccessLinkService.CreateLinkRequest request, CancellationToken ct)
    {
        try
        {
            var link = await _linkService.CreateLinkAsync(entityId, request, ct);
            return Ok(link);
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    [HttpPost("access-links/{linkId:guid}/deactivate")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> DeactivateLink(Guid entityId, Guid linkId, CancellationToken ct)
    {
        var deactivated = await _linkService.DeactivateLinkAsync(linkId, ct);
        if (!deactivated) return NotFound();
        return Ok(new { message = "Link deactivated." });
    }

    // Credit Ledger
    [HttpGet("ledger")]
    public async Task<IActionResult> ListLedger(Guid entityId, [FromQuery] int limit = 100, CancellationToken ct = default)
    {
        var entries = await _ledgerService.ListEntriesAsync(entityId, limit, ct);
        return Ok(entries);
    }

    [HttpGet("balance")]
    public async Task<IActionResult> GetBalance(Guid entityId, CancellationToken ct)
    {
        var balance = await _ledgerService.GetBalanceAsync(entityId, ct);
        return Ok(new { balance });
    }

    [HttpGet("collection-partners")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ListCollectionPartners(Guid entityId, CancellationToken ct)
    {
        var partners = await _creditTopUpService.GetCollectionPartnersForTenantAsync(entityId, ct);
        return partners is null ? NotFound() : Ok(partners);
    }

    [HttpPost("top-ups")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> CreateTopUp(
        Guid entityId, [FromBody] EntityCreditTopUpRequest request, CancellationToken ct)
    {
        var result = await _creditTopUpService.InitiateForTenantAsync(entityId, request, ct);
        return result.Error is null ? Ok(result) : BadRequest(new { message = result.Error });
    }

    [HttpPost("top-ups/{topUpId:guid}/refresh")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> RefreshTopUp(Guid entityId, Guid topUpId, CancellationToken ct)
    {
        var topUp = await _creditTopUpService.RefreshForTenantAsync(entityId, topUpId, ct);
        return topUp is null ? NotFound() : Ok(topUp);
    }
}
