using HospitalitySaaS.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class LocalFileStorageTests
{
    [Fact]
    public async Task SaveAndDeleteRoundTrip()
    {
        var root = Path.Combine(Path.GetTempPath(), "hospitality-saas-tests", Guid.NewGuid().ToString());
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FileStorage:LocalRootPath"] = root,
                ["FileStorage:PublicBaseUrl"] = "/uploads"
            })
            .Build();
        var storage = new LocalFileStorage(config, NullLogger<LocalFileStorage>.Instance);

        await using var content = new MemoryStream("test"u8.ToArray());
        var saved = await storage.SaveAsync("tenant/test.txt", "text/plain", content, CancellationToken.None);

        Assert.True(saved.Success);
        Assert.Equal("/uploads/tenant/test.txt", saved.Url);
        Assert.True(await storage.DeleteAsync(saved.StoragePath!, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(root, "tenant", "test.txt")));

        Directory.Delete(root, true);
    }

    [Fact]
    public async Task RejectsPathTraversalStorageKey()
    {
        var root = Path.Combine(Path.GetTempPath(), "hospitality-saas-tests", Guid.NewGuid().ToString());
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FileStorage:LocalRootPath"] = root
            })
            .Build();
        var storage = new LocalFileStorage(config, NullLogger<LocalFileStorage>.Instance);

        await using var content = new MemoryStream("test"u8.ToArray());
        var saved = await storage.SaveAsync("../../escape.txt", "text/plain", content, CancellationToken.None);

        Assert.False(saved.Success);
        Directory.Delete(root, true);
    }

    [Fact]
    public async Task RejectsSiblingPathThatSharesTheStorageRootPrefix()
    {
        var root = Path.Combine(Path.GetTempPath(), "hospitality-saas-tests", Guid.NewGuid().ToString());
        var siblingPath = root + "-outside";
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FileStorage:LocalRootPath"] = root
            })
            .Build();
        var storage = new LocalFileStorage(config, NullLogger<LocalFileStorage>.Instance);

        await using var content = new MemoryStream("test"u8.ToArray());
        var saved = await storage.SaveAsync($"../{Path.GetFileName(siblingPath)}/file.txt", "text/plain", content, CancellationToken.None);

        Assert.False(saved.Success);
        Assert.False(Directory.Exists(siblingPath));
        Directory.Delete(root, true);
    }
}
