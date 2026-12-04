namespace HospitalitySaaS.Api.Authorization;

public static class PlatformAdminSessionDefaults
{
    public const string AuthenticationScheme = "PlatformAdminSession";
    public const string SessionCookieName = "platform_admin_session";
    public const string CsrfCookieName = "platform_admin_csrf";
    public const string CsrfHeaderName = "X-PlatformAdmin-CSRF";
    public const string SessionExpiresAtClaim = "platform_admin_session_expires_at";
    public const string SessionCookiePath = "/api/v1/platform-admin";
    public const string CsrfCookiePath = "/";
}
