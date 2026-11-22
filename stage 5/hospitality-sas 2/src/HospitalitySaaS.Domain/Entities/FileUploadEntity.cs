namespace HospitalitySaaS.Domain.Entities;

/// <summary>
/// Backs file_uploads (043_file_uploads.sql). StoragePath is opaque —
/// only whatever IFileStorage implementation wrote it interprets it;
/// every other caller uses Url. See that migration's doc comment for
/// why rows are immutable/never cleaned up automatically.
/// </summary>
public class FileUpload : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? UploadedBy { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string StoragePath { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}
