using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Storefront;

public record RegistrationFileInfo(Guid Id, string DocumentType, string FileName, string ContentType, int SizeBytes, DateTimeOffset CreatedAt);
public record RegistrationFileContent(string FileName, string ContentType, byte[] Content);
public record RegistrationFileUploadResult(bool Success, string? Error, Guid? FileId, bool QuotaExceeded = false);

/// <summary>
/// KYC/KYB document intake for the storefront registration flow (062).
///
/// Anonymous callers can upload only while the registration is still
/// PendingApproval, capped in count and size. The file type is decided by
/// the file's own magic bytes (the client's Content-Type and filename
/// extension are ignored) and only JPEG/PNG/WebP/PDF are accepted, so an
/// uploaded HTML/SVG/script file can never be stored or served as such.
/// Reading is staff-only, via StorefrontRegistrationFilesController.
/// </summary>
public class RegistrationFileService
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxFilesPerAccount = 6;

    private static readonly HashSet<string> AllowedDocumentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "GovernmentId", "ProofOfAddress", "BusinessRegistration", "TaxCertificate", "AuthorizedSignatory", "Other"
    };

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly TenantStorageQuotaService _quota;

    public RegistrationFileService(AppDbContext db, ITenantContext tenantContext, TenantStorageQuotaService quota)
    {
        _db = db;
        _tenantContext = tenantContext;
        _quota = quota;
    }

    private Guid TenantId => _tenantContext.TenantId
        ?? throw new InvalidOperationException("No tenant resolved for this request.");

    public async Task<RegistrationFileUploadResult> UploadAsync(
        Guid customerAccountId, string documentType, string? fileName, Stream content, CancellationToken ct)
    {
        if (!AllowedDocumentTypes.Contains(documentType))
            return new(false, "Unknown document type.", null);

        var account = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == customerAccountId && a.TenantId == TenantId, ct);
        if (account is null || account.Status != CustomerAccountStatus.PendingApproval)
            return new(false, "Documents can only be added to a registration that is awaiting review.", null);

        var existing = await _db.CustomerRegistrationFiles.CountAsync(f => f.CustomerAccountId == customerAccountId && f.TenantId == TenantId, ct);
        if (existing >= MaxFilesPerAccount)
            return new(false, $"You can attach at most {MaxFilesPerAccount} documents.", null);

        // Read at most MaxBytes + 1 so an oversized body is rejected without buffering it all.
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(buffer, ct)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (ms.Length > MaxBytes) return new(false, $"File exceeds the {MaxBytes / 1024 / 1024} MB limit.", null);
        }
        if (ms.Length == 0) return new(false, "The file is empty.", null);

        var bytes = ms.ToArray();
        var contentType = Sniff(bytes);
        if (contentType is null)
            return new(false, "Only JPEG, PNG, WebP or PDF files are accepted.", null);

        var now = DateTimeOffset.UtcNow;
        var row = new CustomerRegistrationFile
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CustomerAccountId = customerAccountId,
            DocumentType = AllowedDocumentTypes.First(t => t.Equals(documentType, StringComparison.OrdinalIgnoreCase)),
            FileName = SanitizeFileName(fileName, contentType),
            ContentType = contentType,
            SizeBytes = bytes.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            Content = bytes,
            CreatedAt = now,
        };
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _quota.AcquireTenantWriteLockAsync(TenantId, ct);
        if (!await _quota.CanStoreAsync(TenantId, row.SizeBytes, ct))
            return new(false, "The tenant's storage quota has been reached.", null, true);

        _db.CustomerRegistrationFiles.Add(row);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(true, null, row.Id);
    }

    /// <summary>Metadata only — never loads the bytes.</summary>
    public Task<List<RegistrationFileInfo>> ListAsync(Guid customerAccountId, CancellationToken ct) =>
        _db.CustomerRegistrationFiles
            .Where(f => f.CustomerAccountId == customerAccountId && f.TenantId == TenantId)
            .OrderBy(f => f.CreatedAt)
            .Select(f => new RegistrationFileInfo(f.Id, f.DocumentType, f.FileName, f.ContentType, f.SizeBytes, f.CreatedAt))
            .ToListAsync(ct);

    public Task<RegistrationFileContent?> GetAsync(Guid customerAccountId, Guid fileId, CancellationToken ct) =>
        _db.CustomerRegistrationFiles
            .Where(f => f.Id == fileId && f.CustomerAccountId == customerAccountId && f.TenantId == TenantId)
            .Select(f => new RegistrationFileContent(f.FileName, f.ContentType, f.Content))
            .FirstOrDefaultAsync(ct);

    private static string? Sniff(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 &&
            b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "image/png";
        if (b.Length >= 5 && b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46 && b[4] == 0x2D) return "application/pdf";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' &&
            b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
        return null;
    }

    private static string SanitizeFileName(string? name, string contentType)
    {
        var ext = contentType switch
        {
            "image/jpeg" => ".jpg", "image/png" => ".png", "image/webp" => ".webp", _ => ".pdf"
        };
        var stem = Path.GetFileNameWithoutExtension(name ?? "document");
        var sb = new StringBuilder();
        foreach (var c in stem)
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' or '.') sb.Append(c);
        var clean = sb.ToString().Trim();
        if (clean.Length == 0) clean = "document";
        if (clean.Length > 100) clean = clean[..100];
        return clean + ext; // extension always matches the sniffed type
    }
}
