using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;

namespace HospitalitySaaS.Application.PlatformAdmin;

/// <summary>
/// Every tenant-scoped write gets an audit_logs row for free from the
/// write_audit_log() Postgres trigger (009_audit_logs.sql). Platform-
/// admin actions don't: they touch tenants, platform_admins, and
/// tenant_feature_flags, none of which have that trigger attached
/// (they're deliberately not RLS-scoped, and the trigger reads
/// NEW.tenant_id, which two of those three tables don't even have as
/// a column). So this writes the row explicitly from the application
/// layer instead, at the call sites that need it.
///
/// Always sets actor_type='platform_admin' — see migration 031's doc
/// comment for why that column exists and why it matters that this
/// class is the only thing that should ever set it.
/// </summary>
public class PlatformAdminAuditLogger
{
    private readonly AppDbContext _db;

    public PlatformAdminAuditLogger(AppDbContext db)
    {
        _db = db;
    }

    public async Task LogAsync(
        Guid actorAdminId, string tableName, Guid? rowId, string operation,
        Guid? tenantId, object? newData, CancellationToken ct)
    {
        _db.AuditLogs.Add(new AuditLog
        {
            TenantId = tenantId,
            TableName = tableName,
            RowId = rowId,
            Operation = operation,
            ActorUserId = actorAdminId,
            ActorType = "platform_admin",
            NewData = newData is null ? null : JsonSerializer.Serialize(newData),
            OccurredAt = DateTimeOffset.UtcNow
        });

        // Deliberately its own SaveChangesAsync, not batched into the
        // caller's — the audit write should not silently vanish if a
        // later, unrelated change in the same unit of work gets
        // rolled back, and should not block on it either. Mirrors the
        // trigger's behavior: it fires and commits within the same
        // transaction as the row change it's logging, every time, no
        // exceptions.
        await _db.SaveChangesAsync(ct);
    }
}
