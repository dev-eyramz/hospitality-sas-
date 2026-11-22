using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using HospitalitySaaS.Application.Storefront;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

// Production-readiness fix: this controller is the first genuinely
// public, anonymous, internet-facing surface in the app (staff
// endpoints assume a trusted org user; these don't). [ApiController]
// runs automatic model validation against these attributes BEFORE any
// action method body executes, returning a 400 with field-level errors
// — none of that happened before these were added. Limits are
// deliberately generous (not business rules, just "stop obviously
// malformed or abusive payloads before they reach the DB/jsonb
// columns").
public record RegisterIndividualDto(
    [property: Required, EmailAddress, StringLength(254)] string Email,
    [property: Phone, StringLength(32)] string? Phone,
    [property: Required, StringLength(100, MinimumLength = 1)] string FirstName,
    [property: Required, StringLength(100, MinimumLength = 1)] string LastName,
    Dictionary<string, object>? KycData,
    bool AcceptedTerms,
    bool AcceptedPrivacy);

public record RegisterTeamDto(
    [property: Required, EmailAddress, StringLength(254)] string Email,
    [property: Phone, StringLength(32)] string? Phone,
    [property: Required, StringLength(200, MinimumLength = 1)] string TeamName,
    [property: Required, StringLength(100, MinimumLength = 1)] string AdminName,
    CustomerTeamKind TeamKind,
    Dictionary<string, object>? KybData,
    bool AcceptedTerms,
    bool AcceptedPrivacy);

public record AttachDocumentDto(
    [property: Required] Guid CustomerAccountId,
    [property: Required] Guid FileUploadId,
    [property: Required, StringLength(50)] string DocumentType);

public record CustomerLoginDto(
    [property: Required, EmailAddress, StringLength(254)] string Email,
    [property: Required, StringLength(200, MinimumLength = 1)] string Password);

public record CustomerRefreshDto([property: Required] string RefreshToken);

public record CustomerChangePasswordDto(
    [property: Required] string CurrentPassword,
    // Mirrors the complexity floor used for staff passwords elsewhere
    // in AuthService — a 12-char temp password should not be replaced
    // with something weaker.
    [property: Required, StringLength(200, MinimumLength = 8)] string NewPassword);

public record RejectRegistrationDto([property: Required, StringLength(1000, MinimumLength = 1)] string Reason);

public record StorefrontTenantDto(Guid Id, string Name, string Subdomain, string? VenueTypeDefault);
public record StorefrontVenueDto(Guid Id, string Name, string VenueType, string? OperatingHours);
public record StorefrontMenuItemDto(Guid Id, string Name, string? Description, string? Category, decimal Price, string? PhotoUrl, Guid VenueId);

