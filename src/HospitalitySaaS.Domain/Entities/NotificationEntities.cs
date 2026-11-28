namespace HospitalitySaaS.Domain.Entities;

// =====================================================================
// Phase 2 — Notifications (push, in-app, DB-backed templates).
// See db/migrations/056_notifications.sql for the full design
// rationale on each table.
// =====================================================================

public enum DevicePlatform { Ios, Android, Web }
public enum PushProvider { Fcm, Apns }
public enum NotificationChannel { Email, Push, InApp }

public class PushDeviceToken : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserAccountId { get; set; }
    public DevicePlatform Platform { get; set; }
    public PushProvider Provider { get; set; } = PushProvider.Fcm;
    public string Token { get; set; } = string.Empty;
    public string? DeviceLabel { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }

    public UserAccount? UserAccount { get; set; }
}

/// <summary>
/// Deliberately does NOT implement IMustHaveTenant — same reasoning as
/// PlatformAdmin/TenantPaymentGatewayConfig (see AppDbContext's
/// OnModelCreating comment): TenantId is NULL for platform-default
/// rows, which the automatic tenant_id = current_tenant_id() filter
/// can't express. NotificationTemplateService applies its own
/// `TenantId == tenantId || TenantId == null` filter explicitly, and
/// Postgres RLS's tenant_isolation_select policy on
/// notification_templates does the same at the DB layer (see
/// 056_notifications.sql) — so this table is NOT unprotected, it's
/// just filtered by hand instead of by the generic EF loop.
/// </summary>
public class NotificationTemplate
{
    public Guid Id { get; set; }
    public Guid? TenantId { get; set; }   // NULL = platform default
    public string TemplateKey { get; set; } = string.Empty;
    public NotificationChannel Channel { get; set; }
    public string Locale { get; set; } = "en";
    public int Version { get; set; } = 1;
    public bool IsCurrent { get; set; } = true;
    public string? SubjectTemplate { get; set; }
    public string BodyTemplate { get; set; } = string.Empty;
    public string Category { get; set; } = "General";
    public Guid? CreatedByUserAccountId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class NotificationPreference : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserAccountId { get; set; }
    public string Category { get; set; } = string.Empty;
    public NotificationChannel Channel { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; }
}

public class InAppNotification : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserAccountId { get; set; }
    public string Category { get; set; } = "General";
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string DataJson { get; set; } = "{}";
    public bool IsRead { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class PushDeliveryAttempt : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PushDeviceTokenId { get; set; }
    public Guid? OutboxEventId { get; set; }
    public bool Success { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset AttemptedAt { get; set; }
}

public class CustomerMessageCampaign : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Status { get; set; } = "Queued";
    public Guid? CreatedByUserAccountId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public List<CustomerMessageDelivery> Deliveries { get; set; } = new();
}

public class CustomerMessageDelivery : IMustHaveTenant
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CampaignId { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string RecipientType { get; set; } = string.Empty;
    public Guid RecipientId { get; set; }
    public string RecipientName { get; set; } = string.Empty;
    public string Destination { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending";
    public int AttemptCount { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public CustomerMessageCampaign? Campaign { get; set; }
}

public class CustomerMessageContactState
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public bool EmailMarketingOptIn { get; set; }
    public bool SmsMarketingOptIn { get; set; }
    public bool IsActive { get; set; }
    public string Status { get; set; } = string.Empty;
}
