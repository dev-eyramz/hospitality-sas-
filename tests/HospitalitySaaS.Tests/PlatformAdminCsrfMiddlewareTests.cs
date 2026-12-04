using HospitalitySaaS.Api.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class PlatformAdminCsrfMiddlewareTests
{
    [Fact]
    public async Task RejectsPlatformAdminWriteWithoutMatchingCsrfCookieAndHeader()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/platform-admin/subscriptions";
        context.Request.Method = HttpMethods.Post;
        context.Request.Headers.Cookie = "platform_admin_csrf=cookie-token";
        context.Request.Headers["X-PlatformAdmin-CSRF"] = "different-token";
        var nextCalled = false;
        var middleware = new PlatformAdminCsrfMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task AllowsPlatformAdminWriteWithMatchingCsrfCookieAndHeader()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/platform-admin/subscriptions";
        context.Request.Method = HttpMethods.Post;
        context.Request.Headers.Cookie = "platform_admin_csrf=cookie-token";
        context.Request.Headers["X-PlatformAdmin-CSRF"] = "cookie-token";
        var nextCalled = false;
        var middleware = new PlatformAdminCsrfMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
    }
}
