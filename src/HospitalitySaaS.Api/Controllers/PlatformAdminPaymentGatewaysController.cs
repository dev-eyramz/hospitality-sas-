using System.Security.Claims;
using HospitalitySaaS.Application.PlatformAdmin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

public record UpsertPaymentGatewayConfigDto(
    string Provider, string? ServiceLabel, string? ApiBaseUrl, string? ApiUsername, string? ApiPassword,
    string? XAuth, string? WebhookUrl, string? PayoutApiUsername, string? PayoutApiPassword, string? PayoutXAuth,
    string Purpose = "collection");
public record SetPaymentGatewayActiveDto(bool IsActive);
public record SetTenantPaymentRoutingDto(string Mode);

/// <summary>
/// Platform-admin-only: configure which payment gateway (Eganow,
/// Hubtel, or Paystack) a tenant uses, and their credentials for it.
/// Same [Authorize(Policy = "PlatformAdminAccess")] boundary as
/// PlatformAdminTenantsController — see that class's doc comment.
/// Nested under a tenant id (not a flat /platform-admin/payment-gateways
/// collection) because every operation here is inherently
/// tenant-scoped, same as feature flags on PlatformAdminTenantsController.
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/tenants/{tenantId:guid}/payment-gateways")]
[Authorize(Policy = "PlatformAdminAccess")]
public class PlatformAdminPaymentGatewaysController : ControllerBase
{
    private readonly PlatformAdminPaymentGatewayService _service;

    public PlatformAdminPaymentGatewaysController(PlatformAdminPaymentGatewayService service)
    {
        _service = service;
    }

    private Guid CurrentAdminId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("PlatformAdminOnly route reached without a NameIdentifier claim."));

    [HttpGet]
    public async Task<ActionResult<IEnumerable<PaymentGatewayConfigDto>>> List(Guid tenantId, CancellationToken ct)
        => Ok(await _service.ListAsync(tenantId, ct));

    [HttpGet("routing")]
    public async Task<IActionResult> GetRouting(Guid tenantId, CancellationToken ct)
    {
        var routing = await _service.GetRoutingAsync(tenantId, ct);
        return routing is null ? NotFound() : Ok(routing);
    }

    [HttpPut("routing")]
    [Authorize(Policy = "PlatformAdminWrite")]
    public async Task<IActionResult> SetRouting(
        Guid tenantId, [FromBody] SetTenantPaymentRoutingDto dto, CancellationToken ct)
    {
        var result = await _service.SetRoutingAsync(CurrentAdminId, tenantId, dto.Mode, ct);
        return result.Success ? Ok(result.Routing) : BadRequest(new { error = result.Error });
    }

    /// <summary>
    /// Creates or updates the tenant's config for the given provider.
    /// Fields left null in the request keep their previously-saved
    /// value — see service doc comment. Response never echoes back
    /// ApiPassword/XAuth (PaymentGatewayConfigDto only exposes
    /// whether they're set), so re-fetching after a save is not how a
    /// platform admin would confirm what value they just entered —
    /// they should trust the 200 response.
    /// </summary>
    [HttpPut]
    public async Task<IActionResult> Upsert(Guid tenantId, [FromBody] UpsertPaymentGatewayConfigDto dto, CancellationToken ct)
    {
        var result = await _service.UpsertAsync(CurrentAdminId, tenantId,
            new UpsertPaymentGatewayConfigRequest(dto.Provider, dto.ServiceLabel, dto.ApiBaseUrl, dto.ApiUsername,
                dto.ApiPassword, dto.XAuth, dto.WebhookUrl, dto.PayoutApiUsername, dto.PayoutApiPassword,
                dto.PayoutXAuth, dto.Purpose), ct);

        if (!result.Success)
            return BadRequest(new { error = result.Error });

        return Ok(result.Config);
    }

    [HttpPost("{configId:guid}/active")]
    public async Task<IActionResult> SetActive(Guid tenantId, Guid configId, [FromBody] SetPaymentGatewayActiveDto dto, CancellationToken ct)
    {
        var updated = await _service.SetActiveAsync(CurrentAdminId, tenantId, configId, dto.IsActive, ct);
        return updated ? Ok() : NotFound();
    }

    [HttpPost("{configId:guid}/third-party-active")]
    public async Task<IActionResult> SetThirdPartyPaymentActive(
        Guid tenantId, Guid configId, [FromBody] SetPaymentGatewayActiveDto dto, CancellationToken ct)
    {
        var updated = await _service.SetThirdPartyPaymentActiveAsync(CurrentAdminId, tenantId, configId, dto.IsActive, ct);
        return updated ? Ok() : NotFound();
    }

    [HttpDelete("{configId:guid}")]
    public async Task<IActionResult> Delete(Guid tenantId, Guid configId, CancellationToken ct)
    {
        var deleted = await _service.DeleteAsync(CurrentAdminId, tenantId, configId, ct);
        return deleted ? Ok() : NotFound();
    }
}
