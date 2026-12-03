using System.Security.Claims;
using HospitalitySaaS.Application.Files;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// Generic upload endpoint — closes the audit's standalone "File
/// upload / storage" gap. The two concrete photo endpoints
/// (StaffMembersController's and MenuItemsController's) call
/// FileUploadService directly rather than round-tripping through this
/// HTTP endpoint internally; this controller exists for callers that
/// just want a URL back with no attached-to-a-record semantics (a
/// staff document, some future attachment type).
/// </summary>
[ApiController]
[Route("api/v1/files")]
[Authorize]
public class FilesController : ControllerBase
{
    private readonly FileUploadService _service;

    public FilesController(FileUploadService service)
    {
        _service = service;
    }

    [HttpPost]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> Upload(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "No file was uploaded." });

        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        Guid? uploadedBy = Guid.TryParse(userIdClaim, out var uid) ? uid : null;

        await using var stream = file.OpenReadStream();
        var result = await _service.UploadAsync(uploadedBy, file.FileName, file.ContentType, file.Length, stream, ct);

        if (!result.Success)
            return result.QuotaExceeded
                ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.Error })
                : BadRequest(new { error = result.Error });

        return Ok(new { fileId = result.FileId, url = result.Url });
    }

    [HttpGet("usage")]
    public async Task<IActionResult> GetUsage(CancellationToken ct)
    {
        var usage = await _service.GetUsageAsync(ct);
        return Ok(new
        {
            usedBytes = usage.UsedBytes,
            quotaBytes = usage.QuotaBytes,
            availableBytes = usage.AvailableBytes
        });
    }
}
