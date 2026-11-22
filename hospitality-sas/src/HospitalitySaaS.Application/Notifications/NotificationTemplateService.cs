using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Notifications;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Notifications;

public record NotificationTemplateDto(Guid Id, string TemplateKey, NotificationChannel Channel, string Locale, int Version,
    bool IsCurrent, bool IsTenantOverride, string? SubjectTemplate, string BodyTemplate, string Category,
    IReadOnlyList<string> Tokens, DateTimeOffset UpdatedAt);

public record UpsertTemplateRequest(string TemplateKey, NotificationChannel Channel, string Locale,
    string? SubjectTemplate, string BodyTemplate, string Category);

public record TemplateOperationResult(bool Success, string? Error, Guid? TemplateId = null);

/// <summary>
/// CRUD + versioning for notification_templates. "Editing" a template
/// never mutates a row in place — see the migration's doc comment on
/// this table: SaveAsync always INSERTs a new version and flips
/// is_current on the prior one, giving a full audit trail of what
/// copy was live at any point in time (relevant for compliance —
/// knowing exactly what a customer's order-ready SMS/email said on a
/// given date). A tenant can only ever create/edit its OWN override
/// rows (TenantId = current tenant) — platform-default rows
/// (TenantId IS NULL) are read-only from this service; there is no
/// tenant-facing path that can touch them, by design (see
/// NotificationTemplate's doc comment on why RLS alone isn't
/// sufficient here — the explicit filters below are what enforce it
/// at the Application layer too).
/// </summary>
public class NotificationTemplateService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public NotificationTemplateService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    /// <summary>Lists the EFFECTIVE template set for the tenant: its own current overrides where they exist, falling back to the platform-default current row per (key, channel, locale) otherwise — i.e. exactly what UnifiedNotificationDispatcher would resolve.</summary>
    public async Task<IReadOnlyList<NotificationTemplateDto>> ListEffectiveAsync(CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Array.Empty<NotificationTemplateDto>();
        var tenantId = _tenantContext.TenantId.Value;

        var candidates = await _db.NotificationTemplates.AsNoTracking()
            .Where(t => t.IsCurrent && (t.TenantId == tenantId || t.TenantId == null))
            .ToListAsync(ct);

        var effective = candidates
            .GroupBy(t => (t.TemplateKey, t.Channel, t.Locale))
            .Select(g => g.OrderByDescending(t => t.TenantId != null).First()) // tenant override wins over platform default
            .OrderBy(t => t.Category).ThenBy(t => t.TemplateKey).ThenBy(t => t.Channel)
            .Select(ToDto)
            .ToList();

        return effective;
    }

    /// <summary>Full version history for one (key, channel, locale) — the audit trail described in the class doc comment.</summary>
    public async Task<IReadOnlyList<NotificationTemplateDto>> GetHistoryAsync(string templateKey, NotificationChannel channel, string locale, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return Array.Empty<NotificationTemplateDto>();
        var tenantId = _tenantContext.TenantId.Value;

        var versions = await _db.NotificationTemplates.AsNoTracking()
            .Where(t => t.TenantId == tenantId && t.TemplateKey == templateKey && t.Channel == channel && t.Locale == locale)
            .OrderByDescending(t => t.Version)
            .ToListAsync(ct);

        return versions.Select(ToDto).ToList();
    }

    public async Task<TemplateOperationResult> SaveAsync(Guid actingUserAccountId, UpsertTemplateRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new TemplateOperationResult(false, "No tenant resolved for this request.");
        if (string.IsNullOrWhiteSpace(request.TemplateKey) || string.IsNullOrWhiteSpace(request.BodyTemplate))
            return new TemplateOperationResult(false, "TemplateKey and BodyTemplate are required.");
        if (request.Channel == NotificationChannel.Email && string.IsNullOrWhiteSpace(request.SubjectTemplate))
            return new TemplateOperationResult(false, "SubjectTemplate is required for Email templates.");

        var tenantId = _tenantContext.TenantId.Value;

        var currentTenantVersion = await _db.NotificationTemplates
            .Where(t => t.TenantId == tenantId && t.TemplateKey == request.TemplateKey
                && t.Channel == request.Channel && t.Locale == request.Locale && t.IsCurrent)
            .FirstOrDefaultAsync(ct);

        if (currentTenantVersion is not null)
            currentTenantVersion.IsCurrent = false; // superseded, kept for history — see class doc comment

        var newVersion = new NotificationTemplate
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            TemplateKey = request.TemplateKey,
            Channel = request.Channel,
            Locale = request.Locale,
            Version = (currentTenantVersion?.Version ?? 0) + 1,
            IsCurrent = true,
            SubjectTemplate = request.Channel == NotificationChannel.Email ? request.SubjectTemplate : null,
            BodyTemplate = request.BodyTemplate,
            Category = request.Category,
            CreatedByUserAccountId = actingUserAccountId,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _db.NotificationTemplates.Add(newVersion);

        await _db.SaveChangesAsync(ct);
        return new TemplateOperationResult(true, null, newVersion.Id);
    }

    /// <summary>Deletes the tenant's override, reverting that (key, channel, locale) back to the platform default. Cannot delete a platform-default row (TenantId filter below excludes it) or any non-current historical version (history is immutable — only the current row can be "removed", which really means "stop overriding").</summary>
    public async Task<TemplateOperationResult> RemoveOverrideAsync(string templateKey, NotificationChannel channel, string locale, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new TemplateOperationResult(false, "No tenant resolved for this request.");
        var tenantId = _tenantContext.TenantId.Value;

        var current = await _db.NotificationTemplates
            .FirstOrDefaultAsync(t => t.TenantId == tenantId && t.TemplateKey == templateKey
                && t.Channel == channel && t.Locale == locale && t.IsCurrent, ct);
        if (current is null)
            return new TemplateOperationResult(false, "No tenant override found for this template.");

        _db.NotificationTemplates.Remove(current);
        await _db.SaveChangesAsync(ct);
        return new TemplateOperationResult(true, null);
    }

    /// <summary>Renders a template against sample/preview data for an editor UI — same renderer UnifiedNotificationDispatcher uses at send time, so what an admin previews is exactly what a recipient would get.</summary>
    public static (string? Subject, string Body) Preview(NotificationTemplate template, IReadOnlyDictionary<string, string> sampleData)
    {
        var subject = template.SubjectTemplate is null ? null : NotificationTemplateRenderer.Render(template.SubjectTemplate, sampleData);
        var body = NotificationTemplateRenderer.Render(template.BodyTemplate, sampleData);
        return (subject, body);
    }

    private static NotificationTemplateDto ToDto(NotificationTemplate t) => new(
        t.Id, t.TemplateKey, t.Channel, t.Locale, t.Version, t.IsCurrent, t.TenantId is not null,
        t.SubjectTemplate, t.BodyTemplate, t.Category,
        NotificationTemplateRenderer.ExtractTokens(t.BodyTemplate), t.UpdatedAt);
}
