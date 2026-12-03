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

public sealed record TenantControllerActionAuthorizationResource(
    HttpContext HttpContext,
    string Controller,
    string Action,
    string Method);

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
            context.Fail();
            return;
        }

        var httpContext = GetHttpContext(context.Resource);
        var controllerAction = GetControllerAction(context.Resource, httpContext);
        if (context.User.HasClaim("auth_method", "api_key"))
        {
            if (claimedRole == UserRole.Owner)
            {
                context.Fail();
                return;
            }
            var apiKeyJobRoles = claimedRole switch
            {
                UserRole.Staff => new[] { TenantJobRole.GeneralStaff.ToString() },
                UserRole.Manager => ["Manager"],
                _ => []
            };
            var overrides = await LoadOverridesAsync(_db.CurrentTenantId, apiKeyJobRoles, controllerAction, GetCancellationToken(context));
            CompleteAuthorization(context, permissionRequirements, roleRequirements, claimedRole, apiKeyJobRoles,
                controllerAction, overrides);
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

        var jobRoles = user.JobRoleAssignments.Select(assignment => assignment.JobRole).ToList();
        if (user.Role == UserRole.Manager)
            jobRoles.Add("Manager");
        var permissionOverrides = await LoadOverridesAsync(user.TenantId, jobRoles, controllerAction, GetCancellationToken(context));
        CompleteAuthorization(context, permissionRequirements, roleRequirements, user.Role, jobRoles,
            controllerAction, permissionOverrides);
    }

    private async Task<IReadOnlyDictionary<string, bool>> LoadOverridesAsync(
        Guid tenantId,
        IReadOnlyCollection<string> roleKeys,
        (string Controller, string Action, string Method) controllerAction,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty || roleKeys.Count == 0 || string.IsNullOrEmpty(controllerAction.Controller))
            return new Dictionary<string, bool>(StringComparer.Ordinal);

        return await _db.TenantJobRolePermissions.AsNoTracking()
            .Where(permission =>
                permission.TenantId == tenantId &&
                roleKeys.Contains(permission.RoleKey) &&
                permission.Controller == controllerAction.Controller &&
                permission.Action == controllerAction.Action &&
                permission.HttpMethod == controllerAction.Method)
            .ToDictionaryAsync(permission => permission.RoleKey, permission => permission.Allowed, ct);
    }

    private static void CompleteAuthorization(
        AuthorizationHandlerContext context,
        IReadOnlyCollection<TenantJobRolePermissionRequirement> permissionRequirements,
        IReadOnlyCollection<RolesAuthorizationRequirement> roleRequirements,
        UserRole userRole,
        IReadOnlyCollection<string> jobRoles,
        (string Controller, string Action, string Method) controllerAction,
        IReadOnlyDictionary<string, bool> permissionOverrides)
    {
        var isOwner = userRole == UserRole.Owner;
        var hasExplicitDeny = !isOwner && permissionOverrides.Values.Any(allowed => !allowed);
        var managerPermission = permissionOverrides.TryGetValue("Manager", out var managerOverride)
            ? managerOverride
            : TenantJobRolePermissions.IsManagerAllowed(controllerAction.Controller, controllerAction.Action, controllerAction.Method);
        var allowedByManagerRole = userRole == UserRole.Manager && managerPermission;
        var allowedByJobRole = !isOwner && jobRoles.Any(roleKey =>
        {
            if (string.Equals(roleKey, "Manager", StringComparison.Ordinal))
                return false;
            if (permissionOverrides.TryGetValue(roleKey, out var allowed))
                return allowed;
            return Enum.TryParse<TenantJobRole>(roleKey, ignoreCase: false, out var jobRole)
                && Enum.IsDefined(jobRole)
                && TenantJobRolePermissions.IsAllowed(jobRole, controllerAction.Controller, controllerAction.Action, controllerAction.Method);
        });
        var canViewOwnPermissionSummary = string.Equals(controllerAction.Controller, "TenantJobRolePermissions", StringComparison.Ordinal)
            && string.Equals(controllerAction.Action, "MyPermissions", StringComparison.Ordinal)
            && string.Equals(controllerAction.Method, "GET", StringComparison.Ordinal);
        var hasPermission = isOwner || (!hasExplicitDeny && (allowedByManagerRole || allowedByJobRole || canViewOwnPermissionSummary));
        foreach (var requirement in permissionRequirements)
        {
            if (hasPermission)
                context.Succeed(requirement);
            else
                context.Fail();
        }

        foreach (var requirement in roleRequirements)
        {
            if (!hasExplicitDeny
                && ((isOwner && requirement.AllowedRoles.Contains(nameof(UserRole.Owner), StringComparer.Ordinal))
                || (allowedByManagerRole && requirement.AllowedRoles.Contains(nameof(UserRole.Manager), StringComparer.Ordinal))
                || (allowedByJobRole && TenantJobRolePermissions.CanJobRoleSatisfyRoleRequirement(
                    requirement.AllowedRoles.ToArray(), hasExplicitDeny))))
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
        TenantControllerActionAuthorizationResource actionResource => actionResource.HttpContext,
        _ => null
    };

    private static (string Controller, string Action, string Method) GetControllerAction(
        object? resource,
        HttpContext? httpContext)
    {
        if (resource is TenantControllerActionAuthorizationResource actionResource)
            return (actionResource.Controller, actionResource.Action, actionResource.Method);

        var endpoint = httpContext?.GetEndpoint();
        var descriptor = endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>();
        return descriptor is null
            ? (string.Empty, string.Empty, string.Empty)
            : (descriptor.ControllerName, descriptor.ActionName, httpContext!.Request.Method.ToUpperInvariant());
    }
}

