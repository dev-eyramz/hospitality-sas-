using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using HospitalitySaaS.Application.PlatformAdmin;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace HospitalitySaaS.Api.Authorization;

public sealed class PlatformAdminSessionAuthenticationHandler
    : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly PlatformAdminAuthService _authService;

    public PlatformAdminSessionAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        PlatformAdminAuthService authService)
        : base(options, logger, encoder)
    {
        _authService = authService;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Cookies.TryGetValue(PlatformAdminSessionDefaults.SessionCookieName, out var rawSessionToken))
            return AuthenticateResult.NoResult();

        var session = await _authService.ValidateSessionAsync(rawSessionToken, Context.RequestAborted);
        if (session is null)
            return AuthenticateResult.Fail("Invalid or expired platform-admin session.");

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, session.AdminId.ToString()),
            new Claim(ClaimTypes.Email, session.Email),
            new Claim(ClaimTypes.Role, "PlatformAdmin"),
            new Claim("token_type", "platform_admin"),
            new Claim("platform_admin_role", session.Role),
            new Claim(
                PlatformAdminSessionDefaults.SessionExpiresAtClaim,
                session.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))
        };
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);
        return AuthenticateResult.Success(ticket);
    }
}