/// <summary>
/// Public, anonymous, tenant-scoped read surface for the storefront's
/// browse pages — "menu/venue browse pages (no login required)" per
/// the locked scope. Reuses the same MenuItem/Venue/Tenant tables the
/// staff-facing controllers already read, but as a deliberately
/// separate, narrower, [AllowAnonymous] projection: no cost, margin,
/// recipe, or ingredient data — a shopper only ever sees what they'd
/// see on a printed menu. MenuItemsController/VenuesController stay
/// staff-only (their FallbackPolicy still requires an authenticated
/// staff/admin token); this controller exists so a customer never
/// needs one just to look at what's on offer.
/// </summary>
[ApiController]
[Route("api/v1/storefront")]
[AllowAnonymous]
public class StorefrontBrowseController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public StorefrontBrowseController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Storefront header/branding info — what the UI calls itself
    /// before anything else loads. TenantResolutionMiddleware already
    /// resolved TenantId from the Host header; this just returns the
    /// display fields for it. 404 (not "no tenant") when the subdomain
    /// doesn't map to anything, so the frontend can distinguish "you
    /// mistyped the URL" from "this tenant has no menu yet."
    /// </summary>
    [HttpGet("tenant")]
    public async Task<IActionResult> GetTenant(CancellationToken ct)
    {
        if (_tenantContext.TenantId is null) return NotFound();

        var tenant = await _db.Tenants.AsNoTracking()
            .Where(t => t.Id == _tenantContext.TenantId && t.Status == "active")
            .Select(t => new StorefrontTenantDto(t.Id, t.Name, t.Subdomain, t.VenueTypeDefault))
            .FirstOrDefaultAsync(ct);

        return tenant is null ? NotFound() : Ok(tenant);
    }

    [HttpGet("venues")]
    public async Task<IActionResult> ListVenues(CancellationToken ct)
    {
        var venues = await _db.Venues.AsNoTracking()
            .Where(v => v.IsActive)
            .OrderBy(v => v.Name)
            .Select(v => new StorefrontVenueDto(v.Id, v.Name, v.VenueType.ToString(), v.OperatingHours))
            .ToListAsync(ct);

        return Ok(venues);
    }

    /// <summary>
    /// Menu browse — optionally scoped to one venue. Mirrors
    /// MenuItemsController.List's IsActive/ordering but additionally
    /// filters IsAvailable (a shopper shouldn't be shown, let alone
    /// order, something the kitchen has 86'd) and narrows the
    /// projection to storefront-safe fields only.
    /// </summary>
    [HttpGet("menu")]
    public async Task<IActionResult> ListMenu([FromQuery] Guid? venueId, CancellationToken ct)
    {
        var query = _db.MenuItems.AsNoTracking().Where(m => m.IsActive && m.IsAvailable);
        if (venueId is not null) query = query.Where(m => m.VenueId == venueId);

        var items = await query
            .OrderBy(m => m.Category).ThenBy(m => m.Name)
            .Select(m => new StorefrontMenuItemDto(m.Id, m.Name, m.Description, m.Category, m.Price, m.PhotoUrl, m.VenueId))
            .ToListAsync(ct);

        return Ok(items);
    }
}

/// <summary>
/// Public, tenant-scoped storefront endpoints. Deliberately NOT under
/// /api/v1/auth — that path is exempt from TenantResolutionMiddleware
/// (staff can log in from an admin URL with no tenant subdomain, and
/// resolve the tenant from the request body instead — see
/// AuthController). This controller wants the OPPOSITE: the tenant
/// MUST come from the Host header's subdomain, because "you can only
/// register or log in if you're on your tenant's storefront URL" is
/// the whole point (per product spec). So /api/v1/storefront/* is left
/// off the exempt list on purpose and rides the normal subdomain
/// resolution path.
///
/// [EnableRateLimiting("auth")] on the same set of endpoints
/// AuthController rate-limits (register/login/refresh) — same
/// credential-stuffing/enumeration exposure.
/// </summary>
[ApiController]
[Route("api/v1/storefront/auth")]
public class StorefrontAuthController : ControllerBase
{
    private readonly CustomerAccountService _service;

    public StorefrontAuthController(CustomerAccountService service)
    {
        _service = service;
    }

