using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Tests.Plugins;
using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>
/// 换描述的公共一步（<see cref="ShellSwitch"/>）：保存后生效、构建或保存失败保留旧 Shell、保存冲突时接收存储里更新的描述；
/// 插件更新撞上冲突返回 <c>conflict</c> 而不是抛异常；按主题丢预览、带附加插件的预览；引导与轮询依次跑包同步器（插件在前、同一实例只跑一次）。
/// </summary>
public sealed class ShellSwitchTests
{
    private static readonly string Beta = TestPlugin.IdOf<BetaPlugin>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 保存后生效_构建失败不动_冲突接收新版本_存储落后保留旧Shell()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture);
        var start = site.Shell.Descriptor;

        // —— 步骤：生效并保存 ——
        var applied = await ShellSwitch.ApplyAsync(site.ShellHost, site.Store, start with { Version = start.Version + 1, Theme = "next" }, Ct);

        Assert.Equal(ShellChangeKind.Applied, applied.Kind);
        Assert.Equal(start.Version + 1, applied.Version);
        Assert.Equal("next", site.Store.Current!.Theme);
        Assert.Equal("next", site.Shell.Descriptor.Theme);

        // —— 步骤：构建失败时描述不动 ——
        var broken = site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Plugins = [.. site.Shell.Descriptor.Plugins, new PluginRef("acme.nope", SemanticVersion.Parse("1.0.0"))] };
        var failed = await ShellSwitch.ApplyAsync(site.ShellHost, site.Store, broken, Ct);

        Assert.Equal(ShellChangeKind.BuildFailed, failed.Kind);
        Assert.Equal(start.Version + 1, failed.Version);
        Assert.NotNull(failed.Step);
        Assert.Equal(start.Version + 1, site.Store.Current!.Version);
        Assert.Equal(start.Version + 1, site.Shell.Descriptor.Version);

        // —— 步骤：别的节点先存了下一个版本（启用了 Beta）；本节点还没轮询到，又基于旧版本改了主题：换回别人存的 ——
        var current = site.Shell.Descriptor;
        var theirs = site.DescriptorFor([typeof(AlphaPlugin), typeof(BetaPlugin)], version: current.Version + 1) with { Theme = "theirs" };
        await site.Store.SaveAsync(theirs, Ct);

        var conflict = await ShellSwitch.ApplyAsync(site.ShellHost, site.Store, current with { Version = current.Version + 1, Theme = "mine" }, Ct);

        Assert.Equal(ShellChangeKind.Conflict, conflict.Kind);
        Assert.False(conflict.Succeeded);
        Assert.Equal(theirs.Version, conflict.Version);
        Assert.Equal("theirs", conflict.Descriptor!.Theme);
        Assert.Equal("theirs", site.Shell.Descriptor.Theme);
        Assert.Contains(site.Shell.Plugins, static p => p.Context.Id == Beta);
        Assert.Equal("theirs", site.Store.Current!.Theme);

        // —— 步骤：存储里什么都没有（期望版本 1），本节点要存 2：候选不生效 ——
        await using var behind = await fixture.CreateSiteAsync([typeof(AlphaPlugin)], cancellationToken: Ct);
        var original = behind.Shell;
        var next = behind.Shell.Descriptor with { Version = behind.Shell.Descriptor.Version + 1, Theme = "mine" };

        var stale = await ShellSwitch.ApplyAsync(behind.ShellHost, behind.Store, next, Ct);

        Assert.Equal(ShellChangeKind.Conflict, stale.Kind);
        Assert.Equal(original.Descriptor.Version, stale.Version);
        Assert.Same(original.Descriptor, stale.Descriptor);
        Assert.Same(original, behind.Shell);
        Assert.False(original.IsRetired);
        Assert.Null(behind.Store.Current);
    }

    [Fact]
    public async Task 保存失败候选不接流量_保存期间取消仍完成发布_并发变更只激活胜者()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture);
        var original = site.Shell;
        var next = original.Descriptor with { Version = original.Descriptor.Version + 1, Theme = "saved-first" };
        var changes = 0;
        site.ShellHost.Changed += (_, _) => changes++;
        var failing = new ObservedStore(site.Store, (_, _) =>
        {
            Assert.Same(original, site.Shell);
            Assert.False(original.IsRetired);
            throw new IOException("描述写入失败");
        });

        await Assert.ThrowsAsync<IOException>(() => ShellSwitch.ApplyAsync(site.ShellHost, failing, next, Ct));
        Assert.Same(original, site.Shell);
        Assert.Equal(original.Descriptor.Version, site.Store.Current!.Version);
        Assert.Equal(0, changes);

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var saving = new ObservedStore(site.Store, async (descriptor, token) =>
        {
            Assert.Same(original, site.Shell);
            Assert.False(token.CanBeCanceled);
            await site.Store.SaveAsync(descriptor, token);
            cancellation.Cancel();
        });
        Assert.True((await ShellSwitch.ApplyAsync(site.ShellHost, saving, next, cancellation.Token)).Succeeded);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal("saved-first", site.Shell.Descriptor.Theme);
        Assert.Equal(site.Store.Current, site.Shell.Descriptor);
        Assert.Equal(1, changes);

        var version = site.Shell.Descriptor.Version + 1;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new ObservedStore(site.Store, async (descriptor, token) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(Ct);
            await site.Store.SaveAsync(descriptor, token);
        });
        var winner = ShellSwitch.ApplyAsync(site.ShellHost, blocked, next with { Version = version, Theme = "winner" }, Ct);
        await entered.Task.WaitAsync(Ct);
        var loser = ShellSwitch.ApplyAsync(site.ShellHost, site.Store, next with { Version = version, Theme = "loser" }, Ct);
        var broken = ShellSwitch.ApplyAsync(site.ShellHost, site.Store,
            next with { Version = version, Plugins = [new PluginRef("acme.nope", SemanticVersion.Parse("1.0.0"))] }, Ct);
        release.SetResult();
        Assert.True((await winner).Succeeded);
        Assert.Equal(ShellChangeKind.Conflict, (await loser).Kind);
        var failed = await broken;
        Assert.Equal(ShellChangeKind.BuildFailed, failed.Kind);
        Assert.Equal(version, failed.Version);
        Assert.Equal("winner", site.Shell.Descriptor.Theme);
        Assert.Equal("winner", site.Store.Current!.Theme);
        Assert.Equal(2, changes);
    }

    private sealed class ObservedStore(IShellDescriptorStore inner, Func<ShellDescriptor, CancellationToken, Task> save) : IShellDescriptorStore
    {
        public Task<ShellDescriptor?> LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);
        public Task<long?> GetVersionAsync(CancellationToken cancellationToken = default) => inner.GetVersionAsync(cancellationToken);
        public Task SaveAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default) => save(descriptor, cancellationToken);
    }

    [Fact]
    public async Task 插件更新撞上描述冲突返回conflict而不是抛异常()
    {
        var root = TestFeed.NewRoot();
        try
        {
            var feed = TestFeed.WriteFeed(root, "1.0.0", "1.1.0");
            await using var fixture = new ShellFixture();
            await using var site = await TestFeed.CreateSiteAsync(fixture, root, options => options.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed }));
            var installer = site.HostServices.GetRequiredService<IPluginInstaller>();
            Assert.True((await installer.InstallAsync(TestFeed.PluginId, "1.0.0", cancellationToken: Ct)).Succeeded);
            await TestFeed.EnableAsync(site, TestFeed.PluginId, "1.0.0");

            // 别的节点抢先存了下一版描述（内容同本节点，只是主题不同）
            var theirs = site.Store.Current! with { Version = site.Store.Current.Version + 1, Theme = "theirs" };
            await site.Store.SaveAsync(theirs, Ct);

            var result = await site.HostServices.GetRequiredService<IPluginUpdater>().UpdateAsync(TestFeed.PluginId, cancellationToken: Ct);

            Assert.False(result.Succeeded);
            Assert.Equal("conflict", result.Code);
            Assert.Equal("1.0.0", TestFeed.EnabledVersion(site, TestFeed.PluginId));
            Assert.Equal("theirs", site.Shell.Descriptor.Theme);
            Assert.Equal(theirs.Version, site.Store.Current!.Version);
        }
        finally
        {
            TestFeed.Cleanup(root);
        }
    }

    [Fact]
    public async Task 按主题丢预览附加插件进缓存键_引导与轮询依次跑包同步器插件在前只跑一次()
    {
        await using var fixture = new ShellFixture();

        // —— 步骤：按主题丢预览，附加插件进缓存键 ——
        await using var previewing = await fixture.CreateSiteAsync(
            [typeof(AlphaPlugin)],
            configure: kernel => kernel.AddPluginSource(new TypePluginSource([TestPlugin.Of<BetaPlugin>()])),
            cancellationToken: Ct);
        var host = previewing.ShellHost;
        var beta = new PluginRef(Beta, SemanticVersion.Parse("1.0.0"));

        var a = await host.GetPreviewAsync("theme-a", Ct);
        var b = await host.GetPreviewAsync("theme-b", Ct);
        var aWithBeta = await host.GetPreviewAsync("theme-a", [beta], Ct);

        Assert.Equal(3, host.PreviewCount);
        Assert.NotSame(a, aWithBeta);
        Assert.Same(aWithBeta, await host.GetPreviewAsync("theme-a", [beta], Ct));
        Assert.Same(a, await host.GetPreviewAsync("theme-a", [], Ct));
        Assert.Contains(aWithBeta.Plugins, static p => p.Context.Id == Beta);
        Assert.DoesNotContain(a.Plugins, static p => p.Context.Id == Beta);
        Assert.Equal("theme-a", aWithBeta.Descriptor.Theme);

        Assert.Equal(2, host.DropPreviews("theme-a"));

        Assert.Equal(1, host.PreviewCount);
        Assert.Same(b, await host.GetPreviewAsync("theme-b", Ct));
        Assert.NotSame(a, await host.GetPreviewAsync("theme-a", Ct));
        Assert.Equal(0, host.DropPreviews("theme-c"));

        // —— 步骤：同步器列表里插件安装器排在后面、而且和旧参数位是同一个实例：仍然插件在前、只跑一次 ——
        await using var site = await SiteAsync(fixture);
        var calls = new List<string>();
        var installer = new RecordingInstaller(calls);
        var themes = new RecordingSynchronizer("themes", calls);

        using var watcher = new ShellDescriptorWatcher(site.ShellHost, Options.Create(new ShellOptions()), NullLogger<ShellDescriptorWatcher>.Instance, fixture.Clock, site.Store, installer, [themes, installer]);
        await site.Store.SaveAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1 }, Ct);

        Assert.True(await watcher.CheckAsync(Ct));
        Assert.Equal(["plugins", "themes"], calls);

        calls.Clear();
        var bootstrapper = new ShellBootstrapper(site.ShellHost, NullLogger<ShellBootstrapper>.Instance, site.Store, installer: null, synchronizers: [themes, installer]);
        await bootstrapper.StartAsync(Ct);
        Assert.Equal(["plugins", "themes"], calls);

        // —— 步骤：宿主容器里插件安装器本身就登记成了同步器 ——
        Assert.Contains(site.HostServices.GetServices<NetPress.Kernel.Packages.IPackageSynchronizer>(), s => ReferenceEquals(s, site.HostServices.GetRequiredService<IPluginInstaller>()));

        // —— 步骤：同版本 SHA 变化后首次 ReloadIfCurrentAsync 失败且下次同步返回空时，_pendingActiveReload 持续重试直到收敛 ——
        var tokenStore = new ControlledTokenPackageStore { PluginToken = "tok-1" };
        var failBuild = false;
        await using var retrySite = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: kernel =>
            {
                kernel.AddPluginSource(new TypePluginSource([TestPlugin.Of<BetaPlugin>()]));
                kernel.AddShellServices((_, _) =>
                {
                    if (failBuild)
                    {
                        throw new InvalidOperationException("模拟 Watcher 重建构建失败");
                    }
                });
            },
            hostServices: services => services.AddSingleton<IShellDescriptorStore, InMemoryShellDescriptorStore>(),
            cancellationToken: Ct);
        // 用可控同步器验证：tok-1 建立基线 → tok-2 第一次同步返回 beta 但构建失败 → 第二次同步返回 [] 仍触发重试并收敛
        await retrySite.Store.SaveAsync(retrySite.Shell.Descriptor, Ct);
        var retryBetaSync = new QueueSync(Beta + "@1.0.0");
        using var retryWatcher = new ShellDescriptorWatcher(
            retrySite.ShellHost,
            Options.Create(new ShellOptions()),
            NullLogger<ShellDescriptorWatcher>.Instance,
            fixture.Clock,
            retrySite.Store,
            installer: null,
            [retryBetaSync],
            tokenStore);
        // 基线：tok-1 尚未加载过，初始化基线不触发重建
        Assert.False(await retryWatcher.CheckAsync(Ct));
        Assert.Equal(1, retryBetaSync.Calls);

        // 启用 Beta 并切到 tok-2（模拟同版 SHA 变更）；第一次构建失败使 ReloadIfCurrentAsync 返回 BuildFailed
        var withBeta = retrySite.Shell.Descriptor with
        {
            Version = retrySite.Shell.Descriptor.Version + 1,
            Plugins = [.. retrySite.Shell.Descriptor.Plugins, beta],
        };
        Assert.True((await retrySite.ShellHost.ReloadAsync(withBeta, Ct)).Succeeded);
        await retrySite.Store.SaveAsync(withBeta, Ct);

        failBuild = true;
        tokenStore.PluginToken = "tok-2";
        Assert.False(await retryWatcher.CheckAsync(Ct));
        Assert.Equal(2, retryBetaSync.Calls);

        // 下次同步返回 []，但因 _pendingActiveReload 仍在，解除构建失败后立即完成收敛；再查一次则不再重复重建
        failBuild = false;
        Assert.True(await retryWatcher.CheckAsync(Ct));
        Assert.Equal(3, retryBetaSync.Calls);
        Assert.False(await retryWatcher.CheckAsync(Ct));

        // —— 步骤：ReloadIfCurrentAsync 对过时 Shell 与 SafeMode 必须返回 Skipped ——
        var beforeReload = retrySite.Shell;
        Assert.True((await retrySite.ShellHost.ReloadAsync(beforeReload.Descriptor with { Version = beforeReload.Descriptor.Version + 1 }, Ct)).Succeeded);
        var staleReload = await retrySite.ShellHost.ReloadIfCurrentAsync(beforeReload, Ct);
        Assert.True(staleReload.Succeeded);
        Assert.True(staleReload.Skipped);

        var brokenSafe = retrySite.Shell.Descriptor with
        {
            Version = retrySite.Shell.Descriptor.Version + 1,
            Plugins = [new PluginRef("acme.missing-for-safemode", SemanticVersion.Parse("1.0.0"))],
        };
        await retrySite.ShellHost.BootAsync(brokenSafe, Ct);
        Assert.True(retrySite.Shell.IsSafeMode);
        var safeSkipped = await retrySite.ShellHost.ReloadIfCurrentAsync(retrySite.Shell, Ct);
        Assert.True(safeSkipped.Succeeded);
        Assert.True(safeSkipped.Skipped);
    }

    private sealed class ControlledTokenPackageStore : IPluginPackageStore, IPluginPackageSyncHistory
    {
        public string PluginToken { get; set; } = "tok-1";

        public Task<IReadOnlyList<StoredPackageInfo>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StoredPackageInfo>>([]);

        public Task<Stream?> OpenAsync(string pluginId, string version, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream?>(null);

        public Task SaveAsync(StoredPackageInfo info, Stream content, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> RemoveAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<Guid?> ObservePluginAsync(string pluginId, string version, string sha256, CancellationToken cancellationToken = default) =>
            Task.FromResult<Guid?>(null);

        public Task<bool> WasPluginRemovedAsync(string pluginId, string version, Guid generation, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<string?> GetPluginGenerationTokenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(PluginToken);
    }

    private sealed class QueueSync(params string[] firstSyncItems) : NetPress.Kernel.Packages.ILockedPackageSynchronizer
    {
        private bool _returnedFirst;

        public int Calls { get; private set; }

        public async Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default) =>
            (await SyncWithStatusAsync(cancellationToken)).Changed;

        public Task<NetPress.Kernel.Packages.PackageSyncResult> SyncLockedAsync(
            NetPress.Kernel.Packages.SiteMutationLease lease,
            IReadOnlyCollection<string>? packageIds = null,
            CancellationToken cancellationToken = default) =>
            SyncWithStatusAsync(cancellationToken);

        public Task<NetPress.Kernel.Packages.PackageSyncResult> SyncWithStatusAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (!_returnedFirst && Calls == 2)
            {
                _returnedFirst = true;
                return Task.FromResult(new NetPress.Kernel.Packages.PackageSyncResult(firstSyncItems, [], []));
            }

            return Task.FromResult(new NetPress.Kernel.Packages.PackageSyncResult([], [], []));
        }
    }

    private static async Task<TestSite> SiteAsync(ShellFixture fixture)
    {
        var site = await fixture.CreateSiteAsync([typeof(AlphaPlugin)], cancellationToken: Ct);
        try
        {
            await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
            return site;
        }
        catch
        {
            await site.DisposeAsync();
            throw;
        }
    }
}
