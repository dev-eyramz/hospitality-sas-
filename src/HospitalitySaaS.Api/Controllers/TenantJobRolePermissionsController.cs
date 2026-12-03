using System.Security.Claims;
using HospitalitySaaS.Application.Auth;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Api.Controllers;

public sealed record TenantPermissionItemDto(
    string Controller,
    string Action,
    string HttpMethod,
    bool DefaultAllowed,
    bool? OverrideAllowed);

public sealed record TenantJobRoleDto(string RoleKey, string Name, bool IsCustom, bool IsAssignable);
public sealed record CreateTenantJobRoleDto(string Name);
public sealed record UpdateTenantPermissionDto(
    string Controller,
    string Action,
    string HttpMethod,
    bool? Allowed);

[ApiController]
[Route("api/v1/user-access/role-permissions")]
public sealed class TenantJobRolePermissionsController : ControllerBase
{
    private static readonly HashSet<string> SupportedMethods =
        ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    private readonly AppDbContext _db;
    private readonly IActionDescriptorCollectionProvider _actionDescriptors;
    private readonly TenantSessionCommandInterceptor _sessionInterceptor;

    public TenantJobRolePermissionsController(
        AppDbContext db,
        IActionDescriptorCollectionProvider actionDescriptors,
        TenantSessionCommandInterceptor sessionInterceptor)
    {
        _db = db;
        _actionDescriptors = actionDescriptors;
        _sessionInterceptor = sessionInterceptor;
    }

    [HttpGet("roles")]
    public async Task<ActionResult<IReadOnlyList<TenantJobRoleDto>>> ListRoles(CancellationToken ct)
    {
        var builtIns = Enum.GetValues<TenantJobRole>()
            .Select(role => new TenantJobRoleDto(role.ToString(), RoleDisplayName(role), false, true))
            .Append(new TenantJobRoleDto("Manager", "Manager", false, false));
        var customRoles = await _db.TenantCustomJobRoles.AsNoTracking()
            .Where(role => role.TenantId == _db.CurrentTenantId)
            .OrderBy(role => role.Name)
            .Select(role => new TenantJobRoleDto(role.RoleKey, role.Name, true, true))
            .ToListAsync(ct);
        return Ok(builtIns.Concat(customRoles).ToArray());
    }

    [HttpPost("roles")]
    public async Task<ActionResult<TenantJobRoleDto>> CreateRole([FromBody] CreateTenantJobRoleDto dto, CancellationToken ct)
    {
        var name = dto.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80)
            return BadRequest(new { message = "Role name must contain 1 to 80 characters." });

