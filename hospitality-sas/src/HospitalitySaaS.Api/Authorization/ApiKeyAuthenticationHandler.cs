using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HospitalitySaaS.Api.Authorization;

public class ApiKeyAuthenticationSchemeOptions : AuthenticationSchemeOptions
{
}

/// <summary>
/// Authenticates a request carrying an "X-Api-Key" header against
/// api_keys (046_api_keys.sql). Produces the SAME claim shape a JWT
/// does (tenant_id, ClaimTypes.NameIdentifier, ClaimTypes.Role) —
/// deliberately, so every downstream check that reads those claims
/// (AuthContextMiddleware's tenant cross-check, every
/// [Authorize(Roles = "...")] attribute, PlatformAdminAuditLogger-style
/// actor attribution) works identically regardless of which scheme
/// authenticated the request. See Program.cs's AddPolicyScheme for how
/// a request gets routed to this handler vs the JWT one.
///
/// NameIdentifier is set to the ApiKey's own Id, not a real user — API
/// keys authenticate a SERVICE, not a person. Endpoints that need a
/// real linked staff member (clock-in/out, anything reading the
/// staff_member_id claim) won't work via an API key, and that's
/// correct: this is for machine-to-machine access to data/reporting/
/// order-management endpoints, not for a piece of software to
/// impersonate clocking a shift.
/// </summary>
public class ApiKeyAuthenticationHandler : AuthenticationHandler<ApiKeyAuthenticationSchemeOptions>
{
    public const string SchemeName = "ApiKey";
    private const string HeaderName = "X-Api-Key";

    private readonly AppDbContext _db;

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<ApiKeyAuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        AppDbContext db)
        : base(options, logger, encoder)
    {
        _db = db;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var headerValue))
            return AuthenticateResult.NoResult();

        var rawKey = headerValue.ToString();
        if (string.IsNullOrWhiteSpace(rawKey))
            return AuthenticateResult.NoResult();

        var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawKey)));

        // IgnoreQueryFilters isn't actually needed — ApiKey doesn't
        // implement IMustHaveTenant, so no filter would apply anyway
        // (see the entity's doc comment) — but AsNoTracking still
        // matters, this runs on every single authenticated request.
        var apiKey = await _db.Set<ApiKey>().AsNoTracking()
            .FirstOrDefaultAsync(k => k.KeyHash == keyHash);

        if (apiKey is null)
            return AuthenticateResult.Fail("Invalid API key.");
        if (!apiKey.IsActive)
            return AuthenticateResult.Fail("API key has been revoked.");
        if (apiKey.ExpiresAt is not null && apiKey.ExpiresAt <= DateTimeOffset.UtcNow)
            return AuthenticateResult.Fail("API key has expired.");

        // Awaited, not fire-and-forget: AppDbContext is scoped and NOT
        // thread-safe — a detached background Task still using the
        // same _db instance while the rest of the pipeline keeps using
        // it too (the controller action this request is headed to)
        // would throw "a second operation was started on this context
        // before a previous operation completed," or worse, silently
        // corrupt state. The extra small UPDATE's latency is the
        // correct tradeoff here, not a shortcut worth the concurrency
        // risk.
        await UpdateLastUsedAsync(apiKey.Id);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, apiKey.Id.ToString()),
            new("tenant_id", apiKey.TenantId.ToString()),
            new(ClaimTypes.Role, apiKey.Role.ToString()),
            new("auth_method", "api_key")
        };

        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, SchemeName);

        return AuthenticateResult.Success(ticket);
    }

    private async Task UpdateLastUsedAsync(Guid apiKeyId)
    {
        try
        {
            await _db.Set<ApiKey>()
                .Where(k => k.Id == apiKeyId)
                .ExecuteUpdateAsync(k => k.SetProperty(x => x.LastUsedAt, DateTimeOffset.UtcNow));
        }
        catch
        {
            // A failure to record last-used-at should never fail the
            // actual authenticated request — it's bookkeeping, not a
            // security-relevant fact. Deliberately swallowed.
        }
    }
}
