using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class StorefrontMarketplaceTests
{
    [Fact]
    public async Task MarketplaceDirectoryIgnoresHostAndTenantHeader()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        var tenantContext = new TenantContext();
        await using var db = new AppDbContext(options, tenantContext);
        using var cache = new MemoryCache(new MemoryCacheOptions());

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/marketplace/storefronts";
        context.Request.Host = new HostString("another-tenant.hospitality-sas.com");
        context.Request.Headers["X-Tenant-ID"] = Guid.NewGuid().ToString();
        var nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<TenantResolutionMiddleware>.Instance);

        await middleware.InvokeAsync(context, tenantContext, db, cache);

        Assert.True(nextCalled);
        Assert.Null(tenantContext.TenantId);
    }
}
