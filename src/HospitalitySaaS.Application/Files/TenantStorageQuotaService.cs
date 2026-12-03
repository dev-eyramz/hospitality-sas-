using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Files;

public sealed record TenantStorageUsage(long UsedBytes, long QuotaBytes)
{
    public long AvailableBytes => Math.Max(0, QuotaBytes - UsedBytes);
}

public sealed class TenantStorageQuotaService
{
    public const long DefaultQuotaBytes = 5L * 1024 * 1024 * 1024;
    private readonly AppDbContext _db;

    public TenantStorageQuotaService(AppDbContext db)
    {
        _db = db;
    }

    public async Task AcquireTenantWriteLockAsync(Guid tenantId, CancellationToken ct)
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Tenant storage quota checks must run in a database transaction.");

        var idBytes = tenantId.ToByteArray();
        var lockKey1 = BitConverter.ToInt32(idBytes, 0);
        var lockKey2 = BitConverter.ToInt32(idBytes, 4);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({lockKey1}, {lockKey2})", ct);
    }

    public async Task<TenantStorageUsage> GetUsageAsync(Guid tenantId, CancellationToken ct)
    {
        var quotaBytes = await _db.Tenants.AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => (long?)tenant.FileStorageQuotaBytes)
            .FirstOrDefaultAsync(ct) ?? DefaultQuotaBytes;

        var uploadedFilesBytes = await _db.FileUploads.AsNoTracking()
            .Where(file => file.TenantId == tenantId)
            .Select(file => (long?)file.SizeBytes)
            .SumAsync(ct) ?? 0;
        var registrationFilesBytes = await _db.CustomerRegistrationFiles.AsNoTracking()
            .Where(file => file.TenantId == tenantId)
            .Select(file => (long?)file.SizeBytes)
            .SumAsync(ct) ?? 0;

        return new TenantStorageUsage(uploadedFilesBytes + registrationFilesBytes, quotaBytes);
    }

    public async Task<bool> CanStoreAsync(Guid tenantId, long additionalBytes, CancellationToken ct)
    {
        var usage = await GetUsageAsync(tenantId, ct);
        return additionalBytes <= usage.AvailableBytes;
    }
}
