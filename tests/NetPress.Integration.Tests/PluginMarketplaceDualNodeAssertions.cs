using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetPress.Data;
using NetPress.Data.Shells;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Integration.Tests;

/// <summary>
/// 双节点共库真实集成验收（覆盖 SQLite / PostgreSQL / MySQL 三库）：
/// 1. 共享库写失败时，更新期安装回滚本地目录且站点描述不变；
/// 2. 随附插件（Bundled）在线升级 → 第二节点同步同摘要并验证运行来源；
/// 3. 观察期内其他变更推进描述代次不清除观察期 → 重启发起节点后第二节点触发熔断回滚 → 双节点收敛回原版且自动更新抑制坏版；
/// 4. 更高兼容版本成功切换后解除坏版本抑制；
/// 5. 同版本号 Installed 覆盖 Bundled → 执行「恢复随附版本」+ 离线删除再重装与再次移除 → 第二节点通过包代次变化最终收敛到 Origin=Bundled 且保留激活状态。
/// </summary>
internal static class PluginMarketplaceDualNodeAssertions
{
    private const string PluginId = "acme.dualnode";
    private const string AssemblyFile = "NetPress.Samples.HelloHooks.dll";
    private const string LibPrefix = "lib/net10.0/";

    public static async Task 双节点随附升级_持久观察期熔断抑制_恢复随附与共享库回滚(
        IDatabaseProvider provider,
        string connectionString,
        CancellationToken ct)
    {
        var root = Path.Combine(Path.GetTempPath(), "netpress-dualnode-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var bundledRoot = Path.Combine(root, "bundled");
            var feedRoot = Path.Combine(root, "feed");
            Directory.CreateDirectory(bundledRoot);
            Directory.CreateDirectory(feedRoot);

            var assemblyPath = ResolveSampleAssemblyPath();
            var assemblyBytes = await File.ReadAllBytesAsync(assemblyPath, ct);

            // 准备随附插件目录（Origin = Bundled, 1.0.0）
            var bundledPluginDir = Path.Combine(bundledRoot, PluginId);
            Directory.CreateDirectory(bundledPluginDir);
            await File.WriteAllTextAsync(Path.Combine(bundledPluginDir, "plugin.json"), ManifestJson("1.0.0"), ct);
            await File.WriteAllBytesAsync(Path.Combine(bundledPluginDir, AssemblyFile), assemblyBytes, ct);

            // 准备本地插件源：1.0.0（与随附同版）与 1.1.0
            var pkg10 = BuildPackage("1.0.0", assemblyBytes);
            var pkg11 = BuildPackage("1.1.0", assemblyBytes);
            var sha11 = Convert.ToHexStringLower(SHA256.HashData(pkg11));
            await File.WriteAllBytesAsync(Path.Combine(feedRoot, $"{PluginId}.1.0.0.nupkg"), pkg10, ct);
            await File.WriteAllBytesAsync(Path.Combine(feedRoot, $"{PluginId}.1.1.0.nupkg"), pkg11, ct);

            // —— 步骤 0：迁移共享数据库 ——
            var migrationServices = new ServiceCollection().AddNetPressData(provider, connectionString).BuildServiceProvider(validateScopes: true);
            await using (migrationServices)
            await using (var scope = migrationServices.CreateAsyncScope())
            {
                await provider.MigrateAsync(scope.ServiceProvider.GetRequiredService<NetPressDbContext>(), ct);
            }

            // —— 步骤 1：共享库写失败时，KeepPreviousVersions 更新必须回滚本地目录且不推进描述 ——
            var failingStore = new FailingPluginPackageStore();
            await using (var failFixture = new ShellFixture())
            await using (var failNode = await CreateNodeAsync(
                failFixture,
                provider,
                connectionString,
                bundledRoot,
                feedRoot,
                Path.Combine(root, "node-fail"),
                replacePackageStore: failingStore,
                ct: ct))
            {
                var initialDesc = failNode.Shell.Descriptor with
                {
                    Version = 1,
                    Plugins = [.. failNode.Shell.Descriptor.Plugins, new PluginRef(PluginId, SemanticVersion.Parse("1.0.0"))],
                };
                var booted = await failNode.ShellHost.ReloadAsync(initialDesc, ct);
                Assert.True(booted.Succeeded, booted.Error?.Message);
                Assert.Equal(PluginOrigin.Bundled, RunningOrigin(failNode, PluginId));

                var failUpdater = failNode.HostServices.GetRequiredService<IPluginUpdater>();
                var failedUpdate = await failUpdater.UpdateAsync(PluginId, "1.1.0", ct);
                Assert.False(failedUpdate.Succeeded);
                Assert.Equal("install-failed", failedUpdate.Code);
                Assert.False(Directory.Exists(Path.Combine(root, "node-fail", "plugins", PluginId, "1.1.0")), "共享库写失败后本地解包目录必须回滚");
                Assert.Equal(1, failNode.Shell.Descriptor.Version);
                Assert.Equal("1.0.0", RunningVersion(failNode, PluginId));
                Assert.Equal(PluginOrigin.Bundled, RunningOrigin(failNode, PluginId));
            }

            // —— 步骤 2：启动双节点共库，启用 Bundled 1.0.0 → Node 1 升级到 1.1.0 → Node 2 收敛到 1.1.0 (Installed) ——
            await using var fixture1 = new ShellFixture();
            await using var fixture2 = new ShellFixture();

            var node1Dir = Path.Combine(root, "node1");
            var node2Dir = Path.Combine(root, "node2");
            var node1 = await CreateNodeAsync(fixture1, provider, connectionString, bundledRoot, feedRoot, node1Dir, ct: ct);
            await using var node2 = await CreateNodeAsync(fixture2, provider, connectionString, bundledRoot, feedRoot, node2Dir, ct: ct);

            try
            {
                var store1 = node1.HostServices.GetRequiredService<IShellDescriptorStore>();
                // 先写入 v1 基础描述，再通过 v2 启用随附插件（使刚以内存 v1 启动的 Node 2 轮询时即可检测到 v2 > v1）。
                await store1.SaveAsync(node1.Shell.Descriptor, ct);
                var baseDescriptor = node1.Shell.Descriptor with
                {
                    Version = 2,
                    Plugins = [.. node1.Shell.Descriptor.Plugins, new PluginRef(PluginId, SemanticVersion.Parse("1.0.0"))],
                };
                var switchedInitial = await ShellSwitch.ApplyAsync(node1.ShellHost, store1, baseDescriptor, ct);
                Assert.True(switchedInitial.Succeeded, switchedInitial.Message);
                Assert.Equal("1.0.0", RunningVersion(node1, PluginId));
                Assert.Equal(PluginOrigin.Bundled, RunningOrigin(node1, PluginId));

                // Node 2 通过 Watcher 同步到初始描述（Bundled 1.0.0）
                using var watcher2 = CreateWatcher(node2, fixture2.Clock);
                Assert.True(await watcher2.CheckAsync(ct));
                Assert.Equal("1.0.0", RunningVersion(node2, PluginId));
                Assert.Equal(PluginOrigin.Bundled, RunningOrigin(node2, PluginId));

                // 开启自动更新并检查 Bundled 更新
                var updater1 = node1.HostServices.GetRequiredService<IPluginUpdater>();
                Assert.True(await updater1.SetAutoUpdateAsync(PluginId, true, ct));
                var avail = await updater1.CheckAsync(ct);
                var candidate = Assert.Single(avail, static u => u.Id == PluginId);
                Assert.Equal("1.1.0", candidate.Latest.ToNormalizedString());

                // Node 1 执行升级 1.0.0 (Bundled) -> 1.1.0 (Installed)
                var upgraded = await updater1.UpdateAsync(PluginId, "1.1.0", ct);
                Assert.True(upgraded.Succeeded, upgraded.Message);
                Assert.Equal("1.1.0", RunningVersion(node1, PluginId));
                Assert.Equal(PluginOrigin.Installed, RunningOrigin(node1, PluginId));

                // 验证观察期与自动更新开关原子落库且未被生命周期保存覆盖
                var stateAfterUpgrade = (await node1.HostServices.GetRequiredService<IPluginStateStore>().LoadAsync(ct))[PluginId];
                Assert.True(stateAfterUpgrade.AutoUpdate);
                Assert.Equal("1.0.0", stateAfterUpgrade.ObservationFrom?.ToNormalizedString());
                Assert.Equal("1.1.0", stateAfterUpgrade.ObservationTo?.ToNormalizedString());
                Assert.NotNull(stateAfterUpgrade.ObservationUntil);
                Assert.Equal(node1.Shell.Descriptor.Version, stateAfterUpgrade.ObservationDescriptorVersion);

                // Node 2 收敛到 1.1.0 (Installed) 且本地 SHA-256 一致
                Assert.True(await watcher2.CheckAsync(ct));
                Assert.Equal("1.1.0", RunningVersion(node2, PluginId));
                Assert.Equal(PluginOrigin.Installed, RunningOrigin(node2, PluginId));
                var node2Installed = Assert.Single(node2.HostServices.GetRequiredService<IPluginInstaller>().Installed(), static p => p.Id == PluginId && p.Version == "1.1.0");
                Assert.Equal(sha11, node2Installed.Sha256);

                // —— 步骤 3：观察期内其他变更推进描述代次不清除观察期 → 重启 Node 1 → Node 2 熔断回滚并抑制 1.1.0 ——
                var themeAdvance = node1.Shell.Descriptor with { Version = node1.Shell.Descriptor.Version + 1, Theme = "other-theme" };
                var themeSwitched = await ShellSwitch.ApplyAsync(node1.ShellHost, store1, themeAdvance, ct);
                Assert.True(themeSwitched.Succeeded, themeSwitched.Message);
                Assert.True(await watcher2.CheckAsync(ct));

                var stateAfterOtherChange = (await node1.HostServices.GetRequiredService<IPluginStateStore>().LoadAsync(ct))[PluginId];
                Assert.Equal("1.1.0", stateAfterOtherChange.ObservationTo?.ToNormalizedString());
                Assert.NotNull(stateAfterOtherChange.ObservationUntil);

                // 模拟重启发起升级的 Node 1（完全重建进程，内存 _observations 为空）
                await node1.DisposeAsync();
                node1 = await CreateNodeAsync(fixture1, provider, connectionString, bundledRoot, feedRoot, node1Dir, ct: ct);
                await BootFromStoreAsync(node1, ct);
                Assert.Equal("1.1.0", RunningVersion(node1, PluginId));
                Assert.Equal(PluginOrigin.Installed, RunningOrigin(node1, PluginId));

                // Node 2（从未发起过 UpdateAsync）触发 3 次故障 → 读持久化观察期自动回滚到 Bundled 1.0.0 并抑制 1.1.0
                var breaker2 = node2.HostServices.GetRequiredService<PluginCircuitBreaker>();
                await breaker2.StartAsync(ct);
                for (var i = 0; i < 3; i++)
                {
                    node2.Shell.Hooks.Faults.Record(PluginId);
                }

                await WaitUntilAsync(() => breaker2.Trips == 1, "Node 2 完成观察期熔断回滚", ct);
                Assert.Equal("1.0.0", RunningVersion(node2, PluginId));
                Assert.Equal(PluginOrigin.Bundled, RunningOrigin(node2, PluginId));

                var stateAfterRollback = (await node2.HostServices.GetRequiredService<IPluginStateStore>().LoadAsync(ct))[PluginId];
                Assert.Null(stateAfterRollback.ObservationFrom);
                Assert.Null(stateAfterRollback.ObservationTo);
                Assert.Null(stateAfterRollback.ObservationUntil);
                Assert.Equal("1.1.0", stateAfterRollback.SuppressedVersion?.ToNormalizedString());
                Assert.True(stateAfterRollback.AutoUpdate);

                // 重启后的 Node 1 通过 Watcher 收敛回 1.0.0 (Bundled)
                using var watcher1 = CreateWatcher(node1, fixture1.Clock);
                Assert.True(await watcher1.CheckAsync(ct));
                Assert.Equal("1.0.0", RunningVersion(node1, PluginId));
                Assert.Equal(PluginOrigin.Bundled, RunningOrigin(node1, PluginId));

                // 自动更新检查器遇到被抑制的 1.1.0 必须跳过，不得陷入升级→熔断→回滚死循环
                var checker1 = node1.HostServices.GetRequiredService<PluginUpdateChecker>();
                Assert.Equal(0, await checker1.RunOnceAsync(ct));
                Assert.Equal("1.0.0", RunningVersion(node1, PluginId));

                // —— 步骤 4：发布更高兼容版本 1.2.0 → 自动更新成功升级并解除对 1.1.0 的抑制 ——
                var pkg12 = BuildPackage("1.2.0", assemblyBytes);
                await File.WriteAllBytesAsync(Path.Combine(feedRoot, $"{PluginId}.1.2.0.nupkg"), pkg12, ct);
                Assert.Equal(1, await checker1.RunOnceAsync(ct));
                Assert.Equal("1.2.0", RunningVersion(node1, PluginId));
                Assert.Equal(PluginOrigin.Installed, RunningOrigin(node1, PluginId));
                var stateAfter12 = (await node1.HostServices.GetRequiredService<IPluginStateStore>().LoadAsync(ct))[PluginId];
                Assert.Null(stateAfter12.SuppressedVersion);
                Assert.True(await watcher2.CheckAsync(ct));
                Assert.Equal("1.2.0", RunningVersion(node2, PluginId));

                // —— 步骤 5：同版本 Installed 1.0.0 覆盖 Bundled 1.0.0 + 离线删除再重装与恢复随附 → 双节点最终收敛到 Origin=Bundled ——
                // 先在 Node 1 用 1.0.0 覆盖安装（同时把 1.2.0 替换掉，使双方处于同版本号 1.0.0 的 Installed 覆盖 Bundled 状态）
                var installer1 = node1.HostServices.GetRequiredService<IPluginInstaller>();
                var override10 = await installer1.InstallAsync(PluginId, "1.0.0", new PluginInstallOptions { Source = "local" }, ct);
                Assert.True(override10.Succeeded, string.Join("；", override10.Findings.Select(static f => f.Message)));
                Assert.Equal("1.0.0", RunningVersion(node1, PluginId));
                Assert.Equal(PluginOrigin.Installed, RunningOrigin(node1, PluginId));

                // Node 2 同步并运行同版本 1.0.0 的 Installed 覆盖包
                Assert.True(await watcher2.CheckAsync(ct));
                Assert.Equal("1.0.0", RunningVersion(node2, PluginId));
                Assert.Equal(PluginOrigin.Installed, RunningOrigin(node2, PluginId));

                // Node 2 离线期间：Node 1 执行「恢复随附版本」→ 再装回同版 1.0.0（新代次）→ 再次执行「恢复随附版本」
                var updater1b = node1.HostServices.GetRequiredService<IPluginUpdater>();
                var restoredFirst = await updater1b.RestoreBundledAsync(PluginId, ct);
                Assert.True(restoredFirst.Succeeded, restoredFirst.Message);
                Assert.Equal("restored-bundled", restoredFirst.Code);
                Assert.Equal("1.0.0", RunningVersion(node1, PluginId));
                Assert.Equal(PluginOrigin.Bundled, RunningOrigin(node1, PluginId));

                var reinstallSameBytes = await installer1.InstallAsync(PluginId, "1.0.0", new PluginInstallOptions { Source = "local" }, ct);
                Assert.True(reinstallSameBytes.Succeeded, string.Join("；", reinstallSameBytes.Findings.Select(static f => f.Message)));
                Assert.Equal(PluginOrigin.Installed, RunningOrigin(node1, PluginId));

                var restoredSecond = await updater1b.RestoreBundledAsync(PluginId, ct);
                Assert.True(restoredSecond.Succeeded, restoredSecond.Message);
                Assert.Equal("restored-bundled", restoredSecond.Code);
                Assert.Equal("1.0.0", RunningVersion(node1, PluginId));
                Assert.Equal(PluginOrigin.Bundled, RunningOrigin(node1, PluginId));

                // 恢复随附不得删激活状态，且共享库中已无该插件覆盖包
                var stateAfterRestore = (await node1.HostServices.GetRequiredService<IPluginStateStore>().LoadAsync(ct))[PluginId];
                Assert.True(stateAfterRestore.IsActive);
                Assert.DoesNotContain(await node1.HostServices.GetRequiredService<IPluginPackageStore>().ListAsync(ct), static p => p.Id == PluginId);

                // Node 2 重新上线并轮询：即便离线跨越了删除+重装+再删除，仍必须清理本地旧覆盖包并收敛到 Origin=Bundled 1.0.0
                Assert.True(await watcher2.CheckAsync(ct));
                Assert.Equal("1.0.0", RunningVersion(node2, PluginId));
                Assert.Equal(PluginOrigin.Bundled, RunningOrigin(node2, PluginId));
                Assert.DoesNotContain(node2.HostServices.GetRequiredService<IPluginInstaller>().Installed(), static p => p.Id == PluginId);

                // —— 步骤 6：双节点幽灵插件阻断（Node 1 卸载后，未轮询的 Node 2 直接调用 ShellChanges.EnablePluginAsync 必须先同步移除并返回 NotFound） ——
                const string ghostPluginId = "acme.dualnode-ghost";
                var ghostPkg = BuildPackage("1.0.0", assemblyBytes, ghostPluginId);
                await using (var ghostStream = new MemoryStream(ghostPkg, writable: false))
                {
                    var installedGhost = await installer1.InstallAsync(ghostStream, cancellationToken: ct);
                    Assert.True(installedGhost.Succeeded, string.Join("；", installedGhost.Findings.Select(static f => f.Message)));
                }

                await node2.HostServices.GetRequiredService<IPluginInstaller>().SyncAsync(ct);
                Assert.Contains(node2.HostServices.GetRequiredService<IPluginInstaller>().Installed(), static p => p.Id == ghostPluginId);

                var uninstalledGhost = await installer1.UninstallAsync(ghostPluginId, null, deleteData: false, ct);
                Assert.True(uninstalledGhost.Succeeded, uninstalledGhost.Message);

                await using (var scope2 = node2.Shell.Services.CreateAsyncScope())
                {
                    var ghostEnable = await scope2.ServiceProvider.GetRequiredService<ShellChanges>().EnablePluginAsync(ghostPluginId, ct);
                    Assert.Equal(ShellChangeKind.NotFound, ghostEnable.Kind);
                }

                Assert.DoesNotContain(node2.HostServices.GetRequiredService<IPluginInstaller>().Installed(), static p => p.Id == ghostPluginId);
            }
            finally
            {
                await node1.DisposeAsync();
            }

            // —— 步骤 7：双节点主题共享同步、活跃父链切换防误删（parent-of-active）与幽灵主题激活拦截 ——
            await VerifyDualNodeThemesAsync(provider, connectionString, root, ct);
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static async Task VerifyDualNodeThemesAsync(
        IDatabaseProvider provider,
        string connectionString,
        string root,
        CancellationToken ct)
    {
        await using var fixture1 = new ShellFixture();
        await using var fixture2 = new ShellFixture();
        await using var t1 = await CreateThemeNodeAsync(fixture1, provider, connectionString, Path.Combine(root, "theme-node1"), ct);
        await using var t2 = await CreateThemeNodeAsync(fixture2, provider, connectionString, Path.Combine(root, "theme-node2"), ct);

        var descriptorStore1 = t1.HostServices.GetRequiredService<IShellDescriptorStore>();
        var currentStored = await descriptorStore1.LoadAsync(ct);
        var cleanDescriptor = new ShellDescriptor
        {
            Version = (currentStored?.Version ?? 0) + 1,
            Plugins = [],
            Theme = null,
        };
        Assert.True((await t1.ShellHost.ReloadAsync(cleanDescriptor, ct)).Succeeded);
        await descriptorStore1.SaveAsync(cleanDescriptor, ct);
        await BootFromStoreAsync(t2, ct);

        using var watcher2 = CreateWatcher(t2, fixture2.Clock);
        var installer1 = t1.HostServices.GetRequiredService<IThemeInstaller>();
        var installer2 = t2.HostServices.GetRequiredService<IThemeInstaller>();

        // 1) Node 1 装 old-parent、new-parent 与 kid(parent=old-parent) 并激活 kid；Node 2 轮询收敛
        await using (var oldParent = BuildThemePackageStream("old-parent", "1.0.0"))
        {
            Assert.True((await installer1.InstallAsync(oldParent, cancellationToken: ct)).Succeeded);
        }

        await using (var newParent = BuildThemePackageStream("new-parent", "1.0.0"))
        {
            Assert.True((await installer1.InstallAsync(newParent, cancellationToken: ct)).Succeeded);
        }

        await using (var kid10 = BuildThemePackageStream("dual-kid", "1.0.0", parent: "old-parent"))
        {
            Assert.True((await installer1.InstallAsync(kid10, cancellationToken: ct)).Succeeded);
        }

        await using (var scope1 = t1.Shell.Services.CreateAsyncScope())
        {
            var activated = await scope1.ServiceProvider.GetRequiredService<ShellChanges>().ActivateThemeAsync("dual-kid", ct);
            Assert.True(activated.Succeeded, activated.Message);
        }

        Assert.True(await watcher2.CheckAsync(ct));
        Assert.Equal("dual-kid", t2.Shell.Descriptor.Theme);

        // 2) Node 1 升级 dual-kid → parent 变为 new-parent；未轮询的 Node 2 立即删 new-parent，必须先同步活跃链并拒绝为 parent-of-active
        await using (var kid11 = BuildThemePackageStream("dual-kid", "1.1.0", parent: "new-parent"))
        {
            var kidUpgraded = await installer1.InstallAsync(kid11, new ThemeInstallOptions { Replace = true }, ct);
            Assert.True(kidUpgraded.Succeeded, string.Join("；", kidUpgraded.Errors.Select(static e => e.Message)));
        }

        var parentDelete = await installer2.DeleteAsync("new-parent", deleteData: false, ct);
        Assert.False(parentDelete.Succeeded);
        Assert.Equal("parent-of-active", parentDelete.Code);

        // Node 2 收敛后同样看到 dual-kid 1.1.0
        Assert.True(await watcher2.CheckAsync(ct));
        Assert.Equal("1.1.0", installer2.Installed().Single(static t => t.Id == "dual-kid").Version);

        // 3) 非活跃主题同版本不同内容通过 GetThemeGenerationTokenAsync 同步，并在卸载后阻断 Node 2 幽灵激活
        const string dualThemeId = "dual-theme";
        await using (var dt1 = BuildThemePackageStream(dualThemeId, "1.0.0", templateContent: "<p>v1</p>"))
        {
            Assert.True((await installer1.InstallAsync(dt1, cancellationToken: ct)).Succeeded);
        }

        Assert.False(await watcher2.CheckAsync(ct));
        var sha1 = installer1.Installed().Single(static t => t.Id == dualThemeId).Sha256;
        Assert.Equal(sha1, installer2.Installed().Single(static t => t.Id == dualThemeId).Sha256);

        await using (var dt1New = BuildThemePackageStream(dualThemeId, "1.0.0", templateContent: "<p>v1-updated</p>"))
        {
            Assert.True((await installer1.InstallAsync(dt1New, new ThemeInstallOptions { Replace = true }, ct)).Succeeded);
        }

        var sha2 = installer1.Installed().Single(static t => t.Id == dualThemeId).Sha256;
        Assert.NotEqual(sha1, sha2);
        Assert.False(await watcher2.CheckAsync(ct));
        Assert.Equal(sha2, installer2.Installed().Single(static t => t.Id == dualThemeId).Sha256);

        Assert.True((await installer1.DeleteAsync(dualThemeId, deleteData: false, ct)).Succeeded);
        await using (var scope2 = t2.Shell.Services.CreateAsyncScope())
        {
            var activateGhostTheme = await scope2.ServiceProvider.GetRequiredService<ShellChanges>().ActivateThemeAsync(dualThemeId, ct);
            Assert.Equal(ShellChangeKind.NotFound, activateGhostTheme.Kind);
        }

        Assert.DoesNotContain(installer2.Installed(), static t => t.Id == dualThemeId);
    }

    private static Task<TestSite> CreateThemeNodeAsync(
        ShellFixture fixture,
        IDatabaseProvider provider,
        string connectionString,
        string nodeRoot,
        CancellationToken ct) =>
        fixture.CreateSiteAsync(
            new TestSiteOptions
            {
                Database = (provider, connectionString),
                Install = true,
            },
            plugins: Array.Empty<TypePluginSource.Entry>(),
            configure: kernel => kernel.ConfigurePlugins(options =>
            {
                options.InstallDirectory = Path.Combine(nodeRoot, "plugins");
                options.ShadowCopyDirectory = Path.Combine(nodeRoot, "shadow");
                options.SyncPackages = true;
            }),
            hostServices: services => services.AddSingleton<IShellDescriptorStore, ShellDescriptorStore>(),
            cancellationToken: ct);

    private static async Task<TestSite> CreateNodeAsync(
        ShellFixture fixture,
        IDatabaseProvider provider,
        string connectionString,
        string bundledRoot,
        string feedRoot,
        string nodeRoot,
        IPluginPackageStore? replacePackageStore = null,
        CancellationToken ct = default)
    {
        return await fixture.CreateSiteAsync(
            plugins: Array.Empty<TypePluginSource.Entry>(),
            configure: kernel =>
            {
                kernel.AddPluginSource(new TestBundledPluginSource(bundledRoot));
                kernel.ConfigurePlugins(options =>
                {
                    options.InstallDirectory = Path.Combine(nodeRoot, "plugins");
                    options.ShadowCopyDirectory = Path.Combine(nodeRoot, "shadow");
                    options.SyncPackages = true;
                    options.UpdateObservationPeriod = TimeSpan.FromMinutes(10);
                    options.Sources.Add(new PluginSourceOptions { Name = "local", Url = feedRoot });
                });
                kernel.ConfigureShell(static shell =>
                {
                    shell.Hooks.FaultThreshold = 3;
                    shell.Hooks.FaultWindow = TimeSpan.FromHours(1);
                });
            },
            hostServices: services =>
            {
                services.AddNetPressData(provider, connectionString);
                // ShellFixture 预注册了内存描述存储；替换为真实数据库描述存储以验证双节点共库与同事务提交。
                services.AddSingleton<IShellDescriptorStore, ShellDescriptorStore>();
                services.TryAddSingleton<NetPress.Themes.IThemeCatalog, EmptyThemeCatalog>();
                if (replacePackageStore is not null)
                {
                    services.AddSingleton(replacePackageStore);
                }
            },
            cancellationToken: ct);
    }

    private static async Task BootFromStoreAsync(TestSite site, CancellationToken ct)
    {
        var store = site.HostServices.GetRequiredService<IShellDescriptorStore>();
        var installer = site.HostServices.GetRequiredService<IPluginInstaller>();
        await installer.SyncAsync(ct);
        var descriptor = await store.LoadAsync(ct);
        Assert.NotNull(descriptor);
        var booted = await site.ShellHost.ReloadAsync(descriptor, ct);
        Assert.True(booted.Succeeded, booted.Error?.Message);
    }

    private static ShellDescriptorWatcher CreateWatcher(TestSite site, TimeProvider clock) =>
        new(
            site.ShellHost,
            Options.Create(new ShellOptions()),
            NullLogger<ShellDescriptorWatcher>.Instance,
            clock,
            site.HostServices.GetRequiredService<IShellDescriptorStore>(),
            site.HostServices.GetRequiredService<IPluginInstaller>(),
            site.HostServices.GetServices<IPackageSynchronizer>(),
            site.HostServices.GetRequiredService<IPluginPackageStore>(),
            site.HostServices.GetService<NetPress.Themes.IThemeCatalog>());

    private static string? RunningVersion(TestSite site, string pluginId) =>
        site.Shell.Plugins.FirstOrDefault(p => p.Context.Id == pluginId)?.Context.Version.ToNormalizedString();

    private static PluginOrigin? RunningOrigin(TestSite site, string pluginId) =>
        site.Shell.Plugins.FirstOrDefault(p => p.Context.Id == pluginId)?.Loaded.Descriptor.Origin;

    private static string ResolveSampleAssemblyPath()
    {
        var testDir = Path.GetDirectoryName(typeof(PluginMarketplaceDualNodeAssertions).Assembly.Location)!;
        var config = Path.GetFileName(testDir);
        var candidate = Path.GetFullPath(Path.Combine(testDir, "..", "..", "NetPress.Samples.HelloHooks", config, AssemblyFile));
        if (!File.Exists(candidate))
        {
            throw new FileNotFoundException($"找不到测试插件程序集：{candidate}");
        }

        return candidate;
    }

    private static string ManifestJson(string version, string pluginId = PluginId) => $$"""
        {
          "id": "{{pluginId}}",
          "name": "双节点测试随附插件",
          "version": "{{version}}",
          "assembly": "{{AssemblyFile}}"
        }
        """;

    private static byte[] BuildPackage(string version, byte[] assemblyBytes, string pluginId = PluginId)
    {
        var nuspec = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>{pluginId}</id>
                <version>{version}</version>
                <description>双节点集成测试包</description>
                <authors>netpress</authors>
              </metadata>
            </package>
            """;

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, "plugin.json", Encoding.UTF8.GetBytes(ManifestJson(version, pluginId)));
            WriteEntry(zip, LibPrefix + AssemblyFile, assemblyBytes);
            WriteEntry(zip, $"{pluginId}.nuspec", Encoding.UTF8.GetBytes(nuspec));
        }

        return buffer.ToArray();
    }

    private static MemoryStream BuildThemePackageStream(string id, string version, string? parent = null, string? templateContent = null)
    {
        var buffer = new MemoryStream();
        var parentJson = parent is null ? "" : $$""", "parent": "{{parent}}" """;
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, "theme.json", Encoding.UTF8.GetBytes($$"""{"id":"{{id}}","name":"{{id}}","version":"{{version}}"{{parentJson}}}"""));
            WriteEntry(zip, "templates/index.liquid", Encoding.UTF8.GetBytes(templateContent ?? $"<p>{id}</p>"));
        }

        buffer.Position = 0;
        return buffer;
    }

    private static void WriteEntry(ZipArchive zip, string path, byte[] bytes)
    {
        using var stream = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
        stream.Write(bytes);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description, CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + 30_000;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                Assert.Fail($"等待超时：{description}");
            }

            await Task.Delay(25, ct);
        }
    }

    private static void Cleanup(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class TestBundledPluginSource(string root) : IPluginSource
    {
        public string Name => "test-bundled";

        public async ValueTask<IReadOnlyList<PluginDescriptor>> DiscoverAsync(ICollection<PluginDiscoveryProblem> problems, CancellationToken cancellationToken = default)
        {
            if (!Directory.Exists(root))
            {
                return [];
            }

            var list = new List<PluginDescriptor>();
            foreach (var dir in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
            {
                if (File.Exists(Path.Combine(dir, "plugin.json")))
                {
                    list.Add(await DirectoryPluginSource.DescribeDirectoryAsync(dir, PluginOrigin.Bundled, cancellationToken));
                }
            }

            return list;
        }
    }

    private sealed class FailingPluginPackageStore : IPluginPackageStore
    {
        public Task<IReadOnlyList<StoredPackageInfo>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StoredPackageInfo>>([]);

        public Task<Stream?> OpenAsync(string pluginId, string version, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream?>(null);

        public Task SaveAsync(StoredPackageInfo info, Stream content, CancellationToken cancellationToken = default) =>
            throw new IOException("模拟共享包存储写入失败");

        public Task<bool> RemoveAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class EmptyThemeCatalog : NetPress.Themes.IThemeCatalog
    {
        public IReadOnlyList<NetPress.Themes.ThemeManifest> List() => [];

        public NetPress.Themes.ThemeManifest? Find(string id) => null;
    }
}
