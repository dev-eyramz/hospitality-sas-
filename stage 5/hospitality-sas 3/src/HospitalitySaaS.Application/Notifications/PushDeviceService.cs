using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Notifications;

public record RegisterDeviceRequest(DevicePlatform Platform, PushProvider Provider, string Token, string? DeviceLabel);
public record PushDeviceDto(Guid Id, DevicePlatform Platform, PushProvider Provider, string? DeviceLabel, bool IsActive, DateTimeOffset LastSeenAt);
public record DeviceOperationResult(bool Success, string? Error, Guid? DeviceId = null);

/// <summary>
/// Registers/deregisters push_device_tokens. Called by the mobile app
/// on install, login, and whenever the OS hands it a fresh FCM/APNs
/// token (both platforms can rotate a token at any time — the app is
/// expected to call RegisterAsync again whenever that callback fires,
/// which is exactly why upsert-by-token below matters: a rotated
/// token from the same device should replace the old row, not
/// accumulate stale duplicates that would otherwise both receive
/// pushes until one hard-fails).
/// </summary>
public class PushDeviceService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public PushDeviceService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<DeviceOperationResult> RegisterAsync(Guid userAccountId, RegisterDeviceRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new DeviceOperationResult(false, "No tenant resolved for this request.");
        if (string.IsNullOrWhiteSpace(request.Token))
            return new DeviceOperationResult(false, "Token is required.");

        var tenantId = _tenantContext.TenantId.Value;

        // Upsert by (tenant, token) — see idx_push_device_tokens_tenant_token
        // in 056_notifications.sql and this class's doc comment for why
        // a re-registration must overwrite rather than duplicate,
        // including re-pointing ownership to a different user if the
        // same physical device logged in as someone else (a shared
        // tablet at a host stand, e.g.).
        var existing = await _db.PushDeviceTokens
            .FirstOrDefaultAsync(t => t.TenantId == tenantId && t.Token == request.Token, ct);

        if (existing is not null)
        {
            existing.UserAccountId = userAccountId;
            existing.Platform = request.Platform;
            existing.Provider = request.Provider;
            existing.DeviceLabel = request.DeviceLabel ?? existing.DeviceLabel;
            existing.IsActive = true;
            existing.LastSeenAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return new DeviceOperationResult(true, null, existing.Id);
        }

        var device = new PushDeviceToken
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserAccountId = userAccountId,
            Platform = request.Platform,
            Provider = request.Provider,
            Token = request.Token,
            DeviceLabel = request.DeviceLabel,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow
        };
        _db.PushDeviceTokens.Add(device);
        await _db.SaveChangesAsync(ct);
        return new DeviceOperationResult(true, null, device.Id);
    }

    /// <summary>Called on logout/uninstall so a signed-out device stops receiving this user's pushes (rather than waiting for a delivery failure to deactivate it).</summary>
    public async Task<DeviceOperationResult> DeregisterAsync(Guid userAccountId, string token, CancellationToken ct)
    {
        var device = await _db.PushDeviceTokens
            .FirstOrDefaultAsync(t => t.UserAccountId == userAccountId && t.Token == token, ct);
        if (device is null)
            return new DeviceOperationResult(false, "Device token not found.");

        device.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return new DeviceOperationResult(true, null, device.Id);
    }

    public async Task<IReadOnlyList<PushDeviceDto>> ListForUserAsync(Guid userAccountId, CancellationToken ct)
    {
        return await _db.PushDeviceTokens.AsNoTracking()
            .Where(t => t.UserAccountId == userAccountId)
            .OrderByDescending(t => t.LastSeenAt)
            .Select(t => new PushDeviceDto(t.Id, t.Platform, t.Provider, t.DeviceLabel, t.IsActive, t.LastSeenAt))
            .ToListAsync(ct);
    }
}
