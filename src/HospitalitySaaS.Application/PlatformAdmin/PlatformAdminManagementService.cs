using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.PlatformAdmin;

public record PlatformAdminSummaryDto(Guid Id, string Email, string Role, bool IsActive, DateTimeOffset? LastLoginAt, DateTimeOffset CreatedAt);
public record CreatePlatformAdminRequest(string Email, string Password, string? Role = null);
public record CreatePlatformAdminResult(bool Success, string? Error, Guid? AdminId);
public record DeactivateResult(bool Success, string? Error);
public record UpdatePlatformAdminRoleRequest(string Role);
public record UpdatePlatformAdminRoleResult(bool Success, string? Error);

/// <summary>
/// Closes the gap PlatformAdminAuthService.BootstrapAsync deliberately
/// leaves open: bootstrap creates exactly the first platform admin and
/// nothing more. Every account after that goes through here, which
/// requires an already-authenticated platform admin (enforced by
/// [Authorize(Policy = "PlatformAdminOnly")] on the controller, same
/// as ChangeRoleAsync in AuthService requires an already-authenticated
/// Owner) — there is no anonymous path to a second platform-admin
/// account, only to the first.
/// </summary>
public class PlatformAdminManagementService
{
    private readonly AppDbContext _db;
    private readonly PlatformAdminAuditLogger _auditLogger;

    public PlatformAdminManagementService(AppDbContext db, PlatformAdminAuditLogger auditLogger)
    {
        _db = db;
        _auditLogger = auditLogger;
    }

    public async Task<List<PlatformAdminSummaryDto>> ListAsync(CancellationToken ct)
    {
        return await _db.PlatformAdmins.AsNoTracking()
            .OrderBy(a => a.CreatedAt)
            .Select(a => new PlatformAdminSummaryDto(a.Id, a.Email, a.Role, a.IsActive, a.LastLoginAt, a.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<CreatePlatformAdminResult> CreateAsync(Guid actorAdminId, CreatePlatformAdminRequest request, CancellationToken ct)
    {
        var role = string.IsNullOrWhiteSpace(request.Role) ? PlatformAdminRoles.Admin : request.Role.Trim();
        if (!PlatformAdminRoles.IsValid(role))
            return new CreatePlatformAdminResult(false, $"Invalid platform admin role. Allowed: {string.Join(", ", PlatformAdminRoles.All)}.", null);

        var emailTaken = await _db.PlatformAdmins.AsNoTracking().AnyAsync(a => a.Email == request.Email, ct);
        if (emailTaken)
            return new CreatePlatformAdminResult(false, "A platform admin with this email already exists.", null);

        var admin = new HospitalitySaaS.Domain.Entities.PlatformAdmin
        {
            Id = Guid.NewGuid(),
            Email = request.Email,
            Role = role,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        admin.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);

        _db.PlatformAdmins.Add(admin);
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "platform_admins", admin.Id, "INSERT", tenantId: null,
            newData: new { admin.Id, admin.Email, admin.Role }, ct);

        return new CreatePlatformAdminResult(true, null, admin.Id);
    }

    public async Task<UpdatePlatformAdminRoleResult> UpdateRoleAsync(Guid actorAdminId, Guid targetAdminId, UpdatePlatformAdminRoleRequest request, CancellationToken ct)
    {
        var role = request.Role?.Trim();
        if (!PlatformAdminRoles.IsValid(role))
            return new UpdatePlatformAdminRoleResult(false, $"Invalid platform admin role. Allowed: {string.Join(", ", PlatformAdminRoles.All)}.");

        var target = await _db.PlatformAdmins.FirstOrDefaultAsync(a => a.Id == targetAdminId, ct);
        if (target is null)
            return new UpdatePlatformAdminRoleResult(false, "Platform admin not found.");

        if (string.Equals(target.Role, role, StringComparison.Ordinal))
            return new UpdatePlatformAdminRoleResult(true, null);

        if (string.Equals(target.Role, PlatformAdminRoles.SuperAdmin, StringComparison.Ordinal) &&
            !string.Equals(role, PlatformAdminRoles.SuperAdmin, StringComparison.Ordinal))
        {
            var activeSuperAdmins = await _db.PlatformAdmins.AsNoTracking()
                .CountAsync(a => a.IsActive && a.Role == PlatformAdminRoles.SuperAdmin, ct);
            if (activeSuperAdmins <= 1)
                return new UpdatePlatformAdminRoleResult(false, "Cannot demote the last active SuperAdmin.");
        }

        var previousRole = target.Role;
        target.Role = role!;
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "platform_admins", target.Id, "UPDATE", tenantId: null,
            newData: new { target.Id, target.Email, PreviousRole = previousRole, Role = target.Role }, ct);

        return new UpdatePlatformAdminRoleResult(true, null);
    }

    /// <summary>
    /// Two guards beyond "does this id exist": can't deactivate
    /// yourself (a lone admin locking themselves out has no recovery
    /// path — see the open gap noted for password reset), and can't
    /// deactivate the last active admin (same reasoning, one step
    /// removed — two admins, one deactivates the other, is fine; the
    /// last one deactivating anyone is not).
    /// </summary>
    public async Task<DeactivateResult> DeactivateAsync(Guid actorAdminId, Guid targetAdminId, CancellationToken ct)
    {
        if (targetAdminId == actorAdminId)
            return new DeactivateResult(false, "You cannot deactivate your own account.");

        var target = await _db.PlatformAdmins.FirstOrDefaultAsync(a => a.Id == targetAdminId, ct);
        if (target is null)
            return new DeactivateResult(false, "Platform admin not found.");

        if (!target.IsActive)
            return new DeactivateResult(true, null); // already inactive — idempotent

        var activeCount = await _db.PlatformAdmins.AsNoTracking().CountAsync(a => a.IsActive, ct);
        if (activeCount <= 1)
            return new DeactivateResult(false, "Cannot deactivate the last active platform admin.");

        if (string.Equals(target.Role, PlatformAdminRoles.SuperAdmin, StringComparison.Ordinal))
        {
            var activeSuperAdmins = await _db.PlatformAdmins.AsNoTracking()
                .CountAsync(a => a.IsActive && a.Role == PlatformAdminRoles.SuperAdmin, ct);
            if (activeSuperAdmins <= 1)
                return new DeactivateResult(false, "Cannot deactivate the last active SuperAdmin.");
        }

        target.IsActive = false;
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(actorAdminId, "platform_admins", target.Id, "UPDATE", tenantId: null,
            newData: new { target.Id, target.Email, target.Role, IsActive = false }, ct);

        return new DeactivateResult(true, null);
    }
}
