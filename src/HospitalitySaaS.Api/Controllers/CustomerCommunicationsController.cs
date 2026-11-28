using System.Security.Claims;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Application.Customers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

[ApiController]
[Route("api/v1/customer-communications")]
[Authorize(Roles = "Owner,Manager")]
[RequireModuleEntitlement("crm_loyalty_giftcards")]
public class CustomerCommunicationsController : ControllerBase
{
    private readonly CustomerCommunicationService _service;

    public CustomerCommunicationsController(CustomerCommunicationService service)
    {
        _service = service;
    }

    [HttpGet("recipients")]
    public async Task<IActionResult> ListRecipients(
        [FromQuery] string? search, [FromQuery] string? source, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(source)
            && !source.Equals("all", StringComparison.OrdinalIgnoreCase)
            && !source.Equals("crm", StringComparison.OrdinalIgnoreCase)
            && !source.Equals("storefront", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Source must be all, crm, or storefront." });

        return Ok(await _service.ListRecipientsAsync(search, source, ct));
    }

    [HttpGet("campaigns")]
    public async Task<IActionResult> ListCampaigns(CancellationToken ct) =>
        Ok(await _service.ListCampaignsAsync(ct));

    [HttpPost("campaigns")]
    public async Task<IActionResult> CreateCampaign(
        [FromBody] CustomerCampaignRequest request, CancellationToken ct)
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var actorId = Guid.TryParse(claim, out var parsed) ? parsed : (Guid?)null;
        var result = await _service.QueueCampaignAsync(request, actorId, ct);
        return result.Success
            ? Accepted(new { campaignId = result.CampaignId, queuedDeliveries = result.QueuedDeliveries })
            : BadRequest(new { error = result.Error });
    }
}
