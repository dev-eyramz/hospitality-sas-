using EFCore.NamingConventions;
using HospitalitySaaS.Application.Inventory;
using HospitalitySaaS.Infrastructure.Observability;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class InventoryPostgresFactAttribute : FactAttribute
{
    public InventoryPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("INVENTORY_TEST_CONNECTION_STRING")))
            Skip = "Set INVENTORY_TEST_CONNECTION_STRING to a disposable PostgreSQL database.";
    }
}

[Collection(PostgresIntegrationCollection.Name)]
public sealed class InventoryCountPostgresTests
{
    [InventoryPostgresFact]
    public async Task CountRequiresEveryLineAndCompletedCountCannotBeChanged()
    {
        var connectionString = Environment.GetEnvironmentVariable("INVENTORY_TEST_CONNECTION_STRING")!;
        var tenantId = Guid.NewGuid();
        var venueId = Guid.NewGuid();
        var firstItemId = Guid.NewGuid();
        var secondItemId = Guid.NewGuid();
        var subdomain = $"count-{Guid.NewGuid():N}";

        try
        {
            await using (var connection = new NpgsqlConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var transaction = await connection.BeginTransactionAsync();
                const string seedSql = """
                    INSERT INTO tenants (id, name, subdomain, country_code, currency_code, timezone)
                    VALUES (@tenantId, 'Inventory count test', @subdomain, 'USA', 'USD', 'UTC');
                    INSERT INTO venues (id, tenant_id, name, venue_type)
                    VALUES (@venueId, @tenantId, 'Count test venue', 'Restaurant');
                    INSERT INTO inventory_items
                        (id, tenant_id, venue_id, name, unit, current_quantity, reorder_threshold)
                    VALUES
                        (@firstItemId, @tenantId, @venueId, 'Count item one', 'Each', 6, 0),
                        (@secondItemId, @tenantId, @venueId, 'Count item two', 'Each', 8, 0);
                    """;
                await using var command = new NpgsqlCommand(seedSql, connection, transaction);
                command.Parameters.AddWithValue("tenantId", tenantId);
                command.Parameters.AddWithValue("subdomain", subdomain);
                command.Parameters.AddWithValue("venueId", venueId);
                command.Parameters.AddWithValue("firstItemId", firstItemId);
                command.Parameters.AddWithValue("secondItemId", secondItemId);
                await command.ExecuteNonQueryAsync();
                await transaction.CommitAsync();
            }

            var tenantContext = new TenantContext();
            tenantContext.Set(tenantId, subdomain);
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connectionString)
                .UseSnakeCaseNamingConvention()
                .Options;

            await using (var db = new AppDbContext(options, tenantContext))
            {
                var service = new InventoryService(db, tenantContext, new BusinessMetrics());
                var countId = await service.StartCountAsync(venueId, "PostgreSQL count test", CancellationToken.None);
                Assert.NotNull(countId);

                var firstLine = await service.RecordCountLineAsync(
                    countId.Value, firstItemId, 4m, CancellationToken.None);
                Assert.True(firstLine.Success, firstLine.Error);

                var incomplete = await service.CompleteCountAsync(countId.Value, CancellationToken.None);
                Assert.False(incomplete.Success);
                Assert.Equal("Every inventory count line must be recorded before completion.", incomplete.Error);
                Assert.Equal(6m, await db.InventoryItems.Where(item => item.Id == firstItemId)
                    .Select(item => item.CurrentQuantity).SingleAsync());
                Assert.Equal(0, await db.StockMovements.CountAsync(item =>
                    item.InventoryItemId == firstItemId &&
                    item.MovementType == HospitalitySaaS.Domain.Entities.StockMovementType.Adjusted));

                var secondLine = await service.RecordCountLineAsync(
                    countId.Value, secondItemId, 9m, CancellationToken.None);
                Assert.True(secondLine.Success, secondLine.Error);

                var completed = await service.CompleteCountAsync(countId.Value, CancellationToken.None);
                Assert.True(completed.Success, completed.Error);
                Assert.Equal(2, completed.AdjustedLineCount);
                Assert.Equal(4m, await db.InventoryItems.Where(item => item.Id == firstItemId)
                    .Select(item => item.CurrentQuantity).SingleAsync());
                Assert.Equal(9m, await db.InventoryItems.Where(item => item.Id == secondItemId)
                    .Select(item => item.CurrentQuantity).SingleAsync());
                Assert.Equal(2, await db.StockMovements.CountAsync(item =>
                    (item.InventoryItemId == firstItemId || item.InventoryItemId == secondItemId) &&
                    item.MovementType == HospitalitySaaS.Domain.Entities.StockMovementType.Adjusted));

                var repeatedCompletion = await service.CompleteCountAsync(countId.Value, CancellationToken.None);
                Assert.False(repeatedCompletion.Success);
                Assert.Equal(2, await db.StockMovements.CountAsync(item =>
                    (item.InventoryItemId == firstItemId || item.InventoryItemId == secondItemId) &&
                    item.MovementType == HospitalitySaaS.Domain.Entities.StockMovementType.Adjusted));

                var editAfterCompletion = await service.RecordCountLineAsync(
                    countId.Value, firstItemId, 5m, CancellationToken.None);
                Assert.False(editAfterCompletion.Success);
                Assert.Contains("already", editAfterCompletion.Error);
            }
        }
        finally
        {
            await using var cleanupConnection = new NpgsqlConnection(connectionString);
            await cleanupConnection.OpenAsync();
            await using var cleanupCommand = new NpgsqlCommand(
                "DELETE FROM tenants WHERE id = @tenantId",
                cleanupConnection);
            cleanupCommand.Parameters.AddWithValue("tenantId", tenantId);
            await cleanupCommand.ExecuteNonQueryAsync();
        }
    }
}
