namespace HospitalitySaaS.Infrastructure.Storage;

public record FileStorageResult(bool Success, string? Error, string? StoragePath, string? Url);

public interface IFileStorage
{
    /// <summary>
    /// storageKey is a caller-chosen relative path/name (e.g.
    /// "staff-photos/{guid}.jpg") — implementations are free to
    /// prefix/namespace it further (e.g. an S3 bucket path) but must
    /// not silently rename it, since FileUploadService derives the
    /// public Url from what comes back here.
    /// </summary>
    Task<FileStorageResult> SaveAsync(string storageKey, string contentType, Stream content, CancellationToken ct);

    Task<bool> DeleteAsync(string storagePath, CancellationToken ct);
}
