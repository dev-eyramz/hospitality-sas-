using HospitalitySaaS.Application.Storefront;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class TeamBudgetAllocationTests
{
    [Fact]
    public void MemberBudgetsMustExactlyMatchTheGroupBudget()
    {
        var allocations = new[]
        {
            new TeamMemberBudgetAllocation(Guid.NewGuid(), 35m, 10, "WEEKLY"),
            new TeamMemberBudgetAllocation(Guid.NewGuid(), 65m, 15, "WEEKLY"),
        };

        Assert.Null(TeamOrderService.ValidateBudgetAllocations(100m, allocations));
        Assert.Contains("total exactly 100.01", TeamOrderService.ValidateBudgetAllocations(100.01m, allocations));
        Assert.Contains("total exactly 99.00", TeamOrderService.ValidateBudgetAllocations(99m, allocations));
    }

    [Fact]
    public void AllocationsRejectDuplicateMembersAndMissingMealLimits()
    {
        var accountId = Guid.NewGuid();

        Assert.Contains("only appear once", TeamOrderService.ValidateBudgetAllocations(20m,
        [
            new TeamMemberBudgetAllocation(accountId, 10m, 4, "MONTHLY"),
            new TeamMemberBudgetAllocation(accountId, 10m, 4, "MONTHLY"),
        ]));

        Assert.Contains("positive meal count", TeamOrderService.ValidateBudgetAllocations(20m,
        [
            new TeamMemberBudgetAllocation(accountId, 20m, 0, "MONTHLY"),
        ]));

        Assert.Contains("two-decimal budget", TeamOrderService.ValidateBudgetAllocations(20m,
        [
            new TeamMemberBudgetAllocation(accountId, 20.001m, 4, "MONTHLY"),
        ]));
    }

    [Fact]
    public void TeamMealRequestsAndCountAllocationsMapToTheirMigrationColumns()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var requests = db.Model.FindEntityType(typeof(TeamMealOrderRequest))!;
        var requestTable = StoreObjectIdentifier.Table("team_meal_order_requests", null);
        var members = db.Model.FindEntityType(typeof(EntityMember))!;
        var memberTable = StoreObjectIdentifier.Table("entity_members", null);
        var orders = db.Model.FindEntityType(typeof(MealOrder))!;
        var orderTable = StoreObjectIdentifier.Table("meal_orders", null);

        Assert.Equal("team_meal_order_requests", requests.GetTableName());
        Assert.Equal("personal_meal_count_limit",
            members.FindProperty(nameof(EntityMember.PersonalMealCountLimit))?.GetColumnName(memberTable));
        Assert.Equal("team_order_request_id",
            orders.FindProperty(nameof(MealOrder.TeamOrderRequestId))?.GetColumnName(orderTable));
        Assert.Contains(orders.GetIndexes(), index => index.IsUnique
            && index.GetFilter() == "team_order_request_id IS NOT NULL"
            && index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(MealOrder.TeamOrderRequestId)]));
    }
}
