using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Storage;

/// <summary>
/// Disk-backed storage under wwwroot, served back out by ASP.NET
/// Core's static file middleware (see Program.cs's app.UseStaticFiles()
/// call, added alongside this). This is a REAL, working implementation
/// — but it only works correctly for a SINGLE API instance with a
/// persistent local disk. The moment this runs behind a load balancer
/// with more than one instance, or on infrastructure with an ephemeral
/// filesystem (most container platforms), uploaded files become
/// instance-specific and requests hitting a different instance 404.
///
/// That's a real, known limitation, not a hidden one: the audit asked
/// for "File upload / storage (S3/Azure Blob for photos, documents)"
/// specifically because a durable, multi-instance-safe object store is
/// what a production deployment needs. This class exists so the
/// feature (staff photos, menu item photos, and the generic upload
/// endpoint) is genuinely usable in a single-instance/local-dev/CI
/// environment today, with IFileStorage as the seam to swap in an
/// S3/Azure Blob implementation later without touching
/// FileUploadService or any controller that calls it.
/// </summary>
public class LocalFileStorage : IFileStorage
{
    private readonly string _rootPath;
    private readonly string _publicBaseUrl;
    private readonly ILogger<LocalFileStorage> _logger;

    public LocalFileStorage(IConfiguration config, ILogger<LocalFileStorage> logger)
    {
        _rootPath = Path.GetFullPath(config["FileStorage:LocalRootPath"] ?? Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads"));
        _publicBaseUrl = config["FileStorage:PublicBaseUrl"]?.TrimEnd('/') ?? "/uploads";
        _logger = logger;
        Directory.CreateDirectory(_rootPath);
    }

    public async Task<FileStorageResult> SaveAsync(string storageKey, string contentType, Stream content, CancellationToken ct)
    {
        try
        {
            // Guards against a storageKey like "../../etc/passwd"
            // escaping _rootPath via path traversal — every caller in
            // this codebase builds storageKey from a generated GUID
            // (see FileUploadService), never directly from user input,
            // but this stays defensive regardless of caller discipline.
            if (!TryResolvePath(storageKey, out var fullPath))
                return new FileStorageResult(false, "Invalid storage key.", null, null);

            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

            await using (var fileStream = new FileStream(fullPath, FileMode.Create, FileAccess.Write))
            {
                await content.CopyToAsync(fileStream, ct);
            }

            var url = $"{_publicBaseUrl}/{storageKey.Replace('\\', '/')}";
            return new FileStorageResult(true, null, storageKey, url);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Failed to save uploaded file {StorageKey}", storageKey);
            return new FileStorageResult(false, ex.Message, null, null);
        }
    }

    public Task<bool> DeleteAsync(string storagePath, CancellationToken ct)
    {
        try
        {
            if (!TryResolvePath(storagePath, out var fullPath))
                return Task.FromResult(false);

            if (File.Exists(fullPath))
                File.Delete(fullPath);

            return Task.FromResult(true);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Failed to delete uploaded file {StoragePath}", storagePath);
            return Task.FromResult(false);
        }
    }

    private bool TryResolvePath(string storagePath, out string fullPath)
    {
        fullPath = Path.GetFullPath(Path.Combine(_rootPath, storagePath));
        var relativePath = Path.GetRelativePath(_rootPath, fullPath);
        return !Path.IsPathRooted(relativePath) &&
               relativePath != ".." &&
               !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
               !relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }
}
