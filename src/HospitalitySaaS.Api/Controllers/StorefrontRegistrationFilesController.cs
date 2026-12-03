using HospitalitySaaS.Application.Storefront;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

/// <summary>
/// KYC/KYB documents for storefront registrations. Upload is anonymous
/// (the registrant has no login yet) but limited to registrations still
/// pending review; list/download are staff-only (Owner, Manager) and
/// served as attachments with nosniff + no-store so a browser never
/// renders or caches an ID scan.
/// </summary>
[ApiController]
[Route("api/v1/storefront")]
[RequireModuleEntitlement("storefront_online_ordering")]
public class StorefrontRegistrationFilesController : ControllerBase
{
    private readonly RegistrationFileService _service;
    public StorefrontRegistrationFilesController(RegistrationFileService service) { _service = service; }

    [HttpPost("register/{customerAccountId:guid}/files")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [RequestSizeLimit(RegistrationFileService.MaxBytes + 64 * 1024)]
    public async Task<IActionResult> Upload(Guid customerAccountId, [FromForm] string documentType, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "No file was uploaded." });
        await using var stream = file.OpenReadStream();
        var r = await _service.UploadAsync(customerAccountId, documentType, file.FileName, stream, ct);
        if (r.Success) return Ok(new { fileId = r.FileId });
        return r.QuotaExceeded
            ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = r.Error })
            : BadRequest(new { error = r.Error });
    }

    [HttpGet("registrations/{customerAccountId:guid}/files")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> List(Guid customerAccountId, CancellationToken ct) =>
        Ok(await _service.ListAsync(customerAccountId, ct));

    [HttpGet("registrations/{customerAccountId:guid}/files/{fileId:guid}")]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Download(Guid customerAccountId, Guid fileId, CancellationToken ct)
    {
        var f = await _service.GetAsync(customerAccountId, fileId, ct);
        if (f is null) return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Cache-Control"] = "no-store";
        Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
        return File(f.Content, f.ContentType, f.FileName); // sets Content-Disposition: attachment
    }
}
