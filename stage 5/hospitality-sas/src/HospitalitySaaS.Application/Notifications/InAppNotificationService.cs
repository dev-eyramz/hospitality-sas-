using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Notifications;

public record InAppNotificationDto(Guid Id, string Category, string Title, string Body, string DataJson, bool IsRead, DateTimeOffset? ReadAt, DateTimeOffset CreatedAt);
public record InAppInboxPage(IReadOnlyList<InAppNotificationDto> Items, int UnreadCount, bool HasMore);
public record PublishAnnouncementRequest(string Title, string Body, IReadOnlyList<Guid> RecipientUserAccountIds);
public record NotificationOperationResult(bool Success, string? Error);

/// <summary>
/// The synchronous half of in-app notifications — see
/// 056_notifications.sql's doc comment on in_app_notifications for why
/// this exists alongside UnifiedNotificationDispatcher's async/outbox
/// path: a manager posting a manual announcement doesn't need outbox
/// durability/retry (there's no external system in the loop, no
/// rendering, no per-channel fan-out — just rows in a table), so it
/// writes directly on AppDbContext (app_user, RLS-enforced, the
/// request's own tenant) rather than round-tripping through the
/// outbox.
/// </summary>
public class InAppNotificationService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public InAppNotificationService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<InAppInboxPage> GetInboxAsync(Guid userAccountId, int skip, int take, bool unreadOnly, CancellationToken ct)
    {
        take = Math.Clamp(take, 1, 100);

        var query = _db.InAppNotifications.AsNoTracking()
            .Where(n => n.UserAccountId == userAccountId);
        if (unreadOnly)
            query = query.Where(n => !n.IsRead);

        var unreadCount = await _db.InAppNotifications.AsNoTracking()
            .CountAsync(n => n.UserAccountId == userAccountId && !n.IsRead, ct);

        var items = await query
            .OrderByDescending(n => n.CreatedAt)
            .Skip(skip).Take(take + 1) // fetch one extra to know if there's another page, avoiding a second COUNT query
            .Select(n => new InAppNotificationDto(n.Id, n.Category, n.Title, n.Body, n.DataJson, n.IsRead, n.ReadAt, n.CreatedAt))
            .ToListAsync(ct);

        var hasMore = items.Count > take;
        if (hasMore)
            items.RemoveAt(items.Count - 1);

        return new InAppInboxPage(items, unreadCount, hasMore);
    }

    public async Task<NotificationOperationResult> MarkReadAsync(Guid userAccountId, Guid notificationId, CancellationToken ct)
    {
        var notification = await _db.InAppNotifications
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.UserAccountId == userAccountId, ct);
        if (notification is null)
            return new NotificationOperationResult(false, "Notification not found.");

        if (!notification.IsRead)
        {
            notification.IsRead = true;
            notification.ReadAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
        return new NotificationOperationResult(true, null);
    }

    /// <summary>Bulk mark-all-read — one UPDATE rather than a round trip per row for what's usually a "clear my badge" action on a whole unread set.</summary>
    public async Task<int> MarkAllReadAsync(Guid userAccountId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return await _db.InAppNotifications
            .Where(n => n.UserAccountId == userAccountId && !n.IsRead)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(n => n.IsRead, true)
                .SetProperty(n => n.ReadAt, now), ct);
    }

    public async Task<NotificationOperationResult> DeleteAsync(Guid userAccountId, Guid notificationId, CancellationToken ct)
    {
        var notification = await _db.InAppNotifications
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.UserAccountId == userAccountId, ct);
        if (notification is null)
            return new NotificationOperationResult(false, "Notification not found.");

        _db.InAppNotifications.Remove(notification);
        await _db.SaveChangesAsync(ct);
        return new NotificationOperationResult(true, null);
    }

    /// <summary>
    /// Manager/owner "announcement" broadcast — writes an InAppNotification
    /// row per recipient directly (see class doc comment), then chains
    /// the same "InAppNotification.Created" outbox event per row that
    /// UnifiedNotificationDispatcher publishes, so UserNotificationRealtimeSender
    /// delivers this live too without special-casing the source.
    /// Deliberately InApp-only (no Email/Push fan-out, no template) —
    /// an announcement is authored free-text by a human, not rendered
    /// from a template key; routing it through the notification_templates
    /// machinery would force every announcement to first be saved as a
    /// template, which is the wrong shape for a one-off message.
    /// </summary>
    public async Task<NotificationOperationResult> PublishAnnouncementAsync(PublishAnnouncementRequest request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is null)
            return new NotificationOperationResult(false, "No tenant resolved for this request.");
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Body))
            return new NotificationOperationResult(false, "Title and body are required.");
        if (request.RecipientUserAccountIds.Count == 0)
            return new NotificationOperationResult(false, "At least one recipient is required.");

        var tenantId = _tenantContext.TenantId.Value;
        var now = DateTimeOffset.UtcNow;

        foreach (var userId in request.RecipientUserAccountIds.Distinct())
        {
            var notification = new InAppNotification
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                UserAccountId = userId,
                Category = "General",
                Title = request.Title,
                Body = request.Body,
                DataJson = "{}",
                IsRead = false,
                CreatedAt = now
            };
            _db.InAppNotifications.Add(notification);

            _db.PublishOutboxEvent(tenantId, "InAppNotification.Created", new
            {
                InAppNotificationId = notification.Id,
                UserAccountId = userId,
                notification.Category,
                notification.Title,
                notification.Body,
                CreatedAt = now
            });
        }

        await _db.SaveChangesAsync(ct);
        return new NotificationOperationResult(true, null);
    }
}
