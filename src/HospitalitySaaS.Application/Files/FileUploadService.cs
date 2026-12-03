using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Storage;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Application.Files;

public record UploadFileResult(bool Success, string? Error, Guid? FileId, string? Url, bool QuotaExceeded = false);

/// <summary>
/// Validation lives here (not the controller) so both the generic
/// POST /files endpoint and any future direct caller (e.g. a batch
/// import) get the same limits without duplicating them.
/// </summary>
public class FileUploadService
{
    private const long MaxSizeBytes = 10 * 1024 * 1024; // 10 MB — generous for a photo, well short of "someone uploads a video"
    private static readonly IReadOnlyDictionary<string, string> AllowedFileTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["image/jpeg"] = ".jpg",
        ["image/png"] = ".png",
        ["image/webp"] = ".webp",
        ["image/gif"] = ".gif",
        ["application/pdf"] = ".pdf"
    };

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IFileStorage _storage;
    private readonly TenantStorageQuotaService _quota;
    private readonly ILogger<FileUploadService> _logger;

    public FileUploadService(
        AppDbContext db,
        ITenantContext tenantContext,
        IFileStorage storage,
        TenantStorageQuotaService quota,
        ILogger<FileUploadService> logger)
    {
        _db = db;
        _tenantContext = tenantContext;
        _storage = storage;
        _quota = quota;
        _logger = logger;
    }

    public async Task<UploadFileResult> UploadAsync(
        Guid? uploadedBy, string fileName, string contentType, long sizeBytes, Stream content, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new UploadFileResult(false, "No tenant resolved for this request.", null, null);

        if (sizeBytes > MaxSizeBytes)
            return new UploadFileResult(false, $"File exceeds the {MaxSizeBytes / 1024 / 1024} MB limit.", null, null);

        if (sizeBytes <= 0)
            return new UploadFileResult(false, "The uploaded file is empty.", null, null);

        if (string.IsNullOrWhiteSpace(contentType) || !AllowedFileTypes.TryGetValue(contentType, out var extension))
            return new UploadFileResult(false, $"Content type '{contentType}' is not allowed.", null, null);

        using var bufferedContent = new MemoryStream((int)sizeBytes);
        var chunk = new byte[81920];
        long bytesRead = 0;
        while (true)
        {
            var read = await content.ReadAsync(chunk, ct);
            if (read == 0)
                break;

            bytesRead += read;
            if (bytesRead > MaxSizeBytes || bytesRead > sizeBytes)
                return new UploadFileResult(false, "The uploaded file exceeds its declared size.", null, null);

            await bufferedContent.WriteAsync(chunk.AsMemory(0, read), ct);
        }

        if (bytesRead != sizeBytes)
            return new UploadFileResult(false, "The uploaded file size does not match its declared size.", null, null);

        if (!FileContentSignatureValidator.Matches(contentType, bufferedContent.GetBuffer().AsSpan(0, (int)bytesRead)))
            return new UploadFileResult(false, "The file content does not match its declared type.", null, null);

        var tenantId = _tenantContext.TenantId.Value;
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _quota.AcquireTenantWriteLockAsync(tenantId, ct);
        if (!await _quota.CanStoreAsync(tenantId, sizeBytes, ct))
            return new UploadFileResult(false, "The tenant's storage quota has been reached.", null, null, true);

        var storageKey = $"{tenantId}/{Guid.NewGuid()}{extension}";

        bufferedContent.Position = 0;
        var saveResult = await _storage.SaveAsync(storageKey, contentType, bufferedContent, ct);
        if (!saveResult.Success)
            return new UploadFileResult(false, saveResult.Error, null, null);

        var upload = new FileUpload
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UploadedBy = uploadedBy,
            FileName = Path.GetFileName(fileName.Replace('\\', '/')),
            ContentType = contentType,
            SizeBytes = sizeBytes,
            StoragePath = saveResult.StoragePath!,
            Url = saveResult.Url!,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Set<FileUpload>().Add(upload);
        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception saveException)
        {
            try
            {
                if (!await _storage.DeleteAsync(saveResult.StoragePath!, CancellationToken.None))
                    _logger.LogError("Could not remove uploaded file {StoragePath} after its database write failed.", saveResult.StoragePath);
            }
            catch (Exception cleanupException)
            {
                _logger.LogError(cleanupException, "Could not remove uploaded file {StoragePath} after its database write failed.", saveResult.StoragePath);
            }

            _logger.LogError(saveException, "Could not register uploaded file {StoragePath} in the database.", saveResult.StoragePath);
            throw;
        }

        return new UploadFileResult(true, null, upload.Id, upload.Url);
    }

    public Task<TenantStorageUsage> GetUsageAsync(CancellationToken ct)
    {
        if (_tenantContext.TenantId is not Guid tenantId)
            throw new InvalidOperationException("No tenant resolved for this request.");

        return _quota.GetUsageAsync(tenantId, ct);
    }
}
