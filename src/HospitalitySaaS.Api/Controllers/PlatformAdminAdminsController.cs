using System.Security.Claims;
using HospitalitySaaS.Application.PlatformAdmin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

public record CreatePlatformAdminDto(string Email, string Password, string? Role);
public record UpdatePlatformAdminRoleDto(string Role);

/// <summary>
/// Platform-admin identity management. This is intentionally separated
/// from tenant staff/user access control: platform admin roles only
/// govern the platform back office, never tenant-scoped staff RBAC.
/// </summary>
[ApiController]
[Route("api/v1/platform-admin/admins")]
[Authorize(Policy = "PlatformAdminAccess")]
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
    [Authorize(Policy = "PlatformAdminSuperOnly")]
    public async Task<IActionResult> Create([FromBody] CreatePlatformAdminDto dto, CancellationToken ct)
    {
        var result = await _service.CreateAsync(CurrentAdminId, new CreatePlatformAdminRequest(dto.Email, dto.Password, dto.Role), ct);
        return result.Success ? CreatedAtAction(nameof(List), new { id = result.AdminId }) : Conflict(new { error = result.Error });
    }

    [HttpPut("{id:guid}/role")]
    [Authorize(Policy = "PlatformAdminSuperOnly")]
    public async Task<IActionResult> UpdateRole(Guid id, [FromBody] UpdatePlatformAdminRoleDto dto, CancellationToken ct)
    {
        var result = await _service.UpdateRoleAsync(CurrentAdminId, id, new UpdatePlatformAdminRoleRequest(dto.Role), ct);
        if (!result.Success)
            return result.Error == "Platform admin not found." ? NotFound() : Conflict(new { error = result.Error });
        return Ok();
    }

    [HttpPost("{id:guid}/deactivate")]
    [Authorize(Policy = "PlatformAdminSuperOnly")]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        var result = await _service.DeactivateAsync(CurrentAdminId, id, ct);
        if (!result.Success)
            return result.Error == "Platform admin not found." ? NotFound() : Conflict(new { error = result.Error });
        return Ok();
    }
}
