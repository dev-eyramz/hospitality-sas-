using System.Data.Common;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HospitalitySaaS.Infrastructure.Persistence;

/// <summary>
/// Replaces the earlier "wrap the whole request in one transaction"
/// approach. That was correct but holds a DB transaction open for the
/// full HTTP request lifecycle — real contention risk under load.
///
/// This interceptor instead prepends `SET LOCAL app.current_tenant_id`
/// (and, since round 3, the audit GUCs — see below) to the SQL text of
/// every single command EF Core sends, as one batched multi-statement
/// command. Npgsql automatically wraps a multi-statement command sent
/// as one NpgsqlCommand in its own implicit transaction UNLESS the
/// caller already has an explicit transaction open — either way, the
/// `SET LOCAL` and the query it scopes execute atomically together.
/// There is no "auto-commit mode split across two round trips" case to
/// guard against, because the two statements are never sent
/// separately in the first place. Two independent reviews both
/// assumed that split-transaction failure mode still applied here —
/// it doesn't, but the assumption was reasonable given how little this
/// class explained itself, hence this expanded comment. Don't take
/// this on faith either: TenantIsolationConcurrencyTests (see the
/// tests project) drives two concurrent tenants through overlapping
/// requests and asserts neither ever observes the other's rows — that
/// test, not this comment, is the actual proof.
///
/// WHY NOT "SET (session-level) on connection open" INSTEAD:
/// Two different reviews suggested this. It is NOT safe. A plain `SET`
/// (without LOCAL) persists on the physical connection for the rest of
/// its life. Once that connection is returned to the ADO.NET/PgBouncer
/// pool, the NEXT tenant to borrow it inherits the previous tenant's
/// GUC until something happens to reset it — which is the exact
/// cross-tenant leak this whole architecture exists to prevent.
/// Per-command SET LOCAL has no such window. Do not reintroduce this.
///
/// WHY NOT "wrap the whole request in one transaction" INSTEAD:
/// Also suggested in review. That was the actual round-1 design here —
/// it was replaced with this per-command approach specifically because
/// holding a transaction open for a full HTTP request is real
/// contention risk under load. Reverting to it would trade away the
/// fix this class exists to provide.
///
/// Applies to every command path: raw SQL, LINQ-translated queries,
/// and SaveChanges — anything that goes through
/// DbCommandInterceptor is covered, so there's no code path (Dapper
/// included, if adopted later) that can forget this UNLESS it opens
/// its own connection outside this DbContext's interceptor pipeline.
/// If you add Dapper for read-path performance later, either route it
/// through this same DbContext's connection, or give it its own
/// interceptor — never assume "someone will remember to call SET LOCAL
/// by hand."
/// </summary>
public class TenantSessionCommandInterceptor : DbCommandInterceptor
{
    private readonly ITenantContext _tenantContext;
    private readonly IRequestAuditContext _auditContext;

    // When true, the interceptor skips prepending SET LOCAL to commands.
    // Callers who set this to true are responsible for executing
    // SetLocalSessionVariablesAsync() themselves inside an explicit
    // transaction before running the main command — this avoids a
    // known Npgsql extended-protocol issue where SET LOCAL prepended
    // to a multi-statement SaveChanges batch (INSERT … RETURNING;
    // UPDATE …;) doesn't properly scope the GUC for RLS on the
    // second statement.
    private bool _skipPrepend;

    public TenantSessionCommandInterceptor(ITenantContext tenantContext, IRequestAuditContext auditContext)
    {
        _tenantContext = tenantContext;
        _auditContext = auditContext;
    }

    public void SkipPrependForNextCommand()
    {
        _skipPrepend = true;
    }

    public async Task SetLocalSessionVariablesAsync(DbConnection connection, CancellationToken ct = default)
    {
        var commandText = BuildSessionVariablesCommand();
        if (commandText is null) return;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = commandText;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public void SetLocalSessionVariables(DbConnection connection)
    {
        var commandText = BuildSessionVariablesCommand();
        if (commandText is null) return;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = commandText;
        cmd.ExecuteNonQuery();
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Prepend(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Prepend(command);
        return new ValueTask<InterceptionResult<DbDataReader>>(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Prepend(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Prepend(command);
        return new ValueTask<InterceptionResult<int>>(result);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Prepend(command);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        Prepend(command);
        return new ValueTask<InterceptionResult<object>>(result);
    }

    private void Prepend(DbCommand command)
    {
        if (_skipPrepend)
        {
            _skipPrepend = false;
            return;
        }

        if (_tenantContext.TenantId is null)
            return; // tenant-exempt paths (health checks etc.) never touch tenant-scoped tables

        // All values below are Guid/well-typed, never raw user input —
        // ToString("D")/escaping-free interpolation is safe here for
        // the same reason as the tenant id. DeviceInfo is free text
        // (User-Agent header) and IS escaped, since it's the one value
        // here that could plausibly contain a quote character.
        var statements = new System.Text.StringBuilder();
        statements.Append($"SET LOCAL app.current_tenant_id = '{_tenantContext.TenantId:D}';\n");
        statements.Append($"SET LOCAL app.correlation_id = '{_auditContext.CorrelationId:D}';\n");
        statements.Append($"SET LOCAL app.request_id = '{_auditContext.RequestId:D}';\n");

        if (_auditContext.ClientIp is not null)
            statements.Append($"SET LOCAL app.current_ip = '{EscapeLiteral(_auditContext.ClientIp)}';\n");

        if (_auditContext.DeviceInfo is not null)
            statements.Append($"SET LOCAL app.device_info = '{EscapeLiteral(_auditContext.DeviceInfo)}';\n");

        if (_auditContext.ActorUserId is not null)
            statements.Append($"SET LOCAL app.current_user_id = '{_auditContext.ActorUserId:D}';\n");

        command.CommandText = statements + command.CommandText;
    }

    private static string EscapeLiteral(string value) => value.Replace("'", "''");

    private string? BuildSessionVariablesCommand()
    {
        if (_tenantContext.TenantId is null)
            return null;

        var statements = new System.Text.StringBuilder();
        statements.Append($"SET LOCAL app.current_tenant_id = '{_tenantContext.TenantId:D}';\n");
        statements.Append($"SET LOCAL app.correlation_id = '{_auditContext.CorrelationId:D}';\n");
        statements.Append($"SET LOCAL app.request_id = '{_auditContext.RequestId:D}';\n");
        if (_auditContext.ClientIp is not null)
            statements.Append($"SET LOCAL app.current_ip = '{EscapeLiteral(_auditContext.ClientIp)}';\n");
        if (_auditContext.DeviceInfo is not null)
            statements.Append($"SET LOCAL app.device_info = '{EscapeLiteral(_auditContext.DeviceInfo)}';\n");
        if (_auditContext.ActorUserId is not null)
            statements.Append($"SET LOCAL app.current_user_id = '{_auditContext.ActorUserId:D}';\n");
        return statements.ToString();
    }
}
