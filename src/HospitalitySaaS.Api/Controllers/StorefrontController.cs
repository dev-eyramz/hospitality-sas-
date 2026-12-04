using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Application.Storefront;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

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
    bool AcceptedPrivacy,
    bool EmailMarketingOptIn = false,
    bool SmsMarketingOptIn = false);

public record RegisterTeamDto(
    [property: Required, EmailAddress, StringLength(254)] string Email,
    [property: Phone, StringLength(32)] string? Phone,
    [property: Required, StringLength(200, MinimumLength = 1)] string TeamName,
    [property: Required, StringLength(100, MinimumLength = 1)] string AdminName,
    CustomerTeamKind TeamKind,
    Dictionary<string, object>? KybData,
    bool AcceptedTerms,
    bool AcceptedPrivacy,
    bool EmailMarketingOptIn = false,
    bool SmsMarketingOptIn = false);

public record AttachDocumentDto(
    [property: Required] Guid CustomerAccountId,
    [property: Required] Guid FileUploadId,
    [property: Required, StringLength(50)] string DocumentType);

public record CustomerLoginDto(
    [property: Required, EmailAddress, StringLength(254)] string Email,
    [property: Required, StringLength(200, MinimumLength = 1)] string Password);
public record CustomerTeamLoginCodeRequestDto([property: Required, EmailAddress, StringLength(254)] string Email);
public record CustomerTeamLoginCodeVerifyDto(
    [property: Required, EmailAddress, StringLength(254)] string Email,
    [property: Required, RegularExpression(@"^\d{6}$")] string Code);

public record CustomerRefreshDto([property: Required] string RefreshToken);

public record CustomerChangePasswordDto(
    [property: Required] string CurrentPassword,
    // Mirrors the complexity floor used for staff passwords elsewhere
    // in AuthService — a 12-char temp password should not be replaced
    // with something weaker.
    [property: Required, StringLength(200, MinimumLength = 8)] string NewPassword);

public record UpdateCustomerMarketingPreferencesDto(bool EmailMarketingOptIn, bool SmsMarketingOptIn);

public record RejectRegistrationDto([property: Required, StringLength(1000, MinimumLength = 1)] string Reason);

public record StorefrontTenantDto(Guid Id, string Name, string Subdomain, string? VenueTypeDefault);
public record StorefrontVenueDto(Guid Id, string Name, string VenueType, string? OperatingHours);
public record StorefrontMenuItemDto(
    Guid Id, string Name, string? Description, string? Category, decimal Price,
    string? PhotoUrl, Guid VenueId, string CurrencyCode,
    double? AverageRating = null, int RatingCount = 0);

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
[RequireModuleEntitlement("storefront_online_ordering")]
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
    /// resolved TenantId from the host or tenant query; this just returns
    /// the display fields for it. 404 when the lookup key doesn't map to
    /// a tenant, so the frontend can distinguish "you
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
    public async Task<IActionResult> ListMenu(
        [FromQuery] Guid? venueId,
        [FromQuery] string? search,
        [FromQuery] PageRequest page,
        CancellationToken ct)
    {
        var query = _db.MenuItems.AsNoTracking().Where(m => m.IsActive && m.IsAvailable);
        if (venueId is not null) query = query.Where(m => m.VenueId == venueId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(item => EF.Functions.ILike(item.Name, $"%{term}%") ||
                                        (item.Description != null && EF.Functions.ILike(item.Description, $"%{term}%")));
        }
        var tenantCurrency = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == _tenantContext.TenantId)
            .Select(tenant => tenant.CurrencyCode)
            .FirstOrDefaultAsync(ct);
        tenantCurrency = string.IsNullOrWhiteSpace(tenantCurrency)
            ? null
            : tenantCurrency.Trim().ToUpperInvariant();

        var rows = await (
            from item in query
            join venue in _db.Venues.AsNoTracking()
                on item.VenueId equals venue.Id
            join category in _db.MenuCategories.AsNoTracking()
                on item.MenuCategoryId equals (Guid?)category.Id into itemCategories
            from category in itemCategories.DefaultIfEmpty()
            select new
            {
                item.Id,
                item.Name,
                item.Description,
                Category = category != null ? category.Name : item.Category,
                item.Price,
                item.PhotoUrl,
                item.VenueId,
                venue.CurrencyCode
            })
            .OrderBy(item => item.Category)
            .ThenBy(item => item.Name)
            .ToPagedResultAsync(page, ct);

        var ratings = new Dictionary<Guid, (double AverageRating, int RatingCount)>();
        var menuItemIds = rows.Items.Select(item => item.Id).ToArray();
        if (menuItemIds.Length > 0)
        {
            var ratingRows = await (
                from review in _db.StorefrontProductReviews.AsNoTracking()
                join item in query.Where(item => menuItemIds.Contains(item.Id))
                    on review.MenuItemId equals item.Id
                group review by review.MenuItemId into itemReviews
                select new
                {
                    MenuItemId = itemReviews.Key,
                    AverageRating = itemReviews.Average(review => (double)review.Rating),
                    RatingCount = itemReviews.Count()
                })
                .ToListAsync(ct);
            ratings = ratingRows.ToDictionary(
                rating => rating.MenuItemId,
                rating => (rating.AverageRating, rating.RatingCount));
        }

        var items = rows.Items.Select(item =>
        {
            double? averageRating = null;
            var ratingCount = 0;
            if (ratings.TryGetValue(item.Id, out var rating))
            {
                averageRating = rating.AverageRating;
                ratingCount = rating.RatingCount;
            }
            return new StorefrontMenuItemDto(
                item.Id, item.Name, item.Description, item.Category,
                item.Price, item.PhotoUrl, item.VenueId,
                string.IsNullOrWhiteSpace(item.CurrencyCode) ? tenantCurrency ?? string.Empty : item.CurrencyCode.Trim().ToUpperInvariant(),
                averageRating, ratingCount);
        }).ToList();

        var currencyCodes = items.Select(item => item.CurrencyCode).Distinct().ToList();
        if (currencyCodes.Any(string.IsNullOrWhiteSpace))
            return Conflict("A currency must be configured for this storefront.");

        if (currencyCodes.Count > 0)
        {
            var supportedCurrencyCodes = await _db.IsoCurrencies.AsNoTracking()
                .Where(currency => currencyCodes.Contains(currency.Code))
                .Select(currency => currency.Code)
                .ToListAsync(ct);
            if (supportedCurrencyCodes.Count != currencyCodes.Count)
                return Conflict("A supported currency must be configured for this storefront.");
        }

        return Ok(new PagedResult<StorefrontMenuItemDto>(
            items, rows.Page, rows.PageSize, rows.TotalCount));
    }
}

