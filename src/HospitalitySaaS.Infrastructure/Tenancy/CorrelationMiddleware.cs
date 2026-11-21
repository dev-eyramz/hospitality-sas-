using Microsoft.AspNetCore.Http;
using Serilog.Context;

namespace HospitalitySaaS.Infrastructure.Tenancy;

/// <summary>
/// Runs before TenantResolutionMiddleware. Accepts an inbound
/// X-Correlation-ID (so a client or upstream gateway can thread one
/// correlation id across multiple services) or generates one; always
/// generates a fresh per-request request id. Echoes correlation id
/// back on the response so a caller can correlate their own logs.
///
/// Also pushes correlation_id/request_id onto Serilog's ambient
/// LogContext for the duration of this request — every log line
/// written anywhere downstream (controllers, services, other
/// middleware) automatically carries these properties without any of
/// that code needing to know about correlation ids at all. This is
/// what makes it possible to grep one correlation id and see every
/// log line AND the matching audit_logs row (see
/// TenantSessionCommandInterceptor, which sets the same values as
/// Postgres session GUCs) for one request, tying the two observability
/// surfaces together rather than leaving them as separate systems
/// that happen to use similar names.
/// </summary>
public class CorrelationMiddleware
{
    private readonly RequestDelegate _next;
    public const string CorrelationHeaderName = "X-Correlation-ID";

    public CorrelationMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IRequestAuditContext auditContext)
    {
        var correlationId = context.Request.Headers.TryGetValue(CorrelationHeaderName, out var headerVal)
                             && Guid.TryParse(headerVal, out var parsed)
            ? parsed
            : Guid.NewGuid();

        var requestId = Guid.NewGuid();
        var clientIp = context.Connection.RemoteIpAddress?.ToString();
        var deviceInfo = context.Request.Headers.UserAgent.ToString();

        ((RequestAuditContext)auditContext).Set(correlationId, requestId, clientIp,
            string.IsNullOrWhiteSpace(deviceInfo) ? null : deviceInfo);

        context.Response.Headers[CorrelationHeaderName] = correlationId.ToString();

        // Nested using blocks: both properties pop cleanly when this
        // method returns, including on exception — LogContext is
        // AsyncLocal-based, so this correctly scopes to just this
        // request's async call graph, not the whole process.
        using (LogContext.PushProperty("CorrelationId", correlationId))
        using (LogContext.PushProperty("RequestId", requestId))
        {
            await _next(context);
        }
    }
}
