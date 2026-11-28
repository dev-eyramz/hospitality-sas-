using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HospitalitySaaS.Application.Storefront;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

public record CreateTeamInviteDto(
    [property: StringLength(100)] string? Label,
    [property: EmailAddress, StringLength(254)] string? InvitedEmail,
    [property: Range(1, 30)] int ExpiresInDays = 7,
    [property: Range(1, 500)] int? MaxUses = 25);

public record RedeemTeamInviteDto(
    [property: Required, StringLength(200, MinimumLength = 16)] string Token,
    [property: Required, EmailAddress, StringLength(254)] string Email,
    [property: Phone, StringLength(32)] string? Phone,
    [property: Required, StringLength(100, MinimumLength = 1)] string FirstName,
    [property: Required, StringLength(100, MinimumLength = 1)] string LastName,
    [property: Required, StringLength(200, MinimumLength = 8)] string Password,
    bool AcceptedTerms,
    bool AcceptedPrivacy,
    bool EmailMarketingOptIn = false,
    bool SmsMarketingOptIn = false);

/// <summary>
/// Team administration + member self-registration on the tenant-scoped
/// storefront. Separate file from StorefrontController so it merges into
/// the root project as a pure addition. Tenant comes from the Host
/// header only — TenantResolutionMiddleware treats everything under
/// /api/v1/storefront as host-only (the X-Tenant-ID header is ignored).
/// </summary>
[ApiController]
[Route("api/v1/storefront/team")]
[RequireModuleEntitlement("storefront_online_ordering")]
public class StorefrontTeamController : ControllerBase
{
    private readonly TeamInviteService _service;
    public StorefrontTeamController(TeamInviteService service) { _service = service; }

    private Guid AccountId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost("invites")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> CreateInvite(CreateTeamInviteDto dto, CancellationToken ct)
    {
        var r = await _service.CreateInviteAsync(AccountId,
            new CreateTeamInviteRequest(dto.Label, dto.InvitedEmail, dto.ExpiresInDays, dto.MaxUses), ct);
        return r.Success ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    [HttpGet("invites")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> ListInvites(CancellationToken ct)
    {
        var r = await _service.ListInvitesAsync(AccountId, ct);
        return r.Success ? Ok(r.Value) : StatusCode(403, new { error = r.Error });
    }

    [HttpDelete("invites/{inviteId:guid}")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> RevokeInvite(Guid inviteId, CancellationToken ct)
    {
        var r = await _service.RevokeInviteAsync(AccountId, inviteId, ct);
        return r.Success ? NoContent() : BadRequest(new { error = r.Error });
    }

    [HttpGet("members")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> ListMembers(CancellationToken ct)
    {
        var r = await _service.ListMembersAsync(AccountId, ct);
        return r.Success ? Ok(r.Value) : StatusCode(403, new { error = r.Error });
    }

    /// <summary>Anonymous: a person with an invite link creates their own account.</summary>
    [HttpPost("join")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Join(RedeemTeamInviteDto dto, CancellationToken ct)
    {
        var r = await _service.RedeemAsync(new RedeemTeamInviteRequest(
            dto.Token, dto.Email, dto.Phone, dto.FirstName, dto.LastName, dto.Password,
            dto.AcceptedTerms, dto.AcceptedPrivacy, dto.EmailMarketingOptIn, dto.SmsMarketingOptIn), ct);
        return r.Success ? Ok(new { accountId = r.CustomerAccountId }) : BadRequest(new { error = r.Error });
    }
}
