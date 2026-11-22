using HospitalitySaaS.Infrastructure.Persistence;

namespace HospitalitySaaS.Infrastructure.Outbox;

/// <summary>
/// Thin wrapper around PublishOutboxEvent for the one event type
/// UnifiedNotificationDispatcher understands ("Notification.Send").
/// Exists so a caller like ShiftAssignmentService can say "notify
/// these people about this template with this data" without knowing
/// anything about channels, templates, push tokens, or preferences —
/// same separation-of-concerns goal the migration's header comment
/// describes. Staged on the SAME AppDbContext as the caller's business
/// write, so it shares that write's transactionality (see
/// OutboxExtensions.PublishOutboxEvent's doc comment) — this method
/// does NOT call SaveChangesAsync itself.
/// </summary>
public static class OutboxNotificationPublisher
{
    /// <param name="templateKey">Must match a seeded/authored notification_templates.template_key (see 056_notifications.sql's seed block for the built-in set).</param>
    /// <param name="category">Must match the category those template rows were saved under — this is what a user's notification_preferences opt-out is keyed on.</param>
    /// <param name="recipientUserAccountIds">One event fans out to all of these; each recipient's own preferences/tokens/email are resolved independently by the dispatcher.</param>
    /// <param name="data">Token values for {{...}} substitution — see NotificationTemplateRenderer. Keys not referenced by a given channel's template are harmlessly ignored.</param>
    public static void PublishNotification(
        this AppDbContext db,
        Guid tenantId,
        string templateKey,
        string category,
        IEnumerable<Guid> recipientUserAccountIds,
        IReadOnlyDictionary<string, string> data)
    {
        var recipients = recipientUserAccountIds.Distinct().ToArray();
        if (recipients.Length == 0)
            return; // nothing to notify — deliberately not an error, callers shouldn't have to guard this themselves (e.g. a shift with no assignee yet)

        db.PublishOutboxEvent(tenantId, "Notification.Send", new
        {
            TemplateKey = templateKey,
            Category = category,
            RecipientUserAccountIds = recipients,
            Data = data
        });
    }
}
