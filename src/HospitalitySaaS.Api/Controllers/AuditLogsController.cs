using HospitalitySaaS.Api.Common;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HospitalitySaaS.Api.Security;

namespace HospitalitySaaS.Api.Controllers;

[ApiController]
[Route("api/v1/audit-logs")]
[Authorize(Roles = "Owner,Manager")]
[RequireModuleEntitlement("audit_compliance_logs")]
public class AuditLogsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public AuditLogsController(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// AuditLog has no RLS and no EF query filter (see its doc
    /// comment) — the explicit TenantId equality below is THE tenant
    /// boundary for this endpoint, not a redundant belt-and-suspenders
    /// check like it would be everywhere else in this codebase. Do not
    /// remove it.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? tableName, [FromQuery] Guid? rowId, [FromQuery] Guid? actorUserId,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] PageRequest page, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return BadRequest("No tenant resolved for this request.");

        var query = _db.AuditLogs.AsNoTracking().Where(a => a.TenantId == _tenantContext.TenantId);

        if (!string.IsNullOrWhiteSpace(tableName))
            query = query.Where(a => a.TableName == tableName);
        if (rowId is not null)
            query = query.Where(a => a.RowId == rowId);
        if (actorUserId is not null)
            query = query.Where(a => a.ActorUserId == actorUserId);
        if (from is not null)
            query = query.Where(a => a.OccurredAt >= from);
        if (to is not null)
            query = query.Where(a => a.OccurredAt < to);

        var result = await query
            .OrderByDescending(a => a.OccurredAt)
            .Select(a => new
            {
                a.Id, a.TableName, a.RowId, a.Operation, a.ActorUserId, a.ActorIp,
                a.OldData, a.NewData, a.CorrelationId, a.RequestId, a.OccurredAt
            })
            .ToPagedResultAsync(page, ct);

        return Ok(new
        {
            Items = result.Items.Select(item => new
            {
                item.Id,
                item.TableName,
                item.RowId,
                item.Operation,
                item.ActorUserId,
                ActorIp = item.ActorIp?.ToString(),
                item.OldData,
                item.NewData,
                item.CorrelationId,
                item.RequestId,
                item.OccurredAt
            }),
            result.Page,
            result.PageSize,
            result.TotalCount,
            result.TotalPages
        });
    }
}
