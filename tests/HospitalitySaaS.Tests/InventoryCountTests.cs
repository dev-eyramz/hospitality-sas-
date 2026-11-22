using HospitalitySaaS.Application.Inventory;
using HospitalitySaaS.Infrastructure.Observability;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class InventoryCountTests
{
    [Fact]
    public async Task RecordCountLineRejectsNegativeQuantityWithoutDatabaseAccess()
    {
        var tenantContext = new TenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, tenantContext);
        var service = new InventoryService(db, tenantContext, new BusinessMetrics());

        var result = await service.RecordCountLineAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            -1,
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("Counted quantity cannot be negative.", result.Error);
        Assert.False(result.NotFound);
    }
}
