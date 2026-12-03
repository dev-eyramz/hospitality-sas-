using HospitalitySaaS.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Infrastructure.Outbox;

/// <summary>
/// Deliberately separate from AppDbContext. Reusing AppDbContext here
/// would mean this context is registered with the app_user connection
/// string and the TenantSessionCommandInterceptor — neither of which
/// is right for a background worker with no per-request tenant. This
/// context maps outbox_events plus the webhook, notification, and
/// customer campaign tables the background senders need. It has no
/// global query filters and is configured (in Program.cs) with the
/// app_worker connection string (BYPASSRLS — see migration 014); its
/// grants are deliberately limited by each feature's migration.
/// </summary>
public class OutboxDbContext : DbContext
{
    public OutboxDbContext(DbContextOptions<OutboxDbContext> options) : base(options) { }

    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();
    public DbSet<WebhookDeliveryAttempt> WebhookDeliveryAttempts => Set<WebhookDeliveryAttempt>();

    // Added for UnifiedNotificationDispatcher (Phase 2 — see
    // 057_notifications.sql's app_worker grants: SELECT-only on
    // tokens/templates/preferences, INSERT on the two write targets,
    // plus UPDATE on push_device_tokens so a dead token discovered
    // mid-send can be deactivated). Same cross-tenant, no-query-filter
    // rationale as the webhook tables above — this context has none.
    public DbSet<PushDeviceToken> PushDeviceTokens => Set<PushDeviceToken>();
    public DbSet<NotificationTemplate> NotificationTemplates => Set<NotificationTemplate>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<InAppNotification> InAppNotifications => Set<InAppNotification>();
    public DbSet<PushDeliveryAttempt> PushDeliveryAttempts => Set<PushDeliveryAttempt>();
    public DbSet<CustomerMessageCampaign> CustomerMessageCampaigns => Set<CustomerMessageCampaign>();
    public DbSet<CustomerMessageDelivery> CustomerMessageDeliveries => Set<CustomerMessageDelivery>();
    public DbSet<CustomerMessageContactState> CustomerMessageContactStates => Set<CustomerMessageContactState>();
    public DbSet<StorefrontChannelConnection> StorefrontChannelConnections => Set<StorefrontChannelConnection>();
    public DbSet<FileUpload> FileUploads => Set<FileUpload>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxEvent>(entity =>
        {
            entity.ToTable("outbox_events");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.EventType).HasColumnName("event_type");
            entity.Property(e => e.Payload).HasColumnName("payload");
            entity.Property(e => e.RetryCount).HasColumnName("retry_count");
            entity.Property(e => e.ProcessedAt).HasColumnName("processed_at");
            entity.Property(e => e.DeadLetteredAt).HasColumnName("dead_lettered_at");
            entity.Property(e => e.LastError).HasColumnName("last_error");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<FileUpload>(entity =>
        {
            entity.ToTable("file_uploads");
            entity.HasKey(file => file.Id);
            entity.Property(file => file.Id).HasColumnName("id");
            entity.Property(file => file.TenantId).HasColumnName("tenant_id");
            entity.Property(file => file.UploadedBy).HasColumnName("uploaded_by");
            entity.Property(file => file.FileName).HasColumnName("file_name");
            entity.Property(file => file.ContentType).HasColumnName("content_type");
            entity.Property(file => file.SizeBytes).HasColumnName("size_bytes");
            entity.Property(file => file.StoragePath).HasColumnName("storage_path");
            entity.Property(file => file.Url).HasColumnName("url");
            entity.Property(file => file.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<StorefrontChannelConnection>(entity =>
        {
            entity.ToTable("storefront_channel_connections");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasColumnName("id");
            entity.Property(item => item.TenantId).HasColumnName("tenant_id");
            entity.Property(item => item.Provider).HasColumnName("provider");
            entity.Property(item => item.IsActive).HasColumnName("is_active");
            entity.Property(item => item.WebhookSecretHash).HasColumnName("webhook_secret_hash");
        });

        modelBuilder.Entity<WebhookSubscription>(entity =>
        {
            entity.ToTable("webhook_subscriptions");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.Url).HasColumnName("url");
            entity.Property(e => e.Secret).HasColumnName("secret");
            entity.Property(e => e.EventTypes).HasColumnName("event_types");
            entity.Property(e => e.IsActive).HasColumnName("is_active");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<WebhookDeliveryAttempt>(entity =>
        {
            entity.ToTable("webhook_delivery_attempts");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.WebhookSubscriptionId).HasColumnName("webhook_subscription_id");
            entity.Property(e => e.OutboxEventId).HasColumnName("outbox_event_id");
            entity.Property(e => e.EventType).HasColumnName("event_type");
            entity.Property(e => e.Success).HasColumnName("success");
            entity.Property(e => e.ResponseStatusCode).HasColumnName("response_status_code");
            entity.Property(e => e.Error).HasColumnName("error");
            entity.Property(e => e.AttemptedAt).HasColumnName("attempted_at");
        });

        modelBuilder.Entity<PushDeviceToken>(entity =>
        {
            entity.ToTable("push_device_tokens");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.UserAccountId).HasColumnName("user_account_id");
            entity.Property(e => e.Platform).HasColumnName("platform").HasConversion<string>();
            entity.Property(e => e.Provider).HasColumnName("provider").HasConversion<string>();
            entity.Property(e => e.Token).HasColumnName("token");
            entity.Property(e => e.DeviceLabel).HasColumnName("device_label");
            entity.Property(e => e.IsActive).HasColumnName("is_active");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.LastSeenAt).HasColumnName("last_seen_at");
        });

        modelBuilder.Entity<NotificationTemplate>(entity =>
        {
            entity.ToTable("notification_templates");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.TemplateKey).HasColumnName("template_key");
            entity.Property(e => e.Channel).HasColumnName("channel").HasConversion<string>();
            entity.Property(e => e.Locale).HasColumnName("locale");
            entity.Property(e => e.Version).HasColumnName("version");
            entity.Property(e => e.IsCurrent).HasColumnName("is_current");
            entity.Property(e => e.SubjectTemplate).HasColumnName("subject_template");
            entity.Property(e => e.BodyTemplate).HasColumnName("body_template");
            entity.Property(e => e.Category).HasColumnName("category");
            entity.Property(e => e.CreatedByUserAccountId).HasColumnName("created_by_user_account_id");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<NotificationPreference>(entity =>
        {
            entity.ToTable("notification_preferences");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.UserAccountId).HasColumnName("user_account_id");
            entity.Property(e => e.Category).HasColumnName("category");
            entity.Property(e => e.Channel).HasColumnName("channel").HasConversion<string>();
            entity.Property(e => e.IsEnabled).HasColumnName("is_enabled");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<InAppNotification>(entity =>
        {
            entity.ToTable("in_app_notifications");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.UserAccountId).HasColumnName("user_account_id");
            entity.Property(e => e.Category).HasColumnName("category");
            entity.Property(e => e.Title).HasColumnName("title");
            entity.Property(e => e.Body).HasColumnName("body");
            entity.Property(e => e.DataJson).HasColumnName("data_json").HasColumnType("jsonb");
            entity.Property(e => e.IsRead).HasColumnName("is_read");
            entity.Property(e => e.ReadAt).HasColumnName("read_at");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<PushDeliveryAttempt>(entity =>
        {
            entity.ToTable("push_delivery_attempts");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.PushDeviceTokenId).HasColumnName("push_device_token_id");
            entity.Property(e => e.OutboxEventId).HasColumnName("outbox_event_id");
            entity.Property(e => e.Success).HasColumnName("success");
            entity.Property(e => e.Error).HasColumnName("error");
            entity.Property(e => e.AttemptedAt).HasColumnName("attempted_at");
        });

        modelBuilder.Entity<CustomerMessageCampaign>(entity =>
        {
            entity.ToTable("customer_message_campaigns");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).HasColumnName("id");
            entity.Property(c => c.TenantId).HasColumnName("tenant_id");
            entity.Property(c => c.Name).HasColumnName("name");
            entity.Property(c => c.Subject).HasColumnName("subject");
            entity.Property(c => c.Body).HasColumnName("body");
            entity.Property(c => c.Status).HasColumnName("status");
            entity.Property(c => c.CreatedByUserAccountId).HasColumnName("created_by_user_account_id");
            entity.Property(c => c.CreatedAt).HasColumnName("created_at");
            entity.Property(c => c.CompletedAt).HasColumnName("completed_at");
            entity.HasAlternateKey(c => new { c.TenantId, c.Id });
        });

        modelBuilder.Entity<CustomerMessageDelivery>(entity =>
        {
            entity.ToTable("customer_message_deliveries");
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Id).HasColumnName("id");
            entity.Property(d => d.TenantId).HasColumnName("tenant_id");
            entity.Property(d => d.CampaignId).HasColumnName("campaign_id");
            entity.Property(d => d.Channel).HasColumnName("channel");
            entity.Property(d => d.RecipientType).HasColumnName("recipient_type");
            entity.Property(d => d.RecipientId).HasColumnName("recipient_id");
            entity.Property(d => d.RecipientName).HasColumnName("recipient_name");
            entity.Property(d => d.Destination).HasColumnName("destination");
            entity.Property(d => d.Status).HasColumnName("status");
            entity.Property(d => d.AttemptCount).HasColumnName("attempt_count");
            entity.Property(d => d.LastError).HasColumnName("last_error");
            entity.Property(d => d.SentAt).HasColumnName("sent_at");
            entity.Property(d => d.CreatedAt).HasColumnName("created_at");
            entity.HasOne(d => d.Campaign).WithMany(c => c.Deliveries)
                .HasForeignKey(d => new { d.TenantId, d.CampaignId })
                .HasPrincipalKey(c => new { c.TenantId, c.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerMessageContactState>(entity =>
        {
            entity.HasNoKey();
            entity.Property(c => c.Id).HasColumnName("id");
            entity.Property(c => c.TenantId).HasColumnName("tenant_id");
            entity.Property(c => c.Email).HasColumnName("email");
            entity.Property(c => c.Phone).HasColumnName("phone");
            entity.Property(c => c.EmailMarketingOptIn).HasColumnName("email_marketing_opt_in");
            entity.Property(c => c.SmsMarketingOptIn).HasColumnName("sms_marketing_opt_in");
            entity.Property(c => c.IsActive).HasColumnName("is_active");
            entity.Property(c => c.Status).HasColumnName("status");
        });

        // Read-only: UnifiedNotificationDispatcher needs tenant integration config
        modelBuilder.Entity<Domain.Entities.TenantIntegrationConfig>(entity =>
        {
            entity.ToTable("tenant_integration_configs");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.IntegrationType).HasColumnName("integration_type");
            entity.Property(e => e.Provider).HasColumnName("provider");
            entity.Property(e => e.ConfigJson).HasColumnName("config_json").HasColumnType("jsonb");
            entity.Property(e => e.IsActive).HasColumnName("is_active");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        });

        // Read-only: UnifiedNotificationDispatcher needs recipient email
        modelBuilder.Entity<Domain.Entities.UserAccount>(entity =>
        {
            entity.ToTable("user_accounts");
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TenantId).HasColumnName("tenant_id");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Ignore(e => e.StaffMemberId);
            entity.Ignore(e => e.PasswordHash);
            entity.Ignore(e => e.Role);
            entity.Ignore(e => e.IsActive);
            entity.Ignore(e => e.IsEmailVerified);
            entity.Ignore(e => e.EmailVerifiedAt);
            entity.Ignore(e => e.LastLoginAt);
            entity.Ignore(e => e.CreatedAt);
            entity.Ignore(e => e.StaffMember);
        });
    }
}