public record SubmitStorefrontProductReviewDto(
    [property: Range(1, 5)] int Rating,
    [property: StringLength(2000)] string? Comment);

[ApiController]
[Route("api/v1/storefront")]
[RequireModuleEntitlement("storefront_online_ordering")]
public sealed class StorefrontProductReviewsController : ControllerBase
{
    private readonly StorefrontProductReviewService _service;

    public StorefrontProductReviewsController(StorefrontProductReviewService service)
    {
        _service = service;
    }

    [HttpGet("menu/{menuItemId:guid}/reviews")]
    [AllowAnonymous]
    public async Task<IActionResult> List(Guid menuItemId, CancellationToken ct)
    {
        var accountId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var customerAccountId = Guid.TryParse(accountId, out var parsedAccountId) ? parsedAccountId : (Guid?)null;
        var reviews = await _service.GetReviewsAsync(menuItemId, customerAccountId, ct);
        return reviews is null ? NotFound() : Ok(reviews);
    }

    [HttpPut("menu/{menuItemId:guid}/reviews")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> Save(
        Guid menuItemId, SubmitStorefrontProductReviewDto dto, CancellationToken ct)
    {
        var accountId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(accountId, out var customerAccountId))
            return Unauthorized();

        var result = await _service.SaveReviewAsync(customerAccountId, menuItemId, dto.Rating, dto.Comment, ct);
        return result.Failure switch
        {
            StorefrontProductReviewFailure.ProductUnavailable => NotFound(),
            StorefrontProductReviewFailure.CustomerUnavailable => Forbid(),
            _ => Ok(result.Reviews)
        };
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
/// the whole point (per product spec). Tenant URLs may use a subdomain
/// or an explicit tenant query on a shared host. So
/// /api/v1/storefront/* is left off the exempt list on purpose and
/// rides tenant resolution on every request.
///
/// [EnableRateLimiting("auth")] on the same set of endpoints
/// AuthController rate-limits (register/login/refresh) — same
/// credential-stuffing/enumeration exposure.
/// </summary>
[ApiController]
[Route("api/v1/storefront/auth")]
[RequireModuleEntitlement("storefront_online_ordering")]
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
            new RegisterIndividualRequest(dto.Email, dto.Phone, dto.FirstName, dto.LastName, dto.KycData, dto.AcceptedTerms, dto.AcceptedPrivacy,
                dto.EmailMarketingOptIn, dto.SmsMarketingOptIn), ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok(new { customerAccountId = result.CustomerAccountId, status = "PendingApproval" });
    }

    [HttpPost("register/team")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> RegisterTeam(RegisterTeamDto dto, CancellationToken ct)
    {
        var result = await _service.RegisterTeamAsync(
            new RegisterTeamRequest(dto.Email, dto.Phone, dto.TeamName, dto.AdminName, dto.TeamKind, dto.KybData, dto.AcceptedTerms, dto.AcceptedPrivacy,
                dto.EmailMarketingOptIn, dto.SmsMarketingOptIn), ct);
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

    [HttpPost("team-login-code")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> RequestTeamLoginCode(CustomerTeamLoginCodeRequestDto dto, CancellationToken ct)
    {
        var result = await _service.RequestTeamMemberLoginCodeAsync(dto.Email, ct);
        if (!result.Success) return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = result.Error });
        return Accepted(new { message = "If the address belongs to a verified team member, a sign-in code has been sent." });
    }

    [HttpPost("team-login-code/verify")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> VerifyTeamLoginCode(CustomerTeamLoginCodeVerifyDto dto, CancellationToken ct)
    {
        var result = await _service.VerifyTeamMemberLoginCodeAsync(
            dto.Email, dto.Code, Request.Headers.UserAgent.ToString(),
            HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        if (!result.Success) return Unauthorized(new { error = result.Error });
        return Ok(new
        {
            token = result.Token,
            expiresAt = result.ExpiresAt,
            refreshToken = result.RefreshToken,
            mustChangePassword = result.MustChangePassword
        });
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

    [HttpGet("me/communication-preferences")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> CommunicationPreferences(CancellationToken ct)
    {
        var accountId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var preferences = await _service.GetMarketingPreferencesAsync(accountId, ct);
        return preferences is null ? NotFound() : Ok(preferences);
    }

    [HttpPut("me/communication-preferences")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> UpdateCommunicationPreferences(
        UpdateCustomerMarketingPreferencesDto dto, CancellationToken ct)
    {
        var accountId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var result = await _service.UpdateMarketingPreferencesAsync(
            accountId, dto.EmailMarketingOptIn, dto.SmsMarketingOptIn, ct);
        return result.Success ? NoContent() : BadRequest(new { error = result.Error });
    }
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
[RequireModuleEntitlement("storefront_online_ordering")]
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

        var results = await query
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
