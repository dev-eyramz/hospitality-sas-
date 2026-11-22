using System.Text.Json;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Observability;

/// <summary>
/// Runs FIRST in the pipeline (see Program.cs) so it can catch an
/// unhandled exception from literally any downstream middleware or
/// controller action — including TenantResolutionMiddleware and
/// AuthContextMiddleware themselves, not just controller code.
///
/// Before this existed, an unhandled exception anywhere in this
/// codebase fell through to ASP.NET Core's default behavior: a bare
/// 500 with no structured logging in Production, or a full stack
/// trace served directly to the caller in Development — neither is
/// what you want from an API that's supposed to be operable.
///
/// Never returns ex.Message or ex.ToString() to the client outside
/// Development — those can leak connection details, table/column
/// names, or other internals a stack trace carries. What IS always
/// returned is the correlation id, so a user hitting a real error can
/// hand it to support and it's directly greppable in the structured
/// logs this exception was just logged with.
/// </summary>
public class GlobalExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionHandlingMiddleware> _logger;
    private readonly IWebHostEnvironment _environment;

    public GlobalExceptionHandlingMiddleware(RequestDelegate next, ILogger<GlobalExceptionHandlingMiddleware> logger, IWebHostEnvironment environment)
    {
        _next = next;
        _logger = logger;
        _environment = environment;
    }

    public async Task InvokeAsync(HttpContext context, IRequestAuditContext auditContext)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            // CorrelationId is available here even though this
            // middleware runs BEFORE CorrelationMiddleware in the
            // pipeline (see Program.cs ordering) — auditContext is a
            // scoped service shared across the whole request, so by
            // the time an exception unwinds back up to this catch
            // block, CorrelationMiddleware has already run further
            // down the chain and populated it, same as any other
            // middleware wrapping a call to _next().
            var correlationId = auditContext.CorrelationId;

            _logger.LogError(ex,
                "Unhandled exception processing {Method} {Path}. CorrelationId={CorrelationId}",
                context.Request.Method, context.Request.Path, correlationId);

            if (context.Response.HasStarted)
            {
                // Response body already partially written — can't
                // change the status code or write a clean error body
                // at this point. Re-throw so the host's own last-resort
                // handling takes over; logging above has already
                // captured what happened.
                throw;
            }

            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/problem+json";

            // One anonymous type shape, conditional VALUE not
            // conditional TYPE — avoids any question about whether a
            // ternary across two differently-shaped anonymous types
            // would unify correctly, which isn't worth leaving as a
            // question mark in code that can't be compiled here.
            string? detail = _environment.IsDevelopment() ? ex.ToString() : null;
            var body = new { title = "An unhandled exception occurred.", correlationId, detail };

            await context.Response.WriteAsync(JsonSerializer.Serialize(body));
        }
    }
}
