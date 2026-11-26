using HospitalitySaaS.Domain.Entities;
using Microsoft.AspNetCore.Authorization;

namespace HospitalitySaaS.Api.Security;

public sealed class PlatformAdminRoleRequirement : IAuthorizationRequirement
{
    public PlatformAdminRoleRequirement(bool allowReadOnly)
    {
        AllowReadOnly = allowReadOnly;
    }

    public bool AllowReadOnly { get; }
}

public sealed class PlatformAdminRoleAuthorizationHandler : AuthorizationHandler<PlatformAdminRoleRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PlatformAdminRoleRequirement requirement)
    {
        if (!context.User.HasClaim("token_type", "platform_admin"))
            return Task.CompletedTask;

        var role = context.User.FindFirst("platform_admin_role")?.Value;
        // Backwards compatibility for tokens issued before role claims existed.
        if (string.IsNullOrWhiteSpace(role))
            role = PlatformAdminRoles.SuperAdmin;

        role = PlatformAdminRoles.Normalize(role);

        if (string.Equals(role, PlatformAdminRoles.SupportViewer, StringComparison.Ordinal))
        {
            if (requirement.AllowReadOnly && IsReadOnlyRequest(context.Resource))
                context.Succeed(requirement);
            return Task.CompletedTask;
        }

        if (PlatformAdminRoles.IsValid(role))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }

    private static bool IsReadOnlyRequest(object? resource)
    {
        var httpContext = resource switch
        {
            HttpContext hc => hc,
            Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext fc => fc.HttpContext,
            _ => null
        };

        if (httpContext is null)
            return false;

        return HttpMethods.IsGet(httpContext.Request.Method)
            || HttpMethods.IsHead(httpContext.Request.Method)
            || HttpMethods.IsOptions(httpContext.Request.Method);
    }
}
