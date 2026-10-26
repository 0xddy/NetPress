using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 多实例的插件包同步：装包时存一份进共享存储、别的节点把缺的包解到自己的安装目录（校验哈希）、
/// 卸载时从存储里删掉、关掉同步或不可变部署时不同步、站点描述版本变大时同步先于重建。
/// </summary>
public sealed class PluginPackageSyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 装的包存进共享存储另一个节点同步下来()
    {
        var root = TestFeed.NewRoot();
        try
        {
            var store = new MemoryPackageStore();
            var package = TestFeed.Package("1.0.0");
            await using var fixture = new ShellFixture();
            await using var one = await SiteAsync(fixture, Path.Combine(root, "one"), store);
            await using var two = await SiteAsync(fixture, Path.Combine(root, "two"), store);

            var install = await InstallAsync(one, package);
            Assert.True(install.Succeeded, Why(install));

            var stored = Assert.Single(await store.ListAsync(Ct));
            Assert.Equal(TestFeed.PluginId, stored.Id);
            Assert.Equal("1.0.0", stored.Version);
            Assert.Equal(TestPackages.Sha256(package), stored.Sha256);
            Assert.Equal(package.Length, stored.Length);
            Assert.Equal("upload", stored.Source);
            Assert.Equal(fixture.Clock.GetUtcNow(), stored.InstalledAt);
            Assert.Null(stored.Signer);

            Assert.Empty(Installer(two).Installed());

            var synced = await Installer(two).SyncAsync(Ct);

            Assert.Equal([$"{TestFeed.PluginId}@1.0.0"], synced);
            var installed = Assert.Single(Installer(two).Installed());
            Assert.Equal(TestFeed.PluginId, installed.Id);
            Assert.Equal("1.0.0", installed.Version);
            Assert.Equal(stored.Sha256, installed.Sha256);
            var directory = Path.Combine(TestFeed.InstallRoot(Path.Combine(root, "two")), TestFeed.PluginId, "1.0.0");
            Assert.Equal(directory, installed.Directory);
            Assert.True(File.Exists(Path.Combine(directory, "install.json")), "没有写安装元数据");
            Assert.True(File.Exists(Path.Combine(directory, "plugin.json")), "清单没有解包");
            Assert.True(File.Exists(Path.Combine(directory, TestPackages.AssemblyFile)), "主程序集没有平铺到版本目录的根");
            Assert.Single(two.Catalog.Find(TestFeed.PluginId));

            Assert.Empty(await Installer(two).SyncAsync(Ct));   // 本地已经有了，不再解一遍

            Assert.True((await Installer(one).UninstallAsync(TestFeed.PluginId, cancellationToken: Ct)).Succeeded);

            Assert.Empty(await store.ListAsync(Ct));
        }
        finally
        {
            TestFeed.Cleanup(root);
        }
    }

    [Fact]
    public async Task 关掉同步或不可变部署或没有共享存储时不同步()
    {
        var root = TestFeed.NewRoot();
        try
        {
            var store = new MemoryPackageStore();
            await using var fixture = new ShellFixture();
            await using var one = await SiteAsync(fixture, Path.Combine(root, "one"), store);
            Assert.True((await InstallAsync(one, TestFeed.Package("1.0.0"))).Succeeded);
            Assert.Single(await store.ListAsync(Ct));

            await using var off = await SiteAsync(fixture, Path.Combine(root, "off"), store, static options => options.SyncPackages = false);
            Assert.Empty(await Installer(off).SyncAsync(Ct));
            Assert.Empty(Installer(off).Installed());

            await using var frozen = await SiteAsync(fixture, Path.Combine(root, "frozen"), store, static options => options.AllowRuntimeInstall = false);
            Assert.Empty(await Installer(frozen).SyncAsync(Ct));
            Assert.Empty(Installer(frozen).Installed());

            await using var alone = await TestFeed.CreateSiteAsync(fixture, Path.Combine(root, "alone"));
            Assert.Empty(await Installer(alone).SyncAsync(Ct));
            Assert.Empty(Installer(alone).Installed());
        }
        finally
        {
            TestFeed.Cleanup(root);
        }
    }

    [Fact]
    public async Task 共享存储里的主题包行插件同步跳过()
    {
        // 主题包与插件包共用 plugin_packages：主题 ID 不带点，不是合法插件 ID，插件同步既不装它也不报失败
        var root = TestFeed.NewRoot();
        try
        {
            var store = new MemoryPackageStore();
            var sink = new LogSink();
            await using var fixture = new ShellFixture();
            await using var one = await SiteAsync(fixture, Path.Combine(root, "one"), store);
            Assert.True((await InstallAsync(one, TestFeed.Package("1.0.0"))).Succeeded);
            var theme = TestPackages.BuildRaw([("theme.json", System.Text.Encoding.UTF8.GetBytes("""{ "id": "aurora", "name": "Aurora", "version": "2.0.0" }"""))]);
            using (var content = new MemoryStream(theme))
            {
                await store.SaveAsync(new StoredPackageInfo("aurora", "2.0.0", TestPackages.Sha256(theme), "upload", null, null, fixture.Clock.GetUtcNow(), theme.Length), content, Ct);
            }

            await using var two = await TestFeed.CreateSiteAsync(fixture, Path.Combine(root, "two"), hostServices: services => services.AddSingleton<IPluginPackageStore>(store).AddLogSink(sink));

            var synced = await Installer(two).SyncAsync(Ct);

            Assert.Equal([$"{TestFeed.PluginId}@1.0.0"], synced);
            Assert.Equal([TestFeed.PluginId], Installer(two).Installed().Select(static p => p.Id));
            Assert.False(Directory.Exists(Path.Combine(TestFeed.InstallRoot(Path.Combine(root, "two")), "aurora")));
            Assert.DoesNotContain(sink.Entries, static e => e.Message.Contains("aurora", StringComparison.Ordinal));
        }
        finally
        {
            TestFeed.Cleanup(root);
        }
    }

    [Fact]
    public async Task 描述版本变大时先同步包再重建()
    {
        var root = TestFeed.NewRoot();
        try
        {
            var store = new MemoryPackageStore();
            await using var fixture = new ShellFixture();
            await using var one = await SiteAsync(fixture, Path.Combine(root, "one"), store);
            await using var two = await SiteAsync(fixture, Path.Combine(root, "two"), store);
            Assert.True((await InstallAsync(one, TestFeed.Package("1.0.0"))).Succeeded);
            using var watcher = new ShellDescriptorWatcher(two.ShellHost, Options.Create(new ShellOptions()), NullLogger<ShellDescriptorWatcher>.Instance, fixture.Clock, two.Store, Installer(two));

            // 别的节点装了包并启用：本节点的描述版本变大，重建之前要先把包同步下来
            var next = two.Shell.Descriptor with
            {
                Version = two.Shell.Descriptor.Version + 1,
                Plugins = [.. two.Shell.Descriptor.Plugins, new PluginRef(TestFeed.PluginId, SemanticVersion.Parse("1.0.0"))],
            };
            await two.Store.SaveAsync(next, Ct);

            Assert.True(await watcher.CheckAsync(Ct));

            Assert.Equal(2, two.Shell.Descriptor.Version);
            Assert.Contains(TestFeed.PluginId, two.Shell.Plugins.Select(static p => p.Context.Id));
            Assert.Single(Installer(two).Installed());
        }
        finally
        {
            TestFeed.Cleanup(root);
        }
    }

    private static Task<TestSite> SiteAsync(ShellFixture fixture, string root, IPluginPackageStore store, Action<PluginOptions>? configure = null) =>
        TestFeed.CreateSiteAsync(fixture, root, configure, services => services.AddSingleton(store));

    private static async Task<PluginInstallResult> InstallAsync(TestSite site, byte[] package)
    {
        using var stream = new MemoryStream(package);
        return await Installer(site).InstallAsync(stream, null, Ct);
    }

    private static IPluginInstaller Installer(TestSite site) => site.HostServices.GetRequiredService<IPluginInstaller>();

    private static string Why(PluginInstallResult result) => string.Join("；", result.Findings.Select(static f => $"{f.Severity} {f.Code}：{f.Message}"));

    /// <summary>内存里的共享包存储：两个站点共用一个实例就相当于两个节点共用一张表。</summary>
    private sealed class MemoryPackageStore : IPluginPackageStore
    {
        private readonly Dictionary<string, (StoredPackageInfo Info, byte[] Content)> _packages = new(StringComparer.Ordinal);
        private readonly Lock _lock = new();

        public Task<IReadOnlyList<StoredPackageInfo>> ListAsync(CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                return Task.FromResult<IReadOnlyList<StoredPackageInfo>>(
                    [.. _packages.Values.Select(static p => p.Info).OrderBy(static i => i.Id, StringComparer.Ordinal).ThenBy(static i => i.Version, StringComparer.Ordinal)]);
            }
        }

        public Task<Stream?> OpenAsync(string pluginId, string version, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                return Task.FromResult<Stream?>(_packages.TryGetValue(Key(pluginId, version), out var found) ? new MemoryStream(found.Content, writable: false) : null);
            }
        }

        public async Task SaveAsync(StoredPackageInfo info, Stream content, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(info);
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            var bytes = buffer.ToArray();
            lock (_lock)
            {
                _packages[Key(info.Id, info.Version)] = (info with { Length = bytes.LongLength }, bytes);
            }
        }

        public Task<bool> RemoveAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                List<string> keys = version is null
                    ? [.. _packages.Keys.Where(k => k.StartsWith(pluginId + "@", StringComparison.Ordinal))]
                    : [Key(pluginId, version)];
                var removed = false;
                foreach (var key in keys)
                {
                    removed |= _packages.Remove(key);
                }

                return Task.FromResult(removed);
            }
        }

        private static string Key(string pluginId, string version) => pluginId + "@" + version;
    }
}
