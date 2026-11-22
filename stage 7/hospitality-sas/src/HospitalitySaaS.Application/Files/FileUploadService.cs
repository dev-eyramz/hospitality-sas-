using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Storage;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Files;

public record UploadFileResult(bool Success, string? Error, Guid? FileId, string? Url);

/// <summary>
/// Validation lives here (not the controller) so both the generic
/// POST /files endpoint and any future direct caller (e.g. a batch
/// import) get the same limits without duplicating them.
/// </summary>
public class FileUploadService
{
    private const long MaxSizeBytes = 10 * 1024 * 1024; // 10 MB — generous for a photo, well short of "someone uploads a video"
    private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/png", "image/webp", "image/gif", "application/pdf"
    };

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IFileStorage _storage;

    public FileUploadService(AppDbContext db, ITenantContext tenantContext, IFileStorage storage)
    {
        _db = db;
        _tenantContext = tenantContext;
        _storage = storage;
    }

    public async Task<UploadFileResult> UploadAsync(
        Guid? uploadedBy, string fileName, string contentType, long sizeBytes, Stream content, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new UploadFileResult(false, "No tenant resolved for this request.", null, null);

        if (sizeBytes > MaxSizeBytes)
            return new UploadFileResult(false, $"File exceeds the {MaxSizeBytes / 1024 / 1024} MB limit.", null, null);

        if (!AllowedContentTypes.Contains(contentType))
            return new UploadFileResult(false, $"Content type '{contentType}' is not allowed.", null, null);

        var tenantId = _tenantContext.TenantId.Value;
        var extension = Path.GetExtension(fileName);
        var storageKey = $"{tenantId}/{Guid.NewGuid()}{extension}";

        var saveResult = await _storage.SaveAsync(storageKey, contentType, content, ct);
        if (!saveResult.Success)
            return new UploadFileResult(false, saveResult.Error, null, null);

        var upload = new FileUpload
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UploadedBy = uploadedBy,
            FileName = fileName,
            ContentType = contentType,
            SizeBytes = sizeBytes,
            StoragePath = saveResult.StoragePath!,
            Url = saveResult.Url!,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<FileUpload>().Add(upload);
        await _db.SaveChangesAsync(ct);

        return new UploadFileResult(true, null, upload.Id, upload.Url);
    }
}
