using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Api.BackgroundServices;

public sealed class OrphanedUploadCleanupService : BackgroundService
{
    private const int BatchSize = 100;
    private const int MaxBatchesPerCycle = 20;
    private static readonly TimeSpan GracePeriod = TimeSpan.FromDays(30);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
    private const string CandidateSql = """
        SELECT uploads.*
        FROM file_uploads AS uploads
        WHERE uploads.created_at < {0}
          AND NOT EXISTS (
              SELECT 1 FROM customer_account_documents documents
              WHERE documents.file_upload_id = uploads.id
          )
          AND NOT EXISTS (SELECT 1 FROM staff_members records WHERE records.photo_url = uploads.url)
          AND NOT EXISTS (SELECT 1 FROM menu_items records WHERE records.photo_url = uploads.url)
          AND NOT EXISTS (SELECT 1 FROM dining_tables records WHERE records.photo_url = uploads.url)
          AND NOT EXISTS (SELECT 1 FROM hotel_rooms records WHERE records.photo_url = uploads.url)
          AND NOT EXISTS (SELECT 1 FROM user_accounts records WHERE records.profile_photo_url = uploads.url)
          AND NOT EXISTS (
              SELECT 1 FROM storefront_settings records
              WHERE records.logo_url = uploads.url
                 OR records.wallpaper_url = uploads.url
                 OR records.banner_image_url = uploads.url
          )
        ORDER BY uploads.tenant_id, uploads.created_at, uploads.id
        LIMIT {1}
        FOR UPDATE OF uploads SKIP LOCKED
        """;
    private const string CandidateByIdSql = """
        SELECT uploads.*
        FROM file_uploads AS uploads
        WHERE uploads.id = {0}
          AND uploads.created_at < {1}
          AND NOT EXISTS (
              SELECT 1 FROM customer_account_documents documents
              WHERE documents.file_upload_id = uploads.id
          )
          AND NOT EXISTS (SELECT 1 FROM staff_members records WHERE records.photo_url = uploads.url)
          AND NOT EXISTS (SELECT 1 FROM menu_items records WHERE records.photo_url = uploads.url)
          AND NOT EXISTS (SELECT 1 FROM dining_tables records WHERE records.photo_url = uploads.url)
          AND NOT EXISTS (SELECT 1 FROM hotel_rooms records WHERE records.photo_url = uploads.url)
          AND NOT EXISTS (SELECT 1 FROM user_accounts records WHERE records.profile_photo_url = uploads.url)
          AND NOT EXISTS (
              SELECT 1 FROM storefront_settings records
              WHERE records.logo_url = uploads.url
                 OR records.wallpaper_url = uploads.url
                 OR records.banner_image_url = uploads.url
          )
        FOR UPDATE OF uploads
        """;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IFileStorage _storage;
    private readonly ILogger<OrphanedUploadCleanupService> _logger;

    public OrphanedUploadCleanupService(
        IServiceScopeFactory scopeFactory,
        IFileStorage storage,
        ILogger<OrphanedUploadCleanupService> logger)
    {
        _scopeFactory = scopeFactory;
        _storage = storage;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CleanupBatchAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Orphaned-upload cleanup cycle failed.");
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    private async Task CleanupBatchAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();
        var cutoff = DateTimeOffset.UtcNow - GracePeriod;
        var totalProcessed = 0;
        for (var batchNumber = 0; batchNumber < MaxBatchesPerCycle; batchNumber++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var candidates = await db.FileUploads
                .FromSqlRaw(CandidateSql, cutoff, BatchSize)
                .AsNoTracking()
                .ToListAsync(ct);
            if (candidates.Count == 0)
            {
                await transaction.CommitAsync(ct);
                break;
            }

            foreach (var tenantId in candidates.Select(upload => upload.TenantId).Distinct().Order())
            {
                var idBytes = tenantId.ToByteArray();
                var lockKey1 = BitConverter.ToInt32(idBytes, 0);
                var lockKey2 = BitConverter.ToInt32(idBytes, 4);
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock({lockKey1}, {lockKey2})", ct);
            }

            var processedCount = 0;
            var storageFailure = false;
            foreach (var upload in candidates)
            {
                var stillOrphaned = await db.FileUploads
                    .FromSqlRaw(CandidateByIdSql, upload.Id, cutoff)
                    .AsNoTracking()
                    .ToListAsync(ct);
                if (stillOrphaned.Count == 0)
                    continue;

                if (!await _storage.DeleteAsync(upload.StoragePath, ct))
                {
                    storageFailure = true;
                    _logger.LogWarning(
                        "Could not delete orphaned upload {FileUploadId} at {StoragePath}; leaving its registry row for retry.",
                        upload.Id, upload.StoragePath);
                    continue;
                }

                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM file_uploads WHERE id = {upload.Id}", ct);
                processedCount++;
            }

            await transaction.CommitAsync(ct);
            totalProcessed += processedCount;
            if (candidates.Count < BatchSize || storageFailure)
                break;
        }

        if (totalProcessed > 0)
            _logger.LogInformation("Removed {CandidateCount} orphaned uploads older than 30 days.", totalProcessed);
    }
}
