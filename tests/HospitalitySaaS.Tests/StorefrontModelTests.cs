using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class StorefrontModelTests
{
    [Fact]
    public void StageStorefrontEntitiesMapToTheirMigrationTables()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());

        Assert.Equal("customer_recurring_order_templates", db.Model.FindEntityType(typeof(CustomerRecurringOrderTemplate))?.GetTableName());
        Assert.Equal("team_member_invites", db.Model.FindEntityType(typeof(TeamMemberInvite))?.GetTableName());
        Assert.Equal("customer_auth_tokens", db.Model.FindEntityType(typeof(CustomerAuthToken))?.GetTableName());
        Assert.Equal("customer_registration_files", db.Model.FindEntityType(typeof(CustomerRegistrationFile))?.GetTableName());
        Assert.Equal("storefront_settings", db.Model.FindEntityType(typeof(StorefrontSettings))?.GetTableName());
        Assert.Equal("storefront_channel_connections", db.Model.FindEntityType(typeof(StorefrontChannelConnection))?.GetTableName());
        Assert.Equal("storefront_channel_change_reviews", db.Model.FindEntityType(typeof(StorefrontChannelChangeReview))?.GetTableName());
        Assert.Equal("storefront_channel_item_mappings", db.Model.FindEntityType(typeof(StorefrontChannelItemMapping))?.GetTableName());
        Assert.Equal("storefront_channel_inbound_orders", db.Model.FindEntityType(typeof(StorefrontChannelInboundOrder))?.GetTableName());
    }

    [Fact]
    public void CatalogImportsSkusAndStorefrontPolicyFieldsMapToMigrationColumns()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var import = db.Model.FindEntityType(typeof(CatalogImportBatch))!;
        var importTable = StoreObjectIdentifier.Table("catalog_import_batches", null);
        var settings = db.Model.FindEntityType(typeof(StorefrontSettings))!;
        var settingsTable = StoreObjectIdentifier.Table("storefront_settings", null);

        Assert.Equal("jsonb", import.FindProperty(nameof(CatalogImportBatch.RowsJson))?.GetColumnType());
        Assert.Equal("rows_json", import.FindProperty(nameof(CatalogImportBatch.RowsJson))?.GetColumnName(importTable));
        Assert.Equal("preview_json", import.FindProperty(nameof(CatalogImportBatch.PreviewJson))?.GetColumnName(importTable));
        Assert.Equal("sku", db.Model.FindEntityType(typeof(InventoryItem))!
            .FindProperty(nameof(InventoryItem.Sku))?.GetColumnName(StoreObjectIdentifier.Table("inventory_items", null)));
        Assert.Equal("sku", db.Model.FindEntityType(typeof(MenuItem))!
            .FindProperty(nameof(MenuItem.Sku))?.GetColumnName(StoreObjectIdentifier.Table("menu_items", null)));
        Assert.Equal("shop_name", settings.FindProperty(nameof(StorefrontSettings.ShopName))?.GetColumnName(settingsTable));
        Assert.Equal("terms_and_conditions", settings.FindProperty(nameof(StorefrontSettings.TermsAndConditions))?.GetColumnName(settingsTable));
        Assert.Equal("privacy_policy", settings.FindProperty(nameof(StorefrontSettings.PrivacyPolicy))?.GetColumnName(settingsTable));
        Assert.Equal("storefront_slug", settings.FindProperty(nameof(StorefrontSettings.StorefrontSlug))?.GetColumnName(settingsTable));
        Assert.Equal("banner_image_url", settings.FindProperty(nameof(StorefrontSettings.BannerImageUrl))?.GetColumnName(settingsTable));
        Assert.Equal("header_content", settings.FindProperty(nameof(StorefrontSettings.HeaderContent))?.GetColumnName(settingsTable));
        Assert.Equal("footer_content", settings.FindProperty(nameof(StorefrontSettings.FooterContent))?.GetColumnName(settingsTable));
        Assert.Equal("product_transition", settings.FindProperty(nameof(StorefrontSettings.ProductTransition))?.GetColumnName(settingsTable));
        Assert.Equal("jsonb", settings.FindProperty(nameof(StorefrontSettings.PageBuilderJson))?.GetColumnType());
        Assert.Equal("page_builder", settings.FindProperty(nameof(StorefrontSettings.PageBuilderJson))?.GetColumnName(settingsTable));
    }

    [Fact]
    public void EntityCreditTopUpsMapToTheirTenantScopedPaymentTable()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var topUps = db.Model.FindEntityType(typeof(EntityCreditTopUpPayment))!;
        var table = StoreObjectIdentifier.Table("entity_credit_top_up_payments", null);

        Assert.Equal("entity_credit_top_up_payments", topUps.GetTableName());
        Assert.Equal("provider_payment_intent_id",
            topUps.FindProperty(nameof(EntityCreditTopUpPayment.ProviderPaymentIntentId))?.GetColumnName(table));
        Assert.Contains(topUps.GetIndexes(), index =>
            index.IsUnique
            && index.GetFilter() == "provider_payment_intent_id IS NOT NULL"
            && index.Properties.Select(property => property.Name)
                .SequenceEqual([
                    nameof(EntityCreditTopUpPayment.TenantId),
                    nameof(EntityCreditTopUpPayment.Provider),
                    nameof(EntityCreditTopUpPayment.ProviderPaymentIntentId)
                ]));
    }

    [Fact]
    public void EntityContractProposalsStoreJsonTermsAndOnlyAllowOnePendingProposalPerEntity()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var proposals = db.Model.FindEntityType(typeof(EntityContractProposal))!;
        var table = StoreObjectIdentifier.Table("entity_contract_proposals", null);

        Assert.Equal("jsonb", proposals.FindProperty(nameof(EntityContractProposal.TermsJson))?.GetColumnType());
        Assert.Equal("terms_json",
            proposals.FindProperty(nameof(EntityContractProposal.TermsJson))?.GetColumnName(table));
        Assert.Contains(proposals.GetIndexes(), index =>
            index.IsUnique
            && index.GetFilter() == "status = 'PENDING'"
            && index.Properties.Select(property => property.Name)
                .SequenceEqual([
                    nameof(EntityContractProposal.TenantId),
                    nameof(EntityContractProposal.ContractEntityId)
                ]));
    }

    [Fact]
    public void StorefrontChannelReviewUsesJsonSnapshotAndOnlyOnePendingReviewPerItem()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var review = db.Model.FindEntityType(typeof(StorefrontChannelChangeReview))!;
        var table = StoreObjectIdentifier.Table("storefront_channel_change_reviews", null);

        Assert.Equal("jsonb", review.FindProperty(nameof(StorefrontChannelChangeReview.SnapshotJson))?.GetColumnType());
        Assert.Equal("snapshot_json", review.FindProperty(nameof(StorefrontChannelChangeReview.SnapshotJson))?.GetColumnName(table));
        Assert.Contains(review.GetIndexes(), index =>
            index.IsUnique
            && index.GetFilter() == "status = 'pending_review'"
            && index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(StorefrontChannelChangeReview.ConnectionId), nameof(StorefrontChannelChangeReview.MenuItemId)]));
    }

    [Fact]
    public void ChannelOrderReceiptAndExternalOrderFieldsMapForIdempotentImports()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var receipt = db.Model.FindEntityType(typeof(StorefrontChannelInboundOrder))!;
        var receiptTable = StoreObjectIdentifier.Table("storefront_channel_inbound_orders", null);
        var order = db.Model.FindEntityType(typeof(Order))!;
        var orderTable = StoreObjectIdentifier.Table("orders", null);

        Assert.Equal("jsonb", receipt.FindProperty(nameof(StorefrontChannelInboundOrder.PayloadJson))?.GetColumnType());
        Assert.Equal("external_channel", order.FindProperty(nameof(Order.ExternalChannel))?.GetColumnName(orderTable));
        Assert.Equal("external_order_id", order.FindProperty(nameof(Order.ExternalOrderId))?.GetColumnName(orderTable));
        Assert.Contains(order.GetIndexes(), index =>
            index.IsUnique
            && index.GetFilter() == "external_channel IS NOT NULL AND external_order_id IS NOT NULL"
            && index.Properties.Select(property => property.Name)
                .SequenceEqual([
                    nameof(Order.TenantId),
                    nameof(Order.VenueId),
                    nameof(Order.ExternalChannel),
                    nameof(Order.ExternalOrderId)
                ]));
        Assert.Equal("payload_json", receipt.FindProperty(nameof(StorefrontChannelInboundOrder.PayloadJson))?.GetColumnName(receiptTable));
    }

    [Fact]
    public void StorefrontCustomerAttributionUsesTheOrdersMigrationColumn()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var orders = db.Model.FindEntityType(typeof(Order))!;
        var table = StoreObjectIdentifier.Table("orders", null);

        Assert.Equal("customer_account_id", orders.FindProperty(nameof(Order.CustomerAccountId))?.GetColumnName(table));
        Assert.Equal("team_role", db.Model.FindEntityType(typeof(CustomerAccount))!
            .FindProperty(nameof(CustomerAccount.TeamRole))?.GetColumnName(StoreObjectIdentifier.Table("customer_accounts", null)));
        Assert.Equal("email_verified_at", db.Model.FindEntityType(typeof(CustomerAccount))!
            .FindProperty(nameof(CustomerAccount.EmailVerifiedAt))?.GetColumnName(StoreObjectIdentifier.Table("customer_accounts", null)));
        var reservations = db.Model.FindEntityType(typeof(Reservation))!;
        Assert.Equal("customer_account_id",
            reservations.FindProperty(nameof(Reservation.CustomerAccountId))?
                .GetColumnName(StoreObjectIdentifier.Table("reservations", null)));
        Assert.Contains(reservations.GetIndexes(), index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual([
                    nameof(Reservation.TenantId),
                    nameof(Reservation.CustomerAccountId),
                    nameof(Reservation.ReservationTime)
                ]));
    }

    [Fact]
    public void HotelGuestCustomerAccountsAreTenantScopedAndUnique()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var guest = db.Model.FindEntityType(typeof(HotelGuest))!;
        var table = StoreObjectIdentifier.Table("hotel_guests", null);

        Assert.Equal("customer_account_id",
            guest.FindProperty(nameof(HotelGuest.CustomerAccountId))?.GetColumnName(table));
        Assert.Contains(guest.GetIndexes(), index =>
            index.IsUnique &&
            index.GetFilter() == "customer_account_id IS NOT NULL" &&
            index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(HotelGuest.TenantId), nameof(HotelGuest.CustomerAccountId)]));
    }

    [Fact]
    public void CustomerMessagingEntitiesMapToConsentAndCampaignMigrationColumns()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var table = StoreObjectIdentifier.Table("customers", null);

        Assert.Equal("email_marketing_opt_in", db.Model.FindEntityType(typeof(Customer))!
            .FindProperty(nameof(Customer.EmailMarketingOptIn))?.GetColumnName(table));
        Assert.Equal("sms_marketing_consent_at", db.Model.FindEntityType(typeof(Customer))!
            .FindProperty(nameof(Customer.SmsMarketingConsentAt))?.GetColumnName(table));
        Assert.Equal("customer_message_campaigns",
            db.Model.FindEntityType(typeof(CustomerMessageCampaign))?.GetTableName());
        Assert.Equal("customer_message_deliveries",
            db.Model.FindEntityType(typeof(CustomerMessageDelivery))?.GetTableName());
        Assert.Equal("email_marketing_opt_in", db.Model.FindEntityType(typeof(CustomerAccount))!
            .FindProperty(nameof(CustomerAccount.EmailMarketingOptIn))?.GetColumnName(
                StoreObjectIdentifier.Table("customer_accounts", null)));
    }

    [Fact]
    public void CampaignDeliveryIdsCanBeTranslatedByTheEfQueryProvider()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var campaignIds = new List<Guid> { Guid.NewGuid() };

        var sql = db.CustomerMessageDeliveries
            .Where(delivery => campaignIds.Contains(delivery.CampaignId))
            .ToQueryString();

        Assert.Contains("customer_message_deliveries", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StorefrontChannelVenueIdsCanBeTranslatedByTheEfQueryProvider()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var venueIds = new List<Guid> { Guid.NewGuid() };

        var sql = db.StorefrontChannelConnections
            .Where(connection => venueIds.Contains(connection.VenueId) && connection.IsActive)
            .ToQueryString();

        Assert.Contains("storefront_channel_connections", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OutboxContextMapsCustomerCampaignAndConsentRows()
    {
        var options = new DbContextOptionsBuilder<OutboxDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new OutboxDbContext(options);

        Assert.Equal("customer_message_campaigns",
            db.Model.FindEntityType(typeof(CustomerMessageCampaign))?.GetTableName());
        Assert.Null(db.Model.FindEntityType(typeof(CustomerMessageContactState))?.FindPrimaryKey());
    }
}
