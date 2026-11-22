using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Notifications;

public record NotificationPreferenceDto(string Category, NotificationChannel Channel, bool IsEnabled);
public record SetPreferenceRequest(string Category, NotificationChannel Channel, bool IsEnabled);

/// <summary>
/// Reads/writes notification_preferences. GetAllAsync deliberately
/// returns the full (category × channel) matrix for every category
/// that has EVER had a template published (tenant or platform-default)
/// — not just rows that exist in notification_preferences — because
/// "no row" means "enabled" (see the table's doc comment), and a
/// settings UI needs to render a toggle for every option regardless
/// of whether the user has touched it yet.
/// </summary>
public class NotificationPreferenceService
{
    private static readonly NotificationChannel[] AllChannels =
        { NotificationChannel.Email, NotificationChannel.Push, NotificationChannel.InApp };

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public NotificationPreferenceService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<IReadOnlyList<NotificationPreferenceDto>> GetAllAsync(Guid userAccountId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Array.Empty<NotificationPreferenceDto>();
        var tenantId = _tenantContext.TenantId.Value;

        // Categories come from whatever templates exist (tenant
        // override OR platform default) — see NotificationTemplate's
        // doc comment for why this table is queried with an explicit
        // OR-null filter instead of relying on AppDbContext's automatic
        // tenant filter.
        var categories = await _db.NotificationTemplates.AsNoTracking()
            .Where(t => t.TenantId == tenantId || t.TenantId == null)
            .Select(t => t.Category)
            .Distinct()
            .ToListAsync(ct);

        var existing = await _db.NotificationPreferences.AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.UserAccountId == userAccountId)
            .ToListAsync(ct);

        var result = new List<NotificationPreferenceDto>();
        foreach (var category in categories.OrderBy(c => c))
        {
            foreach (var channel in AllChannels)
            {
                var pref = existing.FirstOrDefault(p => p.Category == category && p.Channel == channel);
                result.Add(new NotificationPreferenceDto(category, channel, pref?.IsEnabled ?? true));
            }
        }
        return result;
    }

    /// <summary>Upsert-by-(category,channel) — see idx_notification_preferences_unique. Setting IsEnabled=true for a category/channel with no override row is a harmless no-op write (still correct, just not strictly necessary); kept simple rather than special-casing "true == default, skip the write".</summary>
    public async Task<bool> SetAsync(Guid userAccountId, SetPreferenceRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return false;
        var tenantId = _tenantContext.TenantId.Value;

        var pref = await _db.NotificationPreferences
            .FirstOrDefaultAsync(p => p.TenantId == tenantId && p.UserAccountId == userAccountId
                && p.Category == request.Category && p.Channel == request.Channel, ct);

        if (pref is null)
        {
            pref = new NotificationPreference
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                UserAccountId = userAccountId,
                Category = request.Category,
                Channel = request.Channel,
                IsEnabled = request.IsEnabled,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _db.NotificationPreferences.Add(pref);
        }
        else
        {
            pref.IsEnabled = request.IsEnabled;
            pref.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        return true;
    }
}
