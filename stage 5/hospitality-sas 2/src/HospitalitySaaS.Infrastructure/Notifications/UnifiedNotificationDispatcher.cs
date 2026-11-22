using System.Text.Json;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Fourth IOutboxEventSender (alongside NotificationOutboxEventSender,
/// WebhookOutboxEventSender, RealtimeOutboxEventSender — see
/// OutboxDispatcherService's "MULTIPLE SENDERS" doc comment). Consumes
/// "Notification.Send" (see OutboxNotificationPublisher) and is the
/// only piece of Phase 2 that actually delivers anything — everything
/// else (templates, preferences, tokens) exists to feed this class.
///
/// PER-RECIPIENT, PER-CHANNEL LOOP: for each recipient in the event
/// payload, for each of the three channels, independently:
///   1. Check notification_preferences — absence of a row means
///      enabled (default-on), see 056_notifications.sql's doc comment
///      on that table.
///   2. Resolve the template: tenant override (IsCurrent=true) first,
///      then the platform default (TenantId IS NULL) — this is the
///      one place in the codebase that reads NotificationTemplate
///      with an explicit `TenantId == tenantId || TenantId == null`
///      filter instead of relying on AppDbContext's automatic filter,
///      because NotificationTemplate deliberately doesn't implement
///      IMustHaveTenant (see that entity's doc comment) and this class
///      runs on OutboxDbContext anyway (no query filter exists here
///      regardless — see OutboxDispatcherService's tenant-scoping
///      note).
///   3. Render with NotificationTemplateRenderer and deliver.
///
/// A missing template or a disabled preference for one channel never
/// blocks the other channels — each is fully independent, wrapped in
/// its own try/catch so one recipient's bad email address (say) can't
/// stop push delivery to everyone else in the same event.
/// </summary>
public class UnifiedNotificationDispatcher : IOutboxEventSender
{
    private readonly OutboxDbContext _db;
    private readonly IBackgroundEmailSenderResolver _emailResolver;
    private readonly IPushSenderFactory _pushSenderFactory;
    private readonly ILogger<UnifiedNotificationDispatcher> _logger;

    public UnifiedNotificationDispatcher(
        OutboxDbContext db,
        IBackgroundEmailSenderResolver emailResolver,
        IPushSenderFactory pushSenderFactory,
        ILogger<UnifiedNotificationDispatcher> logger)
    {
        _db = db;
        _emailResolver = emailResolver;
        _pushSenderFactory = pushSenderFactory;
        _logger = logger;
    }

    public async Task SendAsync(OutboxEvent evt, CancellationToken ct)
    {
        if (evt.EventType != "Notification.Send")
            return;

        using var payload = JsonDocument.Parse(evt.Payload);
        var root = payload.RootElement;

        var templateKey = root.GetProperty("TemplateKey").GetString();
        var category = root.GetProperty("Category").GetString();
        if (string.IsNullOrWhiteSpace(templateKey) || string.IsNullOrWhiteSpace(category))
        {
            _logger.LogWarning("Notification.Send event {EventId} missing TemplateKey/Category — skipped.", evt.Id);
            return;
        }

        var recipientIds = root.GetProperty("RecipientUserAccountIds")
            .EnumerateArray().Select(e => e.GetGuid()).ToArray();

        var data = new Dictionary<string, string>();
        if (root.TryGetProperty("Data", out var dataProp) && dataProp.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in dataProp.EnumerateObject())
                data[prop.Name] = prop.Value.ValueKind == JsonValueKind.String
                    ? prop.Value.GetString() ?? string.Empty
                    : prop.Value.GetRawText();
        }

        foreach (var userId in recipientIds)
        {
            try
            {
                await DeliverToRecipientAsync(evt.TenantId, userId, templateKey, category, data, evt.Id, ct);
            }
            catch (Exception ex)
            {
                // One recipient's failure (bad data, DB hiccup) must not
                // sink the whole batch/event — the outer OutboxDispatcherService
                // retry would otherwise re-send to every recipient who
                // already succeeded. Log and move on; this event is not
                // retried for this reason alone.
                _logger.LogError(ex, "Notification delivery failed for recipient {UserId}, template {TemplateKey}", userId, templateKey);
            }
        }
    }

    private async Task DeliverToRecipientAsync(Guid tenantId, Guid userId, string templateKey, string category,
        Dictionary<string, string> data, Guid sourceEventId, CancellationToken ct)
    {
        var enabledChannels = await GetEnabledChannelsAsync(tenantId, userId, category, ct);

        if (enabledChannels.Contains(NotificationChannel.Email))
            await TryDeliverEmailAsync(tenantId, userId, templateKey, data, ct);

        if (enabledChannels.Contains(NotificationChannel.Push))
            await TryDeliverPushAsync(tenantId, userId, templateKey, category, data, sourceEventId, ct);

        if (enabledChannels.Contains(NotificationChannel.InApp))
            await TryDeliverInAppAsync(tenantId, userId, templateKey, category, data, ct);
    }

    private async Task<HashSet<NotificationChannel>> GetEnabledChannelsAsync(Guid tenantId, Guid userId, string category, CancellationToken ct)
    {
        var all = new[] { NotificationChannel.Email, NotificationChannel.Push, NotificationChannel.InApp };

        var overrides = await _db.NotificationPreferences.AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.UserAccountId == userId && p.Category == category)
            .ToListAsync(ct);

        var result = new HashSet<NotificationChannel>();
        foreach (var channel in all)
        {
            var pref = overrides.FirstOrDefault(o => o.Channel == channel);
            // Absence of a row = enabled by default (see migration's doc comment).
            if (pref is null || pref.IsEnabled)
                result.Add(channel);
        }
        return result;
    }

    private async Task<NotificationTemplate?> ResolveTemplateAsync(Guid tenantId, string templateKey, NotificationChannel channel, string locale, CancellationToken ct)
    {
        var tenantTemplate = await _db.NotificationTemplates.AsNoTracking()
            .Where(t => t.TenantId == tenantId && t.TemplateKey == templateKey && t.Channel == channel && t.Locale == locale && t.IsCurrent)
            .FirstOrDefaultAsync(ct);
        if (tenantTemplate is not null)
            return tenantTemplate;

        // Locale fallback to "en" if the tenant/platform never authored
        // a template in the requested locale — see Phase 5 i18n notes
        // for where per-recipient locale will eventually come from;
        // today every recipient is treated as "en" (data.locale is
        // reserved for a future PreferredLocale column on UserAccount).
        return await _db.NotificationTemplates.AsNoTracking()
            .Where(t => t.TenantId == null && t.TemplateKey == templateKey && t.Channel == channel && t.Locale == locale && t.IsCurrent)
            .FirstOrDefaultAsync(ct);
    }

    private async Task TryDeliverEmailAsync(Guid tenantId, Guid userId, string templateKey, Dictionary<string, string> data, CancellationToken ct)
    {
        var template = await ResolveTemplateAsync(tenantId, templateKey, NotificationChannel.Email, "en", ct);
        if (template is null)
            return; // no Email template authored for this key — common for push/in-app-only events like order.ready

        var user = await _db.Set<UserAccount>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && u.TenantId == tenantId, ct);
        if (user is null || string.IsNullOrWhiteSpace(user.Email))
            return;

        var subject = NotificationTemplateRenderer.Render(template.SubjectTemplate ?? "Notification", data);
        var body = NotificationTemplateRenderer.Render(template.BodyTemplate, data);

        var sender = await _emailResolver.GetSenderAsync(tenantId, ct);
        var result = await sender.SendAsync(user.Email, subject, body, ct);
        if (!result.Success)
            _logger.LogWarning("Email notification failed for user {UserId}, template {TemplateKey}: {Error}", userId, templateKey, result.Error);
    }

    private async Task TryDeliverPushAsync(Guid tenantId, Guid userId, string templateKey, string category,
        Dictionary<string, string> data, Guid sourceEventId, CancellationToken ct)
    {
        var template = await ResolveTemplateAsync(tenantId, templateKey, NotificationChannel.Push, "en", ct);
        if (template is null)
            return;

        var tokens = await _db.PushDeviceTokens.AsNoTracking()
            .Where(t => t.TenantId == tenantId && t.UserAccountId == userId && t.IsActive)
            .ToListAsync(ct);
        if (tokens.Count == 0)
            return;

        // Push templates carry no separate title field (see
        // NotificationTemplate's schema — subject_template is Email-only);
        // the template's Category (e.g. "Scheduling", "Orders") reads
        // fine as a push title and keeps the template authoring surface
        // simple. A per-key title column is a one-migration change if
        // that ever proves too generic in practice.
        var title = category;
        var body = NotificationTemplateRenderer.Render(template.BodyTemplate, data);

        foreach (var token in tokens)
        {
            var sender = await _pushSenderFactory.GetSenderAsync(tenantId, token.Provider, ct);
            var result = await sender.SendAsync(token.Token, title, body, data, ct);

            _db.PushDeliveryAttempts.Add(new PushDeliveryAttempt
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PushDeviceTokenId = token.Id,
                OutboxEventId = sourceEventId,
                Success = result.Success,
                Error = result.Error,
                AttemptedAt = DateTimeOffset.UtcNow
            });

            if (!result.Success)
            {
                _logger.LogWarning("Push notification failed for token {TokenId}: {Error}", token.Id, result.Error);
                if (result.TokenInvalid)
                {
                    // Attach-and-mutate on the tracked-by-reference token
                    // fetched with AsNoTracking above would be a no-op —
                    // reload minimally-tracked instead of a second query.
                    _db.Attach(token);
                    token.IsActive = false;
                }
            }
        }

        await _db.SaveChangesAsync(ct);
    }

    private async Task TryDeliverInAppAsync(Guid tenantId, Guid userId, string templateKey, string category,
        Dictionary<string, string> data, CancellationToken ct)
    {
        var template = await ResolveTemplateAsync(tenantId, templateKey, NotificationChannel.InApp, "en", ct);
        if (template is null)
            return;

        var body = NotificationTemplateRenderer.Render(template.BodyTemplate, data);

        var notification = new InAppNotification
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserAccountId = userId,
            Category = category,
            Title = category,
            Body = body,
            DataJson = JsonSerializer.Serialize(data),
            IsRead = false,
            CreatedAt = DateTimeOffset.UtcNow
        };
        _db.InAppNotifications.Add(notification);

        // Chained outbox event so a live-connected client hears about
        // this the instant it's written, without Infrastructure taking
        // a dependency on Api's TenantEventsHub/SignalR — see
        // UserNotificationRealtimeSender (Api/Realtime), the fifth
        // IOutboxEventSender, which is the only thing that understands
        // this event type. Anyone not connected still sees it via
        // NotificationsController's inbox the next time they check —
        // this event is purely a "wake up now" nudge, never the
        // system of record (the InAppNotification row above is).
        _db.Set<OutboxEvent>().Add(new OutboxEvent
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            EventType = "InAppNotification.Created",
            Payload = JsonSerializer.Serialize(new
            {
                InAppNotificationId = notification.Id,
                UserAccountId = userId,
                notification.Category,
                notification.Title,
                notification.Body,
                notification.CreatedAt
            }),
            CreatedAt = DateTimeOffset.UtcNow
        });

        await _db.SaveChangesAsync(ct);
    }
}
