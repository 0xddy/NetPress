using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Data.Plugins;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Themes;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>
/// 插件包共享存储的 EF 实现（<c>plugin_packages</c> 表，多实例共用一份包）：
/// 存进去再列出来与读回来（字节一致）、同 ID 同版本覆盖，然后按版本删与全部删。
/// </summary>
public sealed class PluginPackageStoreTests
{
    private const string PluginA = "acme.packaged";
    private const string PluginB = "acme.other";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 存进去列出来读回来覆盖同版本再按版本删与全部删()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var store = site.HostServices.GetRequiredService<IPluginPackageStore>();
        Assert.IsType<PluginPackageStore>(store);
        var now = factory.Fixture.Clock.GetUtcNow();

        // —— 步骤：存进去、列出来、读回来 ——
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

        // —— 步骤：同 ID 同版本覆盖，内容与元数据都换掉，不多出一行 ——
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

        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            Assert.Equal(3, await db.PluginPackages.CountAsync(Ct));
            Assert.Equal(replacement, await db.PluginPackages.Where(p => p.PluginId == PluginA && p.Version == "1.0.0").Select(static p => p.Content).SingleAsync(Ct));
        }

        // —— 步骤：按版本删与全部删 ——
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

    [Fact]
    public async Task 主题安装代号跨实例确认且换库与恢复备份不会误认卸载()
    {
        const string theme = "shared-theme";
        byte[] first = [1, 2, 3];
        byte[] upgraded = [4, 5, 6];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var store = site.HostServices.GetRequiredService<IPluginPackageStore>();
        var history = Assert.IsAssignableFrom<IThemePackageSyncHistory>(store);
        var other = new PluginPackageStore(site.HostServices.GetRequiredService<IServiceScopeFactory>());
        var now = factory.Fixture.Clock.GetUtcNow();
        var cancellationToken = Ct;

        Assert.Null(await history.ObserveAsync(theme, Sha256(first), Ct));
        await SaveAsync(store, theme, "1.0.0", first, now);
        Assert.Null(await history.ObserveAsync(theme, Sha256(upgraded), Ct));

        // 两个独立实例同时首次确认；锁冲突可重试，任何已返回的有效代号必须一致。
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observations = new[] { ObserveTogetherAsync(history), ObserveTogetherAsync(other) };
        ready.SetResult();
        var observed = await Task.WhenAll(observations);
        var generation = await history.ObserveAsync(theme, Sha256(first), Ct);
        Assert.NotNull(generation);
        Assert.NotEqual(Guid.Empty, generation.Value);
        Assert.All(observed.Where(static id => id.HasValue), id => Assert.Equal(generation, id));
        Assert.Equal(generation, await other.ObserveAsync(theme, Sha256(first), Ct));
        Assert.False(await history.WasRemovedAsync(theme, generation.Value, Ct));

        await using var scope = site.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var live = Assert.IsType<SqliteConnection>(db.Database.GetDbConnection());
        await live.OpenAsync(Ct);
        await using var snapshot = new SqliteConnection("Data Source=:memory:");
        await snapshot.OpenAsync(Ct);
        live.BackupDatabase(snapshot);
        Assert.Single(await db.ThemePackageGenerations.AsNoTracking().Where(g => g.ThemeId == theme && !g.Removed).ToListAsync(Ct));

        await SaveAsync(store, theme, "2.0.0", upgraded, now.AddMinutes(1));
        Assert.Equal(generation, await history.ObserveAsync(theme, Sha256(upgraded), Ct));
        Assert.True(await store.RemoveAsync(theme, "1.0.0", Ct));
        Assert.False(await history.WasRemovedAsync(theme, generation.Value, Ct));

        // 最后一行因版本清理或外部丢失而消失，都没有明确卸载的证据。
        Assert.True(await store.RemoveAsync(theme, "2.0.0", Ct));
        Assert.False(await history.WasRemovedAsync(theme, generation.Value, Ct));
        Assert.False(await store.RemoveAsync(theme, cancellationToken: Ct));
        Assert.False(await history.WasRemovedAsync(theme, generation.Value, Ct));
        await SaveAsync(store, theme, "2.0.0", upgraded, now);
        Assert.Equal(generation, await history.ObserveAsync(theme, Sha256(upgraded), Ct));
        await db.PluginPackages.Where(p => p.PluginId == theme).ExecuteDeleteAsync(Ct);
        Assert.False(await history.WasRemovedAsync(theme, generation.Value, Ct));

        await SaveAsync(store, theme, "2.0.0", upgraded, now);
        Assert.True(await store.RemoveAsync(theme, cancellationToken: Ct));
        Assert.True(await history.WasRemovedAsync(theme, generation.Value, Ct));
        Assert.False(await history.WasRemovedAsync("different-theme", generation.Value, Ct));
        Assert.False(await history.WasRemovedAsync(theme, Guid.NewGuid(), Ct));
        await using var removedSnapshot = new SqliteConnection("Data Source=:memory:");
        await removedSnapshot.OpenAsync(Ct);
        live.BackupDatabase(removedSnapshot);

        await SaveAsync(store, theme, "3.0.0", first, now);
        Assert.False(await history.WasRemovedAsync(theme, generation.Value, Ct));
        var reinstalled = await history.ObserveAsync(theme, Sha256(first), Ct);
        Assert.NotNull(reinstalled);
        Assert.NotEqual(generation, reinstalled);

        // 换到无关数据库，即便同 ID 包曾被卸载，其回执也不属于本次安装。
        await using (var otherFactory = new SiteFactory())
        await using (var otherSite = await otherFactory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct))
        {
            var unrelatedStore = otherSite.HostServices.GetRequiredService<IPluginPackageStore>();
            var unrelatedHistory = Assert.IsAssignableFrom<IThemePackageSyncHistory>(unrelatedStore);
            await SaveAsync(unrelatedStore, theme, "3.0.0", first, now);
            var unrelated = await unrelatedHistory.ObserveAsync(theme, Sha256(first), Ct);
            Assert.NotNull(unrelated);
            Assert.NotEqual(reinstalled, unrelated);
            Assert.True(await unrelatedStore.RemoveAsync(theme, cancellationToken: Ct));
            Assert.False(await unrelatedHistory.WasRemovedAsync(theme, reinstalled.Value, Ct));
        }

        // 旧的已卸载快照只证明旧代；更早的活跃快照连旧代卸载也不能证明。
        removedSnapshot.BackupDatabase(live);
        Assert.True(await history.WasRemovedAsync(theme, generation.Value, Ct));
        Assert.False(await history.WasRemovedAsync(theme, reinstalled.Value, Ct));
        snapshot.BackupDatabase(live);
        Assert.False(await history.WasRemovedAsync(theme, generation.Value, Ct));
        Assert.False(await history.WasRemovedAsync(theme, reinstalled.Value, Ct));
        Assert.Equal(generation, await history.ObserveAsync(theme, Sha256(first), Ct));
        Assert.Equal(200, (await site.SendAsync("/", Ct)).StatusCode);

        async Task<Guid?> ObserveTogetherAsync(IThemePackageSyncHistory observer) => await Task.Run(async () =>
        {
            await ready.Task;
            try
            {
                return await observer.ObserveAsync(theme, Sha256(first), cancellationToken);
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6)
            {
                return null;
            }
            catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 5 or 6 })
            {
                return null;
            }
        }, cancellationToken);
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
