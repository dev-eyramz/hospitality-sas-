using HospitalitySaaS.Application.Suppliers;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class SupplierServiceTests
{
    [Fact]
    public async Task CreatePurchaseOrderRejectsNonpositiveQuantityBeforeDatabaseAccess()
    {
        var tenantContext = new TenantContext();
        tenantContext.Set(Guid.NewGuid(), "test");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, tenantContext);
        var service = new SupplierService(db, tenantContext);
        var request = new CreatePurchaseOrderRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            null,
            [new PurchaseOrderLineRequest(Guid.NewGuid(), 0, 1)]);

        var result = await service.CreatePurchaseOrderAsync(request, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(
            "Each line must have an inventory item, a positive quantity, and a nonnegative unit cost.",
            result.Error);
    }
}
