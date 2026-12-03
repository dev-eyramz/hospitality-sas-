using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Api.BackgroundServices;

public sealed class DataRetentionCleanupService : BackgroundService
{
    private const int BatchSize = 5_000;
    private const int MaxBatchesPerRule = 20;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    private static readonly (string Table, string Predicate, int RetentionDays)[] Rules =
    [
        ("outbox_events", "processed_at IS NOT NULL AND processed_at < {0}", 30),
        ("outbox_events", "dead_lettered_at IS NOT NULL AND dead_lettered_at < {0}", 90),
        ("webhook_delivery_attempts", "attempted_at < {0}", 90),
        ("push_delivery_attempts", "attempted_at < {0}", 90),
        ("customer_message_deliveries", "created_at < {0}", 90),
        ("in_app_notifications", "created_at < {0}", 180),
        ("refresh_tokens", "expires_at < {0}", 30),
        ("password_reset_tokens", "expires_at < {0}", 30),
        ("email_verification_tokens", "expires_at < {0}", 30),
        ("customer_refresh_tokens", "expires_at < {0}", 30),
        ("customer_auth_tokens", "expires_at < {0}", 30),
        ("platform_admin_refresh_tokens", "expires_at < {0}", 30),
        ("mfa_login_challenges", "expires_at < {0}", 30),
        ("oauth_login_states", "expires_at < {0}", 30),
        ("meal_portal_otp_challenges", "code_expires_at < {0} AND (portal_token_expires_at IS NULL OR portal_token_expires_at < {0})", 30),
        ("entity_admin_otp_challenges", "code_expires_at < {0} AND (session_token_expires_at IS NULL OR session_token_expires_at < {0})", 30),
        ("entity_admin_access_links", "expires_at < {0}", 30),
        ("entity_access_links", "valid_to < {0}", 30)
    ];

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DataRetentionCleanupService> _logger;

    public DataRetentionCleanupService(
        IServiceScopeFactory scopeFactory,
        ILogger<DataRetentionCleanupService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CleanupAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Data-retention cleanup cycle failed.");
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();
        var now = DateTimeOffset.UtcNow;

        foreach (var (table, predicate, retentionDays) in Rules)
        {
            var cutoff = now.AddDays(-retentionDays);
            var deleted = 0;
            for (var batch = 0; batch < MaxBatchesPerRule; batch++)
            {
                var sql = $$"""
                    WITH expired AS (
                        SELECT id FROM {{table}}
                        WHERE {{predicate}}
                        ORDER BY id
                        LIMIT {1}
                        FOR UPDATE SKIP LOCKED
                    )
                    DELETE FROM {{table}} AS target
                    USING expired
                    WHERE target.id = expired.id
                    """;
                var affected = await db.Database.ExecuteSqlRawAsync(sql, [cutoff, BatchSize], ct);
                deleted += affected;
                if (affected < BatchSize) break;
            }

            if (deleted > 0)
                _logger.LogInformation(
                    "Removed {DeletedCount} expired rows from {Table} using a {RetentionDays}-day retention window.",
                    deleted, table, retentionDays);
        }
    }
}
