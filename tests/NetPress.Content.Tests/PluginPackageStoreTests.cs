using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Data.Plugins;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>
/// 插件包共享存储的 EF 实现（<c>plugin_packages</c> 表，多实例共用一份包）：
/// 存进去再列出来与读回来（字节一致）、同 ID 同版本覆盖、按版本删与全部删。
/// </summary>
public sealed class PluginPackageStoreTests
{
    private const string PluginA = "acme.packaged";
    private const string PluginB = "acme.other";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 存进去列出来读回来并覆盖同版本()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var store = site.HostServices.GetRequiredService<IPluginPackageStore>();
        Assert.IsType<PluginPackageStore>(store);
        var now = factory.Fixture.Clock.GetUtcNow();

        Assert.Empty(await store.ListAsync(Ct));
        Assert.Null(await store.OpenAsync(PluginA, "1.0.0", Ct));

        byte[] first = [1, 2, 3, 4];
        await SaveAsync(store, PluginA, "1.0.0", first, now, signer: "CN=测试签名");
        await SaveAsync(store, PluginA, "1.1.0", [5, 6], now);
        await SaveAsync(store, PluginB, "1.0.0", [7], now);

        var all = await store.ListAsync(Ct);

        Assert.Equal([$"{PluginB}@1.0.0", $"{PluginA}@1.0.0", $"{PluginA}@1.1.0"], all.Select(static p => $"{p.Id}@{p.Version}"));
        var stored = all.Single(static p => p.Id == PluginA && p.Version == "1.0.0");
        Assert.Equal(Sha256(first), stored.Sha256);
        Assert.Equal("upload", stored.Source);
        Assert.Equal("CN=测试签名", stored.Signer);
        Assert.Equal("指纹", stored.Fingerprint);
        Assert.Equal(first.Length, stored.Length);
        Assert.Equal(now, stored.InstalledAt);

        Assert.Equal(first, await ReadAsync(store, PluginA, "1.0.0"));
        Assert.Equal([5, 6], await ReadAsync(store, PluginA, "1.1.0"));

        // 同 ID 同版本覆盖：内容与元数据都换掉，不多出一行
        byte[] replacement = [9, 9, 9, 9, 9, 9];
        var later = now.AddMinutes(5);
        await SaveAsync(store, PluginA, "1.0.0", replacement, later, source: "local");

        Assert.Equal(3, (await store.ListAsync(Ct)).Count);
        var again = (await store.ListAsync(Ct)).Single(static p => p.Id == PluginA && p.Version == "1.0.0");
        Assert.Equal(Sha256(replacement), again.Sha256);
        Assert.Equal("local", again.Source);
        Assert.Equal(replacement.Length, again.Length);
        Assert.Equal(later, again.InstalledAt);
        Assert.Equal(replacement, await ReadAsync(store, PluginA, "1.0.0"));

        await using var scope = site.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        Assert.Equal(3, await db.PluginPackages.CountAsync(Ct));
        Assert.Equal(replacement, await db.PluginPackages.Where(p => p.PluginId == PluginA && p.Version == "1.0.0").Select(static p => p.Content).SingleAsync(Ct));
    }

    [Fact]
    public async Task 按版本删与全部删()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var store = site.HostServices.GetRequiredService<IPluginPackageStore>();
        var now = factory.Fixture.Clock.GetUtcNow();
        await SaveAsync(store, PluginA, "1.0.0", [1], now);
        await SaveAsync(store, PluginA, "1.1.0", [2], now);
        await SaveAsync(store, PluginB, "1.0.0", [3], now);

        Assert.False(await store.RemoveAsync(PluginA, "9.9.9", Ct));
        Assert.True(await store.RemoveAsync(PluginA, "1.0.0", Ct));

        Assert.Equal([$"{PluginB}@1.0.0", $"{PluginA}@1.1.0"], (await store.ListAsync(Ct)).Select(static p => $"{p.Id}@{p.Version}"));
        Assert.Null(await store.OpenAsync(PluginA, "1.0.0", Ct));

        Assert.True(await store.RemoveAsync(PluginA, cancellationToken: Ct));

        var remaining = Assert.Single(await store.ListAsync(Ct));
        Assert.Equal(PluginB, remaining.Id);
        Assert.Equal("1.0.0", remaining.Version);
        Assert.False(await store.RemoveAsync(PluginA, cancellationToken: Ct));

        await Assert.ThrowsAsync<ArgumentException>(() => store.RemoveAsync(" ", null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.OpenAsync(PluginA, "", Ct));
    }

    private static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static async Task SaveAsync(IPluginPackageStore store, string pluginId, string version, byte[] content, DateTimeOffset installedAt, string source = "upload", string? signer = null)
    {
        using var stream = new MemoryStream(content);
        var info = new StoredPackageInfo(pluginId, version, Sha256(content), source, signer, signer is null ? null : "指纹", installedAt, content.LongLength);
        await store.SaveAsync(info, stream, Ct);
    }

    private static async Task<byte[]> ReadAsync(IPluginPackageStore store, string pluginId, string version)
    {
        await using var content = await store.OpenAsync(pluginId, version, Ct);
        Assert.NotNull(content);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, Ct);
        return buffer.ToArray();
    }
}
