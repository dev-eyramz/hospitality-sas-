using System.ComponentModel.DataAnnotations;
using System.Reflection;
using HospitalitySaaS.Api.Controllers;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using HospitalitySaaS.Application.Storefront;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class StorefrontMarketplaceTests
{
    [Theory]
    [InlineData("Bad Name")]
    [InlineData("terms")]
    [InlineData("two--hyphens")]
    public async Task StorefrontSettingsRejectInvalidOrReservedSlugs(string slug)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        await using var db = new AppDbContext(options, new TenantContext());
        var service = new StorefrontSettingsService(db, new TenantContext());

        var result = await service.UpsertAsync(
            StorefrontSettingsService.Defaults with { StorefrontSlug = slug },
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Storefront slug", result.Error);
    }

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

    [Fact]
    public void CustomerStorefrontTenantQueryTakesPrecedenceOverHostAndHeader()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/storefront/menu";
        context.Request.Host = new HostString("intimr.up.railway.app");
        context.Request.QueryString = new QueryString("?tenant=cbm");
        context.Request.Headers["X-Tenant-ID"] = Guid.NewGuid().ToString();

        Assert.Equal("cbm", TenantResolutionMiddleware.ResolveLookupKey(context));
    }

    [Fact]
    public void StorefrontMenuRatingFilterTranslatesWithListParameter()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        using var db = new AppDbContext(options, new TenantContext());
        var menuItemIds = new List<Guid> { Guid.NewGuid() };

        var sql = db.MenuItems.AsNoTracking()
            .Where(item => menuItemIds.Contains(item.Id))
            .ToQueryString();

        Assert.Contains("WHERE", sql.ToUpperInvariant());
    }

    [Fact]
    public void ApiRecordValidationAttributesAreOnConstructorParameters()
    {
        var roleParameter = typeof(CreateManualUserDto).GetConstructors().Single()
            .GetParameters().Single(parameter => parameter.Name == "OperationalRoleKey");
        var longitudeParameter = typeof(DeliveryAddressDto).GetConstructors().Single()
            .GetParameters().Single(parameter => parameter.Name == "Longitude");

        Assert.NotNull(roleParameter.GetCustomAttribute<RequiredAttribute>());
        Assert.NotNull(longitudeParameter.GetCustomAttribute<RangeAttribute>());
    }

    [Fact]
    public void CustomerStorefrontDoesNotAcceptTenantHeaderWithoutTenantQuery()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/storefront/menu";
        context.Request.Host = new HostString("localhost");
        context.Request.Headers["X-Tenant-ID"] = Guid.NewGuid().ToString();

        Assert.Null(TenantResolutionMiddleware.ResolveLookupKey(context));
    }

    [Fact]
    public void PublicStorefrontSettingsReadAcceptsTenantQuery()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/storefront/settings";
        context.Request.Method = HttpMethods.Get;
        context.Request.QueryString = new QueryString("?tenant=cbm");

        Assert.Equal("cbm", TenantResolutionMiddleware.ResolveLookupKey(context));
    }

    [Fact]
    public void StaffStorefrontRouteStillUsesTenantHeader()
    {
        var tenantId = Guid.NewGuid().ToString();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/storefront/settings";
        context.Request.Method = HttpMethods.Put;
        context.Request.QueryString = new QueryString("?tenant=customer-tenant");
        context.Request.Headers["X-Tenant-ID"] = tenantId;

        Assert.Equal(tenantId, TenantResolutionMiddleware.ResolveLookupKey(context));
    }

    [Fact]
    public async Task PlatformAdminAuthBypassesTenantLookupOnRailwayHost()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=not_used;Username=not_used;Password=not_used")
            .Options;
        var tenantContext = new TenantContext();
        await using var db = new AppDbContext(options, tenantContext);
        using var cache = new MemoryCache(new MemoryCacheOptions());

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/platform-admin/auth/bootstrap";
        context.Request.Host = new HostString("intimar.up.railway.app");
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
