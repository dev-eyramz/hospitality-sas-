using HospitalitySaaS.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Infrastructure.Persistence;

/// <summary>
/// EF mapping for the tenant-scoped storefront (migrations 058+).
/// Kept OUT of AppDbContext.OnModelCreating on purpose so the root
/// project's hottest file only needs one line to adopt this module:
///     modelBuilder.ApplyStorefrontModel();
/// See STOREFRONT_MERGE_GUIDE.md.
/// </summary>
public static class StorefrontModelConfiguration
{
    public static ModelBuilder ApplyStorefrontModel(this ModelBuilder mb)
    {
        // CustomerAccount (058) — storefront self-service login identity
        mb.Entity<CustomerAccount>().ToTable("customer_accounts");
        mb.Entity<CustomerAccount>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<CustomerAccount>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<CustomerAccount>().Property(e => e.CustomerId).HasColumnName("customer_id");
        mb.Entity<CustomerAccount>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        mb.Entity<CustomerAccount>().Property(e => e.EntityMemberId).HasColumnName("entity_member_id");
        mb.Entity<CustomerAccount>().Property(e => e.EntityType).HasConversion<string>().HasColumnName("entity_type");
        mb.Entity<CustomerAccount>().Property(e => e.TeamKind).HasConversion<string>().HasColumnName("team_kind");
        mb.Entity<CustomerAccount>().Property(e => e.Email).HasColumnName("email");
        mb.Entity<CustomerAccount>().Property(e => e.Phone).HasColumnName("phone");
        mb.Entity<CustomerAccount>().Property(e => e.PasswordHash).HasColumnName("password_hash");
        mb.Entity<CustomerAccount>().Property(e => e.MustChangePassword).HasColumnName("must_change_password");
        mb.Entity<CustomerAccount>().Property(e => e.FirstName).HasColumnName("first_name");
        mb.Entity<CustomerAccount>().Property(e => e.LastName).HasColumnName("last_name");
        mb.Entity<CustomerAccount>().Property(e => e.TeamName).HasColumnName("team_name");
        mb.Entity<CustomerAccount>().Property(e => e.AdminName).HasColumnName("admin_name");
        mb.Entity<CustomerAccount>().Property(e => e.KycKybData).HasColumnName("kyc_kyb_data").HasColumnType("jsonb");
        mb.Entity<CustomerAccount>().Property(e => e.Status).HasConversion<string>().HasColumnName("status");
        mb.Entity<CustomerAccount>().Property(e => e.RejectedReason).HasColumnName("rejected_reason");
        mb.Entity<CustomerAccount>().Property(e => e.ApprovedBy).HasColumnName("approved_by");
        mb.Entity<CustomerAccount>().Property(e => e.ApprovedAt).HasColumnName("approved_at");
        mb.Entity<CustomerAccount>().Property(e => e.CredentialsSentAt).HasColumnName("credentials_sent_at");
        mb.Entity<CustomerAccount>().Property(e => e.TermsAcceptedAt).HasColumnName("terms_accepted_at");
        mb.Entity<CustomerAccount>().Property(e => e.PrivacyAcceptedAt).HasColumnName("privacy_accepted_at");
        mb.Entity<CustomerAccount>().Property(e => e.IsActive).HasColumnName("is_active");
        mb.Entity<CustomerAccount>().Property(e => e.LastLoginAt).HasColumnName("last_login_at");
        mb.Entity<CustomerAccount>().Property(e => e.Metadata).HasColumnName("metadata").HasColumnType("jsonb");
        mb.Entity<CustomerAccount>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<CustomerAccount>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        mb.Entity<CustomerAccount>().HasOne(e => e.ContractEntity).WithMany().HasForeignKey(e => e.ContractEntityId);
        mb.Entity<CustomerAccount>().HasOne(e => e.EntityMember).WithMany().HasForeignKey(e => e.EntityMemberId);
        mb.Entity<CustomerAccount>().HasIndex(e => new { e.TenantId, e.Email }).IsUnique();

        mb.Entity<StorefrontProductReview>().ToTable("storefront_product_reviews");
        mb.Entity<StorefrontProductReview>().HasKey(e => e.Id);
        mb.Entity<StorefrontProductReview>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<StorefrontProductReview>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<StorefrontProductReview>().Property(e => e.MenuItemId).HasColumnName("menu_item_id");
        mb.Entity<StorefrontProductReview>().Property(e => e.CustomerAccountId).HasColumnName("customer_account_id");
        mb.Entity<StorefrontProductReview>().Property(e => e.Rating).HasColumnName("rating");
        mb.Entity<StorefrontProductReview>().Property(e => e.Comment).HasColumnName("comment");
        mb.Entity<StorefrontProductReview>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<StorefrontProductReview>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        mb.Entity<StorefrontProductReview>().HasIndex(e => new { e.TenantId, e.MenuItemId, e.CustomerAccountId }).IsUnique();

        // CustomerAccountDocument
        mb.Entity<CustomerAccountDocument>().ToTable("customer_account_documents");
        mb.Entity<CustomerAccountDocument>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<CustomerAccountDocument>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<CustomerAccountDocument>().Property(e => e.CustomerAccountId).HasColumnName("customer_account_id");
        mb.Entity<CustomerAccountDocument>().Property(e => e.FileUploadId).HasColumnName("file_upload_id");
        mb.Entity<CustomerAccountDocument>().Property(e => e.DocumentType).HasColumnName("document_type");
        mb.Entity<CustomerAccountDocument>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<CustomerAccountDocument>().HasOne(e => e.CustomerAccount).WithMany(a => a.Documents).HasForeignKey(e => e.CustomerAccountId);
        mb.Entity<CustomerAccountDocument>().HasOne(e => e.FileUpload).WithMany().HasForeignKey(e => e.FileUploadId);

        // CustomerRefreshToken
        mb.Entity<CustomerRefreshToken>().ToTable("customer_refresh_tokens");
        mb.Entity<CustomerRefreshToken>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<CustomerRefreshToken>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<CustomerRefreshToken>().Property(e => e.CustomerAccountId).HasColumnName("customer_account_id");
        mb.Entity<CustomerRefreshToken>().Property(e => e.TokenHash).HasColumnName("token_hash");
        mb.Entity<CustomerRefreshToken>().Property(e => e.DeviceInfo).HasColumnName("device_info");
        mb.Entity<CustomerRefreshToken>().Property(e => e.CreatedIp).HasColumnName("created_ip");
        mb.Entity<CustomerRefreshToken>().Property(e => e.ExpiresAt).HasColumnName("expires_at");
        mb.Entity<CustomerRefreshToken>().Property(e => e.RevokedAt).HasColumnName("revoked_at");
        mb.Entity<CustomerRefreshToken>().Property(e => e.ReplacedByTokenId).HasColumnName("replaced_by_token_id");
        mb.Entity<CustomerRefreshToken>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<CustomerRefreshToken>().HasIndex(e => e.TokenHash).IsUnique();

        // Order.CustomerAccountId (059) — Individual storefront
        // customers placing their own orders; see migration comment.
        mb.Entity<Order>().Property(o => o.CustomerAccountId).HasColumnName("customer_account_id");

        // CustomerRecurringOrderTemplate (059)
        mb.Entity<CustomerRecurringOrderTemplate>().ToTable("customer_recurring_order_templates");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.CustomerAccountId).HasColumnName("customer_account_id");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.VenueId).HasColumnName("venue_id");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.Name).HasColumnName("name");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.FulfillmentType).HasConversion<string>().HasColumnName("fulfillment_type");
        // LineItems is a List<record> — stored as jsonb via a plain
        // JSON value converter, same approach services.ts's companion
        // MealPlanSchedule.MenuItems jsonb column uses on the EF side.
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.LineItems)
            .HasColumnName("line_items")
            .HasColumnType("jsonb")
            .HasConversion(
                v => System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                v => System.Text.Json.JsonSerializer.Deserialize<List<RecurringOrderTemplateLine>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new List<RecurringOrderTemplateLine>());
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.ActiveDays).HasColumnName("active_days");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.DeliveryStreet).HasColumnName("delivery_street");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.DeliveryCity).HasColumnName("delivery_city");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.DeliveryRegion).HasColumnName("delivery_region");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.DeliveryPostalCode).HasColumnName("delivery_postal_code");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.DeliveryCountry).HasColumnName("delivery_country");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.DeliveryNotes).HasColumnName("delivery_notes");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.IsActive).HasColumnName("is_active");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.LastPlacedAt).HasColumnName("last_placed_at");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<CustomerRecurringOrderTemplate>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        mb.Entity<CustomerRecurringOrderTemplate>().HasOne(e => e.Venue).WithMany().HasForeignKey(e => e.VenueId);
        mb.Entity<CustomerRecurringOrderTemplate>().HasIndex(e => new { e.TenantId, e.CustomerAccountId });

        // TeamRole (060) + TeamMemberInvite
        mb.Entity<CustomerAccount>().Property(e => e.TeamRole).HasColumnName("team_role");

        mb.Entity<TeamMemberInvite>().ToTable("team_member_invites");
        mb.Entity<TeamMemberInvite>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<TeamMemberInvite>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<TeamMemberInvite>().Property(e => e.ContractEntityId).HasColumnName("contract_entity_id");
        mb.Entity<TeamMemberInvite>().Property(e => e.CreatedByAccountId).HasColumnName("created_by_account_id");
        mb.Entity<TeamMemberInvite>().Property(e => e.TokenHash).HasColumnName("token_hash");
        mb.Entity<TeamMemberInvite>().Property(e => e.InvitedEmail).HasColumnName("invited_email");
        mb.Entity<TeamMemberInvite>().Property(e => e.Label).HasColumnName("label");
        mb.Entity<TeamMemberInvite>().Property(e => e.ExpiresAt).HasColumnName("expires_at");
        mb.Entity<TeamMemberInvite>().Property(e => e.MaxUses).HasColumnName("max_uses");
        mb.Entity<TeamMemberInvite>().Property(e => e.CurrentUses).HasColumnName("current_uses");
        mb.Entity<TeamMemberInvite>().Property(e => e.IsActive).HasColumnName("is_active");
        mb.Entity<TeamMemberInvite>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<TeamMemberInvite>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        mb.Entity<TeamMemberInvite>().HasIndex(e => e.TokenHash).IsUnique();

        // 061 recovery
        mb.Entity<CustomerAccount>().Property(e => e.EmailVerifiedAt).HasColumnName("email_verified_at");
        mb.Entity<CustomerAuthToken>().ToTable("customer_auth_tokens");
        mb.Entity<CustomerAuthToken>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<CustomerAuthToken>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<CustomerAuthToken>().Property(e => e.CustomerAccountId).HasColumnName("customer_account_id");
        mb.Entity<CustomerAuthToken>().Property(e => e.Purpose).HasColumnName("purpose");
        mb.Entity<CustomerAuthToken>().Property(e => e.TokenHash).HasColumnName("token_hash");
        mb.Entity<CustomerAuthToken>().Property(e => e.ExpiresAt).HasColumnName("expires_at");
        mb.Entity<CustomerAuthToken>().Property(e => e.UsedAt).HasColumnName("used_at");
        mb.Entity<CustomerAuthToken>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<CustomerAuthToken>().HasIndex(e => e.TokenHash).IsUnique();

        // 062 registration files
        mb.Entity<CustomerRegistrationFile>().ToTable("customer_registration_files");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.CustomerAccountId).HasColumnName("customer_account_id");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.DocumentType).HasColumnName("document_type");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.FileName).HasColumnName("file_name");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.ContentType).HasColumnName("content_type");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.SizeBytes).HasColumnName("size_bytes");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.Sha256).HasColumnName("sha256");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.Content).HasColumnName("content").HasColumnType("bytea");
        mb.Entity<CustomerRegistrationFile>().Property(e => e.CreatedAt).HasColumnName("created_at");

        // 063 settings
        mb.Entity<StorefrontSettings>().ToTable("storefront_settings");
        mb.Entity<StorefrontSettings>().HasKey(e => e.TenantId);
        mb.Entity<StorefrontSettings>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<StorefrontSettings>().Property(e => e.StorefrontSlug).HasColumnName("storefront_slug");
        mb.Entity<StorefrontSettings>().Property(e => e.ShopName).HasColumnName("shop_name");
        mb.Entity<StorefrontSettings>().Property(e => e.Tagline).HasColumnName("tagline");
        mb.Entity<StorefrontSettings>().Property(e => e.Description).HasColumnName("description");
        mb.Entity<StorefrontSettings>().Property(e => e.HeaderContent).HasColumnName("header_content");
        mb.Entity<StorefrontSettings>().Property(e => e.FooterContent).HasColumnName("footer_content");
        mb.Entity<StorefrontSettings>().Property(e => e.LogoUrl).HasColumnName("logo_url");
        mb.Entity<StorefrontSettings>().Property(e => e.BannerImageUrl).HasColumnName("banner_image_url");
        mb.Entity<StorefrontSettings>().Property(e => e.PrimaryColor).HasColumnName("primary_color");
        mb.Entity<StorefrontSettings>().Property(e => e.WallpaperUrl).HasColumnName("wallpaper_url");
        mb.Entity<StorefrontSettings>().Property(e => e.ProductHoverEffect).HasColumnName("product_hover_effect");
        mb.Entity<StorefrontSettings>().Property(e => e.ProductTransition).HasColumnName("product_transition");
        mb.Entity<StorefrontSettings>().Property(e => e.PageBuilderJson).HasColumnName("page_builder").HasColumnType("jsonb");
        mb.Entity<StorefrontSettings>().Property(e => e.TermsAndConditions).HasColumnName("terms_and_conditions");
        mb.Entity<StorefrontSettings>().Property(e => e.PrivacyPolicy).HasColumnName("privacy_policy");
        mb.Entity<StorefrontSettings>().Property(e => e.ContactPhone).HasColumnName("contact_phone");
        mb.Entity<StorefrontSettings>().Property(e => e.ContactEmail).HasColumnName("contact_email");
        mb.Entity<StorefrontSettings>().Property(e => e.Address).HasColumnName("address");
        mb.Entity<StorefrontSettings>().Property(e => e.OpeningHours).HasColumnName("opening_hours");
        mb.Entity<StorefrontSettings>().Property(e => e.MinOrderAmount).HasColumnName("min_order_amount");
        mb.Entity<StorefrontSettings>().Property(e => e.OrderingPaused).HasColumnName("ordering_paused");
        mb.Entity<StorefrontSettings>().Property(e => e.PausedMessage).HasColumnName("paused_message");
        mb.Entity<StorefrontSettings>().Property(e => e.UpdatedAt).HasColumnName("updated_at");

        mb.Entity<CatalogImportBatch>().ToTable("catalog_import_batches");
        mb.Entity<CatalogImportBatch>().HasKey(e => e.Id);
        mb.Entity<CatalogImportBatch>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<CatalogImportBatch>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<CatalogImportBatch>().Property(e => e.VenueId).HasColumnName("venue_id");
        mb.Entity<CatalogImportBatch>().Property(e => e.ImportType).HasColumnName("import_type");
        mb.Entity<CatalogImportBatch>().Property(e => e.FileName).HasColumnName("file_name");
        mb.Entity<CatalogImportBatch>().Property(e => e.Status).HasColumnName("status");
        mb.Entity<CatalogImportBatch>().Property(e => e.RowsJson).HasColumnName("rows_json").HasColumnType("jsonb");
        mb.Entity<CatalogImportBatch>().Property(e => e.PreviewJson).HasColumnName("preview_json").HasColumnType("jsonb");
        mb.Entity<CatalogImportBatch>().Property(e => e.TotalRows).HasColumnName("total_rows");
        mb.Entity<CatalogImportBatch>().Property(e => e.ValidRows).HasColumnName("valid_rows");
        mb.Entity<CatalogImportBatch>().Property(e => e.ErrorRows).HasColumnName("error_rows");
        mb.Entity<CatalogImportBatch>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<CatalogImportBatch>().Property(e => e.AppliedAt).HasColumnName("applied_at");
        mb.Entity<CatalogImportBatch>().HasIndex(e => new { e.TenantId, e.CreatedAt });

        mb.Entity<StorefrontChannelConnection>().ToTable("storefront_channel_connections");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.VenueId).HasColumnName("venue_id");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.Provider).HasColumnName("provider");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.ExternalAccountId).HasColumnName("external_account_id");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.ProtectedAccessToken).HasColumnName("protected_access_token");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.WebhookSecretHash).HasColumnName("webhook_secret_hash");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.IsActive).HasColumnName("is_active");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<StorefrontChannelConnection>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        mb.Entity<StorefrontChannelConnection>().HasIndex(e => new { e.TenantId, e.VenueId, e.Provider }).IsUnique();

        mb.Entity<StorefrontChannelChangeReview>().ToTable("storefront_channel_change_reviews");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.ConnectionId).HasColumnName("connection_id");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.MenuItemId).HasColumnName("menu_item_id");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.Operation).HasColumnName("operation");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.SnapshotJson).HasColumnName("snapshot_json").HasColumnType("jsonb");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.Status).HasColumnName("status");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.LastError).HasColumnName("last_error");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.ReviewedAt).HasColumnName("reviewed_at");
        mb.Entity<StorefrontChannelChangeReview>().Property(e => e.SyncedAt).HasColumnName("synced_at");
        mb.Entity<StorefrontChannelChangeReview>().HasIndex(e => new { e.ConnectionId, e.MenuItemId })
            .IsUnique().HasFilter("status = 'pending_review'");

        mb.Entity<StorefrontChannelItemMapping>().ToTable("storefront_channel_item_mappings");
        mb.Entity<StorefrontChannelItemMapping>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<StorefrontChannelItemMapping>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<StorefrontChannelItemMapping>().Property(e => e.ConnectionId).HasColumnName("connection_id");
        mb.Entity<StorefrontChannelItemMapping>().Property(e => e.MenuItemId).HasColumnName("menu_item_id");
        mb.Entity<StorefrontChannelItemMapping>().Property(e => e.RemoteProductId).HasColumnName("remote_product_id");
        mb.Entity<StorefrontChannelItemMapping>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<StorefrontChannelItemMapping>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        mb.Entity<StorefrontChannelItemMapping>().HasIndex(e => new { e.TenantId, e.ConnectionId, e.MenuItemId }).IsUnique();
        mb.Entity<StorefrontChannelItemMapping>().HasIndex(e => new { e.TenantId, e.ConnectionId, e.RemoteProductId }).IsUnique();

        mb.Entity<StorefrontChannelInboundOrder>().ToTable("storefront_channel_inbound_orders");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.Id).HasColumnName("id");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.TenantId).HasColumnName("tenant_id");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.ConnectionId).HasColumnName("connection_id");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.ExternalOrderId).HasColumnName("external_order_id");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.Status).HasColumnName("status");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.LocalOrderId).HasColumnName("local_order_id");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.LastError).HasColumnName("last_error");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.CreatedAt).HasColumnName("created_at");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.UpdatedAt).HasColumnName("updated_at");
        mb.Entity<StorefrontChannelInboundOrder>().Property(e => e.ProcessedAt).HasColumnName("processed_at");
        mb.Entity<StorefrontChannelInboundOrder>().HasIndex(e => new { e.TenantId, e.ConnectionId, e.ExternalOrderId }).IsUnique();

        mb.Entity<Order>().Property(e => e.ExternalChannel).HasColumnName("external_channel");
        mb.Entity<Order>().Property(e => e.ExternalOrderId).HasColumnName("external_order_id");
        mb.Entity<Order>().HasIndex(e => new { e.TenantId, e.VenueId, e.ExternalChannel, e.ExternalOrderId })
            .IsUnique()
            .HasFilter("external_channel IS NOT NULL AND external_order_id IS NOT NULL");

        return mb;
    }
}
