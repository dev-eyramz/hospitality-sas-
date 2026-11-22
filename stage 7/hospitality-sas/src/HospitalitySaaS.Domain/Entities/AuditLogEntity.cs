using System.Net;

namespace HospitalitySaaS.Domain.Entities;

/// <summary>
/// Read-only mapping onto audit_logs (009_audit_logs.sql /
/// 013_audit_enrichment_and_flag_rollouts.sql / this branch's
/// 032_platform_admin_audit_and_admin_management.sql, which added
/// actor_type). Rows are written by the write_audit_log() Postgres
/// trigger for ordinary tenant-scoped tables, and by
/// PlatformAdminAuditLogger for platform-admin actions (which have no
/// trigger to write for them, since they aren't tenant-table writes) —
/// app_user has no UPDATE/DELETE grant on this table (revoked in
/// 009_audit_logs.sql) and this entity is otherwise only queried, never
/// Added/Updated except by that one logger.
///
/// IMPORTANT: unlike every IMustHaveTenant entity, this table has NO
/// RLS policy and NO EF global query filter — TenantId is nullable
/// (some rows, like tenant creation itself, precede any tenant
/// existing) and there's no CREATE POLICY for it (deliberate: a
/// cross-tenant admin/compliance job may need to read everything). That
/// means AuditLogsController and PlatformAdminTenantService.GetAuditLogAsync
/// MUST filter by tenant explicitly in every query; nothing upstream
/// will catch a missing filter the way it would for every other table
/// in this codebase.
///
/// Every column in the real table is mapped (unlike this file's earlier
/// version, which only mapped what platform-admin's read path used).
/// NewData/OldData were previously (incorrectly) named NewDataJson here
/// — that name doesn't match any real naming-convention translation of
/// the actual column (new_data), it was simply wrong; fixed as part of
/// reconciling this file against AuditLogsController's fuller read
/// path, which needs the rest of these columns too.
/// </summary>
public class AuditLog
{
    public long Id { get; set; }
    public Guid? TenantId { get; set; }
    public string TableName { get; set; } = string.Empty;
    public Guid? RowId { get; set; }
    public string Operation { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }

    /// <summary>'tenant_user' or 'platform_admin' — see migration 031's doc comment.</summary>
    public string ActorType { get; set; } = "tenant_user";

    public IPAddress? ActorIp { get; set; }
    public string? OldData { get; set; }
    public string? NewData { get; set; }
    public Guid? CorrelationId { get; set; }
    public Guid? RequestId { get; set; }
    public string? DeviceInfo { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}
