using System.Security.Claims;
using HospitalitySaaS.Application.Auth;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Authorization;

public sealed class TenantJobRolePermissionRequirement : IAuthorizationRequirement;

public sealed class TenantJobRoleAuthorizationHandler : IAuthorizationHandler
{
    private readonly AppDbContext _db;

    public TenantJobRoleAuthorizationHandler(AppDbContext db)
    {
        _db = db;
    }

    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        var permissionRequirements = context.PendingRequirements
            .OfType<TenantJobRolePermissionRequirement>()
            .ToArray();
        var roleRequirements = context.PendingRequirements
            .OfType<RolesAuthorizationRequirement>()
            .ToArray();
        if (permissionRequirements.Length == 0 && roleRequirements.Length == 0)
            return;

        var tokenRole = context.User.FindFirstValue(ClaimTypes.Role);
        if (!Enum.TryParse<UserRole>(tokenRole, out var claimedRole) || !Enum.IsDefined(claimedRole))
        {
            foreach (var requirement in permissionRequirements)
                context.Succeed(requirement);
            return;
        }

        var httpContext = GetHttpContext(context.Resource);
        var controllerAction = GetControllerAction(httpContext);
        if (context.User.HasClaim("auth_method", "api_key"))
        {
            var apiKeyJobRoles = claimedRole == UserRole.Staff
                ? new[] { TenantJobRole.GeneralStaff }
                : [];
            CompleteAuthorization(context, permissionRequirements, roleRequirements, claimedRole, apiKeyJobRoles,
                controllerAction.Controller, controllerAction.Action, controllerAction.Method);
            return;
        }

        var userIdClaim = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            context.Fail();
            return;
        }

        var user = await _db.UserAccounts.AsNoTracking()
            .Include(account => account.JobRoleAssignments)
            .FirstOrDefaultAsync(account => account.Id == userId, GetCancellationToken(context));

        if (user is null || !user.IsActive || claimedRole != user.Role)
        {
            context.Fail();
            return;
        }

        CompleteAuthorization(context, permissionRequirements, roleRequirements, user.Role,
            user.JobRoleAssignments.Select(assignment => assignment.JobRole).ToArray(),
            controllerAction.Controller, controllerAction.Action, controllerAction.Method);
    }

    private static void CompleteAuthorization(
        AuthorizationHandlerContext context,
        IReadOnlyCollection<TenantJobRolePermissionRequirement> permissionRequirements,
        IReadOnlyCollection<RolesAuthorizationRequirement> roleRequirements,
        UserRole userRole,
        IReadOnlyCollection<TenantJobRole> jobRoles,
        string controller,
        string action,
        string method)
    {
        var isOwner = userRole == UserRole.Owner;
        var allowedByManagerRole = userRole == UserRole.Manager
            && TenantJobRolePermissions.IsManagerAllowed(controller, action, method);
        var allowedByJobRole = !isOwner && jobRoles.Any(role =>
            TenantJobRolePermissions.IsAllowed(role, controller, action, method));
        var hasPermission = isOwner || allowedByManagerRole || allowedByJobRole;
        foreach (var requirement in permissionRequirements)
        {
            if (hasPermission)
                context.Succeed(requirement);
            else
                context.Fail();
        }

        foreach (var requirement in roleRequirements)
        {
            if ((isOwner && requirement.AllowedRoles.Contains(nameof(UserRole.Owner), StringComparer.Ordinal))
                || (allowedByManagerRole && requirement.AllowedRoles.Contains(nameof(UserRole.Manager), StringComparer.Ordinal))
                || (allowedByJobRole && TenantJobRolePermissions.CanJobRoleSatisfyRoleRequirement(
                    requirement.AllowedRoles.ToArray())))
                context.Succeed(requirement);
            else
                context.Fail();
        }
    }

    private static CancellationToken GetCancellationToken(AuthorizationHandlerContext context) =>
        GetHttpContext(context.Resource)?.RequestAborted ?? CancellationToken.None;

    private static HttpContext? GetHttpContext(object? resource) => resource switch
    {
        HttpContext httpContext => httpContext,
        _ => null
    };

    private static (string Controller, string Action, string Method) GetControllerAction(HttpContext? httpContext)
    {
        var endpoint = httpContext?.GetEndpoint();
        var descriptor = endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>();
        return descriptor is null
            ? (string.Empty, string.Empty, string.Empty)
            : (descriptor.ControllerName, descriptor.ActionName, httpContext!.Request.Method);
    }
}