        var tenantId = _db.CurrentTenantId;
        var actorIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (tenantId == Guid.Empty || !Guid.TryParse(actorIdValue, out var actorId))
            return Unauthorized();
        if (Enum.GetNames<TenantJobRole>().Any(builtIn =>
                string.Equals(builtIn, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(RoleDisplayName(Enum.Parse<TenantJobRole>(builtIn)), name, StringComparison.OrdinalIgnoreCase))
            || string.Equals(name, "Manager", StringComparison.OrdinalIgnoreCase)
            || await _db.TenantCustomJobRoles.AnyAsync(role => role.TenantId == tenantId && role.Name.ToLower() == name.ToLower(), ct))
            return Conflict(new { message = "A role with that name already exists." });

        var role = new TenantCustomJobRole
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            RoleKey = $"custom:{Guid.NewGuid():D}",
            Name = name,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedByUserId = actorId
        };
        _db.TenantCustomJobRoles.Add(role);
        await SaveChangesWithTenantSessionAsync(ct);
        return StatusCode(StatusCodes.Status201Created, new TenantJobRoleDto(role.RoleKey, role.Name, true, true));
    }

    [HttpPut("roles/{roleKey}")]
    public async Task<IActionResult> RenameRole(string roleKey, [FromBody] CreateTenantJobRoleDto dto, CancellationToken ct)
    {
        var name = dto.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80)
            return BadRequest(new { message = "Role name must contain 1 to 80 characters." });

        var tenantId = _db.CurrentTenantId;
        var role = await _db.TenantCustomJobRoles
            .FirstOrDefaultAsync(candidate => candidate.TenantId == tenantId && candidate.RoleKey == roleKey, ct);
        if (role is null)
            return NotFound();
        if (Enum.GetNames<TenantJobRole>().Any(builtIn =>
                string.Equals(builtIn, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(RoleDisplayName(Enum.Parse<TenantJobRole>(builtIn)), name, StringComparison.OrdinalIgnoreCase))
            || string.Equals(name, "Manager", StringComparison.OrdinalIgnoreCase)
            || await _db.TenantCustomJobRoles.AnyAsync(candidate =>
                candidate.TenantId == tenantId && candidate.Id != role.Id && candidate.Name.ToLower() == name.ToLower(), ct))
            return Conflict(new { message = "A role with that name already exists." });

        role.Name = name;
        await SaveChangesWithTenantSessionAsync(ct);
        return NoContent();
    }

    [HttpDelete("roles/{roleKey}")]
    public async Task<IActionResult> DeleteRole(string roleKey, CancellationToken ct)
    {
        var role = await _db.TenantCustomJobRoles
            .FirstOrDefaultAsync(candidate => candidate.TenantId == _db.CurrentTenantId && candidate.RoleKey == roleKey, ct);
        if (role is null)
            return NotFound();
        if (await _db.Set<UserAccountJobRole>().AnyAsync(assignment =>
                assignment.TenantId == role.TenantId && assignment.JobRole == roleKey, ct))
            return Conflict(new { message = "Remove this role from all user accounts before deleting it." });

        var permissions = _db.TenantJobRolePermissions
            .Where(permission => permission.TenantId == role.TenantId && permission.RoleKey == roleKey);
        _db.TenantJobRolePermissions.RemoveRange(await permissions.ToListAsync(ct));
        _db.TenantCustomJobRoles.Remove(role);
        await SaveChangesWithTenantSessionAsync(ct);
        return NoContent();
    }

    [HttpGet("{role}")]
    public async Task<ActionResult<IReadOnlyList<TenantPermissionItemDto>>> Get(string role, CancellationToken ct)
    {
        if (!await RoleExistsAsync(role, ct))
            return BadRequest(new { message = "Unknown tenant job role." });

        var catalog = GetPermissionCatalog();
        var overrides = await _db.TenantJobRolePermissions.AsNoTracking()
            .Where(permission => permission.TenantId == _db.CurrentTenantId && permission.RoleKey == role)
            .ToDictionaryAsync(
                permission => PermissionKey(permission.Controller, permission.Action, permission.HttpMethod),
                permission => permission.Allowed,
                ct);

        return Ok(catalog.Select(item =>
        {
            var key = PermissionKey(item.Controller, item.Action, item.HttpMethod);
            overrides.TryGetValue(key, out var allowed);
            var hasOverride = overrides.ContainsKey(key);
            return new TenantPermissionItemDto(
                item.Controller,
                item.Action,
                item.HttpMethod,
                IsDefaultAllowed(role, item.Controller, item.Action, item.HttpMethod),
                hasOverride ? allowed : null);
        }).ToArray());
    }

    [HttpPut("{role}")]
    public async Task<IActionResult> Update(
        string role,
        [FromBody] IReadOnlyCollection<UpdateTenantPermissionDto> updates,
        CancellationToken ct)
    {
        if (!await RoleExistsAsync(role, ct))
            return BadRequest(new { message = "Unknown tenant job role." });
        if (updates is null)
            return BadRequest(new { message = "Permission updates are required." });
        if (User.IsInRole(nameof(UserRole.Manager)) &&
            (!role.StartsWith("custom:", StringComparison.Ordinal)
                || await _db.Set<UserAccountJobRole>().AnyAsync(assignment =>
                    assignment.TenantId == _db.CurrentTenantId && assignment.JobRole == role, ct)))
            return Forbid();
        var catalog = GetPermissionCatalog();
        var catalogKeys = catalog.Select(item => PermissionKey(item.Controller, item.Action, item.HttpMethod))
            .ToHashSet(StringComparer.Ordinal);
        var submittedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var update in updates)
        {
            var method = update.HttpMethod?.Trim().ToUpperInvariant() ?? string.Empty;
            var key = PermissionKey(update.Controller?.Trim() ?? string.Empty, update.Action?.Trim() ?? string.Empty, method);
            if (!SupportedMethods.Contains(method) || !catalogKeys.Contains(key) || !submittedKeys.Add(key))
                return BadRequest(new { message = "An update contains an unknown or duplicate permission." });
        }

        var tenantId = _db.CurrentTenantId;
        var actorIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (tenantId == Guid.Empty || !Guid.TryParse(actorIdValue, out var actorId))
            return Unauthorized();

        var existing = await _db.TenantJobRolePermissions
            .Where(permission => permission.TenantId == tenantId && permission.RoleKey == role)
            .ToListAsync(ct);
        var existingByKey = existing.ToDictionary(
            permission => PermissionKey(permission.Controller, permission.Action, permission.HttpMethod),
            StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;

        foreach (var update in updates)
        {
            var controller = update.Controller.Trim();
            var action = update.Action.Trim();
            var method = update.HttpMethod.Trim().ToUpperInvariant();
            var key = PermissionKey(controller, action, method);
            if (update.Allowed is null)
            {
                if (existingByKey.TryGetValue(key, out var toRemove))
                    _db.TenantJobRolePermissions.Remove(toRemove);
                continue;
            }

            if (existingByKey.TryGetValue(key, out var permission))
            {
                permission.Allowed = update.Allowed.Value;
                permission.UpdatedAt = now;
                permission.UpdatedByUserId = actorId;
            }
            else
            {
                _db.TenantJobRolePermissions.Add(new TenantJobRolePermission
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    RoleKey = role,
                    Controller = controller,
                    Action = action,
                    HttpMethod = method,
                    Allowed = update.Allowed.Value,
                    UpdatedAt = now,
                    UpdatedByUserId = actorId
                });
            }
        }

        await SaveChangesWithTenantSessionAsync(ct);
        return NoContent();
    }

    [HttpGet("/api/v1/user-access/my-permissions")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<TenantPermissionKeyDto>>> MyPermissions(CancellationToken ct)
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdValue, out var userId))
            return Unauthorized();
        var user = await _db.UserAccounts.AsNoTracking()
            .Include(account => account.JobRoleAssignments)
            .FirstOrDefaultAsync(account => account.Id == userId, ct);
        if (user is null || !user.IsActive)
            return Unauthorized();

        var roleKeys = user.JobRoleAssignments.Select(assignment => assignment.JobRole).ToList();
        if (user.Role == UserRole.Manager)
            roleKeys.Add("Manager");
        var catalog = GetPermissionCatalog();
        var overrides = await _db.TenantJobRolePermissions.AsNoTracking()
            .Where(permission => permission.TenantId == user.TenantId
                && roleKeys.Contains(permission.RoleKey))
            .ToListAsync(ct);
        var overrideLookup = overrides.ToDictionary(
            permission => PermissionKey(permission.RoleKey, permission.Controller, permission.Action, permission.HttpMethod),
            permission => permission.Allowed,
            StringComparer.Ordinal);

        var allowed = catalog.Where(item =>
        {
            if (user.Role == UserRole.Owner)
                return true;
            var hasExplicitDeny = roleKeys.Any(roleKey =>
                overrideLookup.TryGetValue(PermissionKey(roleKey, item.Controller, item.Action, item.HttpMethod), out var roleAllowed)
                && !roleAllowed);
            if (hasExplicitDeny)
                return false;
            if (user.Role == UserRole.Manager)
            {
                var managerKey = PermissionKey("Manager", item.Controller, item.Action, item.HttpMethod);
                if (overrideLookup.TryGetValue(managerKey, out var managerAllowed))
                {
                    if (managerAllowed) return true;
                }
                else if (TenantJobRolePermissions.IsManagerAllowed(item.Controller, item.Action, item.HttpMethod))
                {
                    return true;
                }
            }

            return roleKeys.Any(roleKey =>
            {
                var key = PermissionKey(roleKey, item.Controller, item.Action, item.HttpMethod);
                if (overrideLookup.TryGetValue(key, out var roleAllowed))
                    return roleAllowed;
                return Enum.TryParse<TenantJobRole>(roleKey, ignoreCase: false, out var builtIn)
                    && Enum.IsDefined(builtIn)
                    && TenantJobRolePermissions.IsAllowed(builtIn, item.Controller, item.Action, item.HttpMethod);
            });
        }).Select(item => new TenantPermissionKeyDto(item.Controller, item.Action, item.HttpMethod)).ToArray();

        return Ok(allowed);
    }

    private async Task SaveChangesWithTenantSessionAsync(CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _sessionInterceptor.SetLocalSessionVariablesAsync(_db.Database.GetDbConnection(), ct);
        _sessionInterceptor.SkipPrependForNextCommand();
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private IReadOnlyList<(string Controller, string Action, string HttpMethod)> GetPermissionCatalog()
    {
        return _actionDescriptors.ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .Where(action =>
                action.ControllerTypeInfo.Namespace?.StartsWith("HospitalitySaaS.Api.Controllers", StringComparison.Ordinal) == true
                && (action.ControllerName != nameof(TenantJobRolePermissionsController).Replace("Controller", string.Empty, StringComparison.Ordinal)
                    || action.ActionName != nameof(MyPermissions))
                && !action.ControllerName.StartsWith("PlatformAdmin", StringComparison.Ordinal)
                && !action.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            .SelectMany(action =>
            {
                var endpointMethods = action.EndpointMetadata.OfType<HttpMethodMetadata>()
                    .SelectMany(metadata => metadata.HttpMethods);
                var attributeMethods = action.MethodInfo
                    .GetCustomAttributes(typeof(HttpMethodAttribute), inherit: true)
                    .Cast<HttpMethodAttribute>()
                    .SelectMany(attribute => attribute.HttpMethods);
                var constraintMethods = (action.ActionConstraints ?? [])
                    .OfType<HttpMethodActionConstraint>()
                    .SelectMany(constraint => constraint.HttpMethods);
                var methods = endpointMethods.Concat(attributeMethods).Concat(constraintMethods)
                    .Select(method => method.ToUpperInvariant())
                    .Where(SupportedMethods.Contains)
                    .Distinct(StringComparer.Ordinal);
                return methods.Select(method => (
                    Controller: action.ControllerName,
                    Action: action.ActionName,
                    HttpMethod: method));
            })
            .GroupBy(item => PermissionKey(item.Controller, item.Action, item.HttpMethod), StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(item => item.Controller, StringComparer.Ordinal)
            .ThenBy(item => item.Action, StringComparer.Ordinal)
            .ThenBy(item => item.HttpMethod, StringComparer.Ordinal)
            .ToArray();
    }

    private Task<bool> RoleExistsAsync(string roleKey, CancellationToken ct)
    {
        if (string.Equals(roleKey, "Manager", StringComparison.Ordinal))
            return Task.FromResult(true);
        if (Enum.TryParse<TenantJobRole>(roleKey, ignoreCase: false, out var role) && Enum.IsDefined(role))
            return Task.FromResult(true);
        return _db.TenantCustomJobRoles.AnyAsync(role =>
            role.TenantId == _db.CurrentTenantId && role.RoleKey == roleKey, ct);
    }

    private static bool IsDefaultAllowed(string roleKey, string controller, string action, string method) =>
        string.Equals(roleKey, "Manager", StringComparison.Ordinal)
            ? TenantJobRolePermissions.IsManagerAllowed(controller, action, method)
            : Enum.TryParse<TenantJobRole>(roleKey, ignoreCase: false, out var role)
                && Enum.IsDefined(role)
                && TenantJobRolePermissions.IsAllowed(role, controller, action, method);

    private static string RoleDisplayName(TenantJobRole role) => role switch
    {
        TenantJobRole.GeneralStaff => "General staff",
        TenantJobRole.FrontDesk => "Front desk",
        TenantJobRole.Housekeeping => "Housekeeping",
        TenantJobRole.Finance => "Finance",
        TenantJobRole.PayrollHr => "Payroll / HR",
        TenantJobRole.RestaurantOperations => "Restaurant operations",
        TenantJobRole.KitchenManager => "Kitchen manager",
        TenantJobRole.KitchenStaff => "Kitchen staff",
        TenantJobRole.InventoryPurchasing => "Inventory / purchasing",
        TenantJobRole.Server => "Server",
        TenantJobRole.Host => "Host",
        TenantJobRole.Bartender => "Bartender",
        TenantJobRole.Cashier => "Cashier",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown tenant job role.")
    };

    private static string PermissionKey(string controller, string action, string method) =>
        $"{controller}\u001f{action}\u001f{method}";

    private static string PermissionKey(string roleKey, string controller, string action, string method) =>
        $"{roleKey}\u001f{controller}\u001f{action}\u001f{method}";
}

public sealed record TenantPermissionKeyDto(string Controller, string Action, string HttpMethod);
