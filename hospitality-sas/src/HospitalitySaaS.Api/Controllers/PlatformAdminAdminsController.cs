using System.Security.Claims;
using HospitalitySaaS.Application.PlatformAdmin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

public record CreatePlatformAdminDto(string Email, string Password);

/// <summary>
/// Closes the gap PlatformAdminAuthController's bootstrap endpoint
/// deliberately leaves open — see PlatformAdminManagementService's
/// class doc comment. Every action here is itself audited (an admin
/// creating or deactivating another admin is exactly the kind of
/// event that needs a paper trail), via the same
/// PlatformAdminAuditLogger every other controller in this back
/// office uses.
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/admins")]
[Authorize(Policy = "PlatformAdminOnly")]
public class PlatformAdminAdminsController : ControllerBase
{
    private readonly PlatformAdminManagementService _service;

    public PlatformAdminAdminsController(PlatformAdminManagementService service)
    {
        _service = service;
    }

    private Guid CurrentAdminId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("PlatformAdminOnly route reached without a NameIdentifier claim."));

    [HttpGet]
    public async Task<ActionResult<IEnumerable<PlatformAdminSummaryDto>>> List(CancellationToken ct)
        => Ok(await _service.ListAsync(ct));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreatePlatformAdminDto dto, CancellationToken ct)
    {
        var result = await _service.CreateAsync(CurrentAdminId, new CreatePlatformAdminRequest(dto.Email, dto.Password), ct);
        return result.Success ? CreatedAtAction(nameof(List), new { id = result.AdminId }) : Conflict(new { error = result.Error });
    }

    [HttpPost("{id:guid}/deactivate")]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        var result = await _service.DeactivateAsync(CurrentAdminId, id, ct);
        if (!result.Success)
            return result.Error == "Platform admin not found." ? NotFound() : Conflict(new { error = result.Error });
        return Ok();
    }
}
