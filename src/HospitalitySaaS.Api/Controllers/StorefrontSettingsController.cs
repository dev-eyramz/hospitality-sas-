using HospitalitySaaS.Application.Storefront;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Storefront branding/ordering switches. GET is public (tenant resolved
/// from the Host header, like every /api/v1/storefront route); PUT is for
/// tenant staff with Owner/Manager role.
/// </summary>
[ApiController]
[Route("api/v1/storefront/settings")]
[RequireModuleEntitlement("storefront_online_ordering")]
public class StorefrontSettingsController : ControllerBase
{
    private readonly StorefrontSettingsService _service;
    public StorefrontSettingsController(StorefrontSettingsService service) { _service = service; }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await _service.GetAsync(ct));

    [HttpPut]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Put(StorefrontSettingsDto dto, CancellationToken ct)
    {
        var r = await _service.UpsertAsync(dto, ct);
        return r.Success ? NoContent() : BadRequest(new { error = r.Error });
    }
}
