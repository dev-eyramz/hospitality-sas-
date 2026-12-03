using System.Security.Claims;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Application.Storefront;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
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
    private readonly FileUploadService _fileUploadService;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly TenantStorageQuotaService _storageQuota;

    public StorefrontSettingsController(
        StorefrontSettingsService service,
        FileUploadService fileUploadService,
        AppDbContext db,
        ITenantContext tenantContext,
        TenantStorageQuotaService storageQuota)
    {
        _service = service;
        _fileUploadService = fileUploadService;
        _db = db;
        _tenantContext = tenantContext;
        _storageQuota = storageQuota;
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await _service.GetAsync(ct));

    [HttpPut]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Put(StorefrontSettingsDto dto, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(
            _tenantContext.TenantId ?? throw new InvalidOperationException("Tenant not resolved."), ct);
        var r = await _service.UpsertAsync(dto, ct);
        if (!r.Success)
            return BadRequest(new { error = r.Error });
        await transaction.CommitAsync(ct);
        return NoContent();
    }

    [HttpPost("logo")]
    [Authorize(Roles = "Owner,Manager")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadLogo(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Choose a logo image to upload." });
        if (!IsSupportedImage(file))
            return BadRequest(new { error = "Logo must be a JPEG, PNG, WebP, or GIF image." });

        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        Guid? uploadedBy = Guid.TryParse(userIdClaim, out var userId) ? userId : null;
        await using var stream = file.OpenReadStream();
        var result = await _fileUploadService.UploadAsync(
            uploadedBy, file.FileName, file.ContentType, file.Length, stream, ct);
        if (!result.Success || result.Url is null)
            return result.QuotaExceeded
                ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.Error })
                : BadRequest(new { error = result.Error ?? "Logo upload failed." });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(
            _tenantContext.TenantId ?? throw new InvalidOperationException("Tenant not resolved."), ct);
        var current = await _service.GetAsync(ct);
        var save = await _service.UpsertAsync(current with { LogoUrl = result.Url }, ct);
        if (!save.Success)
            return BadRequest(new { error = save.Error });
        await transaction.CommitAsync(ct);

        return Ok(new { logoUrl = result.Url });
    }

    [HttpPost("wallpaper")]
    [Authorize(Roles = "Owner,Manager")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadWallpaper(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Choose a wallpaper image to upload." });
        if (!IsSupportedImage(file))
            return BadRequest(new { error = "Wallpaper must be a JPEG, PNG, WebP, or GIF image." });

        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        Guid? uploadedBy = Guid.TryParse(userIdClaim, out var userId) ? userId : null;
        await using var stream = file.OpenReadStream();
        var result = await _fileUploadService.UploadAsync(
            uploadedBy, file.FileName, file.ContentType, file.Length, stream, ct);
        if (!result.Success || result.Url is null)
            return result.QuotaExceeded
                ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.Error })
                : BadRequest(new { error = result.Error ?? "Wallpaper upload failed." });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(
            _tenantContext.TenantId ?? throw new InvalidOperationException("Tenant not resolved."), ct);
        var current = await _service.GetAsync(ct);
        var save = await _service.UpsertAsync(current with { WallpaperUrl = result.Url }, ct);
        if (!save.Success)
            return BadRequest(new { error = save.Error });
        await transaction.CommitAsync(ct);

        return Ok(new { wallpaperUrl = result.Url });
    }

    [HttpPost("banner")]
    [Authorize(Roles = "Owner,Manager")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadBanner(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Choose a banner image to upload." });
        if (!IsSupportedImage(file))
            return BadRequest(new { error = "Banner image must be a JPEG, PNG, WebP, or GIF image." });

        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        Guid? uploadedBy = Guid.TryParse(userIdClaim, out var userId) ? userId : null;
        await using var stream = file.OpenReadStream();
        var result = await _fileUploadService.UploadAsync(
            uploadedBy, file.FileName, file.ContentType, file.Length, stream, ct);
        if (!result.Success || result.Url is null)
            return result.QuotaExceeded
                ? StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = result.Error })
                : BadRequest(new { error = result.Error ?? "Banner upload failed." });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(
            _tenantContext.TenantId ?? throw new InvalidOperationException("Tenant not resolved."), ct);
        var current = await _service.GetAsync(ct);
        var save = await _service.UpsertAsync(current with { BannerImageUrl = result.Url }, ct);
        if (!save.Success)
            return BadRequest(new { error = save.Error });
        await transaction.CommitAsync(ct);

        return Ok(new { bannerImageUrl = result.Url });
    }

    private static bool IsSupportedImage(IFormFile file) =>
        file.ContentType is "image/jpeg" or "image/png" or "image/webp" or "image/gif";
}
