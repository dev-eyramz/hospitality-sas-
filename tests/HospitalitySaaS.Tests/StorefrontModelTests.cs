using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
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
    }
}