    [HttpPost("register/individual")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> RegisterIndividual(RegisterIndividualDto dto, CancellationToken ct)
    {
        var result = await _service.RegisterIndividualAsync(
            new RegisterIndividualRequest(dto.Email, dto.Phone, dto.FirstName, dto.LastName, dto.KycData, dto.AcceptedTerms, dto.AcceptedPrivacy), ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok(new { customerAccountId = result.CustomerAccountId, status = "PendingApproval" });
    }

    [HttpPost("register/team")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> RegisterTeam(RegisterTeamDto dto, CancellationToken ct)
    {
        var result = await _service.RegisterTeamAsync(
            new RegisterTeamRequest(dto.Email, dto.Phone, dto.TeamName, dto.AdminName, dto.TeamKind, dto.KybData, dto.AcceptedTerms, dto.AcceptedPrivacy), ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok(new { customerAccountId = result.CustomerAccountId, status = "PendingApproval" });
    }

    [HttpPost("register/{customerAccountId:guid}/documents")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> AttachDocument(Guid customerAccountId, AttachDocumentDto dto, CancellationToken ct)
    {
        var result = await _service.AttachDocumentAsync(customerAccountId, dto.FileUploadId, dto.DocumentType, ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok();
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login(CustomerLoginDto dto, CancellationToken ct)
    {
        var result = await _service.LoginAsync(
            new CustomerLoginRequest(dto.Email, dto.Password, Request.Headers.UserAgent.ToString(), HttpContext.Connection.RemoteIpAddress?.ToString()), ct);
        if (!result.Success) return Unauthorized(new { error = result.Error });
        return Ok(new { token = result.Token, expiresAt = result.ExpiresAt, refreshToken = result.RefreshToken, mustChangePassword = result.MustChangePassword });
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Refresh(CustomerRefreshDto dto, CancellationToken ct)
    {
        var result = await _service.RefreshAsync(dto.RefreshToken, Request.Headers.UserAgent.ToString(), HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        if (!result.Success) return Unauthorized(new { error = result.Error });
        return Ok(new { token = result.Token, expiresAt = result.ExpiresAt, refreshToken = result.RefreshToken });
    }

    [HttpPost("change-password")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> ChangePassword(CustomerChangePasswordDto dto, CancellationToken ct)
    {
        var customerAccountId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var result = await _service.ChangePasswordAsync(customerAccountId, dto.CurrentPassword, dto.NewPassword, ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok();
    }

    [HttpGet("me")]
    [Authorize(Roles = "Customer")]
    public IActionResult Me() => Ok(new
    {
        customerAccountId = User.FindFirstValue(ClaimTypes.NameIdentifier),
        email = User.FindFirstValue(ClaimTypes.Email),
        entityType = User.FindFirstValue("entity_type"),
        contractEntityId = User.FindFirstValue("contract_entity_id"),
    });
}

/// <summary>
/// Tenant-admin (Owner/Manager) side of the storefront registration
/// workflow — reviewing and approving/rejecting the KYC/KYB
/// submissions StorefrontAuthController accepts. Lives under
/// /api/v1/storefront/registrations rather than /api/v1/auth/users
/// (AuthController's staff-account admin surface) because these are
/// customer applications, not staff accounts — a different resource,
/// reviewed by a different role check, even though both happen to be
/// "an admin approving somebody's access."
/// </summary>
[ApiController]
[Route("api/v1/storefront/registrations")]
[Authorize(Roles = "Owner,Manager")]
public class StorefrontRegistrationsController : ControllerBase
{
    private readonly CustomerAccountService _service;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public StorefrontRegistrationsController(CustomerAccountService service, AppDbContext db, ITenantContext tenantContext)
    {
        _service = service;
        _db = db;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] CustomerAccountStatus? status, CancellationToken ct)
    {
        var query = _db.CustomerAccounts.Where(a => a.TenantId == _tenantContext.TenantId);
        if (status is not null) query = query.Where(a => a.Status == status);

        var rows = await query
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new
            {
                a.Id,
                a.EntityType,
                a.TeamKind,
                a.Email,
                a.Phone,
                a.FirstName,
                a.LastName,
                a.TeamName,
                a.AdminName,
                a.KycKybData,
                a.Status,
                a.RejectedReason,
                a.CreatedAt,
            })
            .ToListAsync(ct);

        // Enums as names ("Team", "PendingApproval"): the API has no global
        // string-enum JSON setting, and the staff UI compares against names.
        var results = rows.Select(a => new
        {
            a.Id,
            EntityType = a.EntityType.ToString(),
            TeamKind = a.TeamKind?.ToString(),
            a.Email, a.Phone, a.FirstName, a.LastName, a.TeamName, a.AdminName, a.KycKybData,
            Status = a.Status.ToString(),
            a.RejectedReason, a.CreatedAt,
        }).ToList();

        return Ok(results);
    }

    [HttpGet("{id:guid}/documents")]
    public async Task<IActionResult> ListDocuments(Guid id, CancellationToken ct)
    {
        var docs = await _db.CustomerAccountDocuments
            .Where(d => d.CustomerAccountId == id && d.TenantId == _tenantContext.TenantId)
            .Select(d => new { d.Id, d.DocumentType, d.FileUploadId, d.CreatedAt })
            .ToListAsync(ct);
        return Ok(docs);
    }

    [HttpPost("{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, CancellationToken ct)
    {
        var approverId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var result = await _service.ApproveAsync(id, approverId, ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok();
    }

    [HttpPost("{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, RejectRegistrationDto dto, CancellationToken ct)
    {
        var result = await _service.RejectAsync(id, dto.Reason, ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok();
    }
}

public record PlaceStorefrontOrderDto(
    [property: Required] Guid VenueId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] FulfillmentType FulfillmentType,
    [property: Required, MinLength(1)] List<StorefrontOrderLineRequest> Lines,
    StorefrontDeliveryAddressRequest? DeliveryAddress);

public record CreateRecurringTemplateDto(
    [property: Required] Guid VenueId,
    [property: Required, StringLength(100, MinimumLength = 1)] string Name,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] FulfillmentType FulfillmentType,
    [property: Required, MinLength(1)] List<StorefrontOrderLineRequest> Lines,
    [property: Required] string ActiveDays,
    StorefrontDeliveryAddressRequest? DeliveryAddress);

/// <summary>
/// Order placement for Individual storefront customers (closes the
/// "placing an order as a CustomerAccount" open item) plus their
/// recurring-order templates (closes the "recurring bookings" open
/// item) — see CustomerOrderService's doc comment for the full design
/// rationale, in particular why "recurring" here means a saved,
/// re-triggerable template rather than an autonomous background
/// scheduler (this codebase has none).
///
/// [Authorize(Roles = "Customer")] only — a Team account's JWT also
/// carries that role, so CustomerOrderService.LoadIndividualAccountAsync
/// does the actual Individual-vs-Team gate at the service layer
/// (rather than duplicating it as a claims check here) so there's a
/// single place that decision is made.
/// </summary>
[ApiController]
[Route("api/v1/storefront/orders")]
[Authorize(Roles = "Customer")]
public class StorefrontOrdersController : ControllerBase
{
    private readonly CustomerOrderService _orderService;

    public StorefrontOrdersController(CustomerOrderService orderService)
    {
        _orderService = orderService;
    }

    private Guid CustomerAccountId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> PlaceOrder(PlaceStorefrontOrderDto dto, CancellationToken ct)
    {
        var result = await _orderService.PlaceOrderAsync(CustomerAccountId, new PlaceStorefrontOrderRequest(
            dto.VenueId, dto.FulfillmentType, dto.Lines, dto.DeliveryAddress), ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok(new { orderId = result.OrderId });
    }

    [HttpGet]
    public async Task<IActionResult> ListMyOrders(CancellationToken ct)
    {
        var orders = await _orderService.ListMyOrdersAsync(CustomerAccountId, ct);
        return Ok(orders);
    }

    [HttpPost("templates")]
    public async Task<IActionResult> CreateTemplate(CreateRecurringTemplateDto dto, CancellationToken ct)
    {
        var (template, error) = await _orderService.CreateTemplateAsync(CustomerAccountId, new CreateRecurringTemplateRequest(
            dto.VenueId, dto.Name, dto.FulfillmentType, dto.Lines, dto.ActiveDays, dto.DeliveryAddress), ct);
        if (template is null) return BadRequest(new { error });
        return Ok(template);
    }

    [HttpGet("templates")]
    public async Task<IActionResult> ListTemplates(CancellationToken ct)
    {
        var templates = await _orderService.ListTemplatesAsync(CustomerAccountId, ct);
        return Ok(templates);
    }

    [HttpPost("templates/{templateId:guid}/place")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> PlaceFromTemplate(Guid templateId, CancellationToken ct)
    {
        var result = await _orderService.PlaceFromTemplateAsync(CustomerAccountId, templateId, ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok(new { orderId = result.OrderId });
    }

    [HttpDelete("templates/{templateId:guid}")]
    public async Task<IActionResult> DeactivateTemplate(Guid templateId, CancellationToken ct)
    {
        var result = await _orderService.DeactivateTemplateAsync(CustomerAccountId, templateId, ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok();
    }
}
