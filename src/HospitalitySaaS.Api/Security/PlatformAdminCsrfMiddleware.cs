using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Api.Authorization;

namespace HospitalitySaaS.Api.Security;

public sealed class PlatformAdminCsrfMiddleware
{
    private static readonly HashSet<string> SafeMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        HttpMethods.Get,
        HttpMethods.Head,
        HttpMethods.Options
    };

    private readonly RequestDelegate _next;

    public PlatformAdminCsrfMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api/v1/platform-admin")
            || SafeMethods.Contains(context.Request.Method))
        {
            await _next(context);
            return;
        }

        var hasCookie = context.Request.Cookies.TryGetValue(
            PlatformAdminSessionDefaults.CsrfCookieName,
            out var cookieToken);
        var hasHeader = context.Request.Headers.TryGetValue(
            PlatformAdminSessionDefaults.CsrfHeaderName,
            out var headerToken);

        if (!hasCookie || !hasHeader || string.IsNullOrEmpty(cookieToken)
            || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(cookieToken),
                Encoding.UTF8.GetBytes(headerToken.ToString())))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new { error = "A valid platform-admin CSRF token is required." },
                context.RequestAborted);
            return;
        }

        await _next(context);
    }
}
