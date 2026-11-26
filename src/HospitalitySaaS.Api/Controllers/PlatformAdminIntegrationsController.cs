using System.Security.Claims;
using System.Text.Json;
using HospitalitySaaS.Application.PlatformAdmin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

public record UpsertIntegrationConfigDto(string IntegrationType, string Provider, JsonElement? ConfigJson);
public record SetIntegrationActiveDto(bool IsActive);

/// <summary>
/// Platform-admin-only: configure which integrations (email, SMS,
/// maps, webhooks, etc.) a tenant uses, and their credentials for
/// each. Same [Authorize(Policy = "PlatformAdminAccess")] boundary as
/// PlatformAdminPaymentGatewaysController. Nested under a tenant id
/// because every operation here is inherently tenant-scoped.
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/tenants/{tenantId:guid}/integrations")]
[Authorize(Policy = "PlatformAdminAccess")]
public class PlatformAdminIntegrationsController : ControllerBase
{
    private readonly PlatformAdminIntegrationService _service;

    public PlatformAdminIntegrationsController(PlatformAdminIntegrationService service)
    {
        _service = service;
    }

    private Guid CurrentAdminId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("PlatformAdminOnly route reached without a NameIdentifier claim."));

    [HttpGet]
    public async Task<ActionResult<IEnumerable<IntegrationConfigDto>>> List(Guid tenantId, CancellationToken ct)
        => Ok(await _service.ListAsync(tenantId, ct));

    [HttpPut]
    public async Task<IActionResult> Upsert(Guid tenantId, [FromBody] UpsertIntegrationConfigDto dto, CancellationToken ct)
    {
        var result = await _service.UpsertAsync(CurrentAdminId, tenantId,
            new UpsertIntegrationConfigRequest(dto.IntegrationType, dto.Provider, dto.ConfigJson), ct);

        if (!result.Success)
            return BadRequest(new { error = result.Error });

        return Ok(result.Config);
    }

    [HttpPost("{configId:guid}/active")]
    public async Task<IActionResult> SetActive(Guid tenantId, Guid configId, [FromBody] SetIntegrationActiveDto dto, CancellationToken ct)
    {
        var updated = await _service.SetActiveAsync(CurrentAdminId, tenantId, configId, dto.IsActive, ct);
        return updated ? Ok() : NotFound();
    }

    [HttpDelete("{configId:guid}")]
    public async Task<IActionResult> Delete(Guid tenantId, Guid configId, CancellationToken ct)
    {
        var deleted = await _service.DeleteAsync(CurrentAdminId, tenantId, configId, ct);
        return deleted ? Ok() : NotFound();
    }
}
