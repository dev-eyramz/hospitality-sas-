using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serilog.Context;

namespace HospitalitySaaS.Infrastructure.Tenancy;

/// <summary>
/// Runs AFTER UseAuthentication(), so HttpContext.User is populated
/// from a validated JWT (or is unauthenticated, for the
/// [AllowAnonymous] endpoints — login, health).
///
/// Does two things, both closing gaps flagged in earlier rounds:
///
/// 1. TENANT CROSS-CHECK (the safeguard TenantResolutionMiddleware's
///    doc comment called for back when auth didn't exist yet): a JWT
///    is issued for exactly one tenant. Without this check, a token
///    issued for tenant A's subdomain could be replayed against tenant
///    B's subdomain, and — because ITenantContext.TenantId comes from
///    the SUBDOMAIN, not the token — every RLS-scoped query would run
///    correctly scoped to tenant B while the request "authenticates"
///    as a tenant A user. The token's tenant_id claim and the
///    subdomain-resolved tenant must match, or the request is
///    rejected. This is not optional and not a nice-to-have — it's the
///    one check standing between "tokens are tenant-scoped" being true
///    in practice versus just true in the JWT payload. A mismatch here
///    is logged at Warning — it's either a bug in a client, or an
///    actual token-replay attempt, and either way it's worth being
///    able to find in the logs rather than only visible as a 403 the
///    caller silently absorbed.
///
/// 2. ACTOR ATTRIBUTION: populates IRequestAuditContext.ActorUserId
///    from the token's user id claim, so TenantSessionCommandInterceptor
///    can set app.current_user_id and write_audit_log() can finally
///    record who did what — the gap flagged as open since round 3.
///    Also pushed onto the Serilog LogContext (see
///    CorrelationMiddleware's doc comment) so structured logs carry it
///    too, not just the DB audit trail.
/// </summary>
public class AuthContextMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<AuthContextMiddleware> _logger;

    public AuthContextMiddleware(RequestDelegate next, ILogger<AuthContextMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, ITenantContext tenantContext, IRequestAuditContext auditContext)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            await _next(context);
            return;
        }

        if (context.User.Identity?.IsAuthenticated == true)
        {
            if (context.User.FindFirst("entity_type")?.Value == "DeliveryRider")
            {
                if (tenantContext.TenantId is null
                    && context.Request.Path.StartsWithSegments("/api/v1/riders")
                    && context.User.IsInRole("DeliveryRider"))
                {
                    await _next(context);
                    return;
                }

                _logger.LogWarning("Rejected delivery-rider token outside the rider portal");
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync("Delivery-rider tokens are only valid for rider portal endpoints.");
                return;
            }

            // Platform-admin tokens (see PlatformAdminAuthService) carry
            // "token_type"="platform_admin" instead of a tenant_id claim
            // — there's no tenant to cross-check against. Safe to skip
            // the block below ONLY because TenantResolutionMiddleware
            // already ran first and left tenantContext.TenantId null for
            // this path (platform-admin routes are tenant-exempt — see
            // IsTenantExemptPath). If a platform-admin token is ever
            // replayed against an ordinary tenant subdomain instead,
            // tenantContext.TenantId will be non-null there, this
            // carve-out won't apply, and the request falls through to
            // the normal check below — which then rejects it for
            // missing a tenant_id claim, same as any other token that
            // doesn't have one. So a platform-admin token can bypass
            // the tenant check only on the routes that have no tenant
            // to check against in the first place.
            if (context.User.FindFirst("token_type")?.Value == "platform_admin" && tenantContext.TenantId is null)
            {
                var adminIdClaim = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                if (adminIdClaim is not null && Guid.TryParse(adminIdClaim, out var adminId))
                {
                    using (LogContext.PushProperty("PlatformAdminId", adminId))
                    {
                        await _next(context);
                        return;
                    }
                }

                await _next(context);
                return;
            }

            var tenantClaim = context.User.FindFirst("tenant_id")?.Value;
            if (tenantClaim is null || !Guid.TryParse(tenantClaim, out var tokenTenantId))
            {
                _logger.LogWarning("Rejected authenticated request with missing/invalid tenant_id claim");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("Token is missing a valid tenant claim.");
                return;
            }

            if (tenantContext.TenantId is null || tokenTenantId != tenantContext.TenantId.Value)
            {
                _logger.LogWarning(
                    "Token/tenant mismatch — token issued for {TokenTenantId} used against resolved tenant {ResolvedTenantId}",
                    tokenTenantId, tenantContext.TenantId);
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync("Token is not valid for this tenant.");
                return;
            }

            var userIdClaim = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim is not null && Guid.TryParse(userIdClaim, out var userId))
            {
                ((RequestAuditContext)auditContext).SetActorUserId(userId);

                using (LogContext.PushProperty("ActorUserId", userId))
                {
                    await _next(context);
                    return;
                }
            }
        }

        await _next(context);
    }
}
