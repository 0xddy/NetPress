using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 插件更新与回滚：检查插件源上的新版本（当前是正式版就不看预发布）、更新切换站点描述并记下观察期、回滚回上一版本（旧包留着）后不再来回翻；
/// 没启用时拒绝、开了自动更新的插件检查时自己更新、上一版本没了与同一版本再更新失败、不可变部署拒绝；更新后 Shell 构建失败则描述不动。
/// </summary>
public sealed class PluginUpdaterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 检查更新只给稳定版_更新记下观察期_回滚后不再来回翻_当前是预发布时才给预览()
    {
        var root = TestFeed.NewRoot();
        try
        {
            var feed = TestFeed.WriteFeed(root, "2.0.0-preview.1");
            // 两个包包含不同的真程序集，钩子输出也不同；不能只改清单冒充热替换。
            foreach (var version in new[] { "1.0.0", "1.1.0" })
            {
                TestFeed.Publish(feed, TestFeed.Package(version, assemblyImage: CompileVersion(version)), version);
            }
            await using var fixture = new ShellFixture();
            await using var site = await CreateAsync(fixture, root, feed);
            await InstallAsync(site, "1.0.0");
            await TestFeed.EnableAsync(site, TestFeed.PluginId, "1.0.0");
            var original = await AssertVersionAsync(site, "1.0.0");
            var updater = Updater(site);

            // —— 步骤：检查更新只给稳定版 ——
            var available = await updater.CheckAsync(Ct);

            var update = Assert.Single(available);
            Assert.Equal(TestFeed.PluginId, update.Id);
            Assert.Equal(SemanticVersion.Parse("1.0.0"), update.Current);
            Assert.Equal(SemanticVersion.Parse("1.1.0"), update.Latest);
            Assert.Equal("local", update.Source);
            Assert.Equal(fixture.Clock.GetUtcNow(), update.CheckedAt);
            Assert.Equal(update, Assert.Single(updater.Available));

            // —— 步骤：更新切到新版本并记下观察期 ——
            var result = await updater.UpdateAsync(TestFeed.PluginId, cancellationToken: Ct);

            Assert.True(result.Succeeded, result.Message);
            Assert.Equal("1.0.0", result.From!.ToNormalizedString());
            Assert.Equal("1.1.0", result.To!.ToNormalizedString());
            Assert.Equal("1.1.0", TestFeed.EnabledVersion(site, TestFeed.PluginId));
            var replacement = await AssertVersionAsync(site, "1.1.0");
            Assert.NotEqual(original.Module, replacement.Module);
            Assert.NotEqual(original.Path, replacement.Path);
            await AssertCollectedAsync(site, original.Context);
            // 旧上下文消失时新版本仍在服务，证明回收发生在运行时替换之后。
            Assert.Equal(replacement, await AssertVersionAsync(site, "1.1.0"));
            Assert.Equal(3, site.Store.Current!.Version);   // 启动 1、启用 2、更新 3
            Assert.Equal(["1.0.0", "1.1.0"], Versions(site));
            Assert.Empty(updater.Available);

            var state = await StateAsync(site);
            Assert.Equal("1.1.0", state.Version.ToNormalizedString());
            Assert.Equal("1.0.0", state.PreviousVersion!.ToNormalizedString());
            Assert.False(state.IsSuspended);

            var observation = Assert.Single(updater.Observations);
            Assert.Equal(TestFeed.PluginId, observation.Id);
            Assert.Equal("1.0.0", observation.From.ToNormalizedString());
            Assert.Equal("1.1.0", observation.To.ToNormalizedString());
            Assert.NotNull(updater.FindObservation(TestFeed.PluginId));

            // —— 步骤：观察期（默认 10 分钟）过了就不再观察 ——
            fixture.Clock.Advance(TimeSpan.FromMinutes(11));
            Assert.Empty(updater.Observations);
            Assert.Null(updater.FindObservation(TestFeed.PluginId));

            // —— 步骤：回滚换回上一版本，旧包与新包都留着 ——
            var rolled = await updater.RollbackAsync(TestFeed.PluginId, Ct);

            Assert.True(rolled.Succeeded, rolled.Message);
            Assert.Equal("1.1.0", rolled.From!.ToNormalizedString());
            Assert.Equal("1.0.0", rolled.To!.ToNormalizedString());
            Assert.Equal("1.0.0", TestFeed.EnabledVersion(site, TestFeed.PluginId));
            var restored = await AssertVersionAsync(site, "1.0.0");
            Assert.Equal(original.Module, restored.Module);
            await AssertCollectedAsync(site, replacement.Context);
            Assert.Empty(updater.Observations);
            Assert.Equal(["1.0.0", "1.1.0"], Versions(site));

            state = await StateAsync(site);
            Assert.Equal("1.0.0", state.Version.ToNormalizedString());
            Assert.Null(state.PreviousVersion);   // 回滚之后没有「上一版本」了

            // —— 步骤：再回滚一次：观察记录与上一版本都没了，不来回翻 ——
            var forward = await updater.RollbackAsync(TestFeed.PluginId, Ct);

            Assert.False(forward.Succeeded);
            Assert.Equal("no-previous", forward.Code);
            Assert.Equal("1.0.0", TestFeed.EnabledVersion(site, TestFeed.PluginId));
            Assert.Equal(4, site.Store.Current!.Version);

            // —— 步骤：回滚后仍可停用，钩子恢复原样，上下文也被回收 ——
            await DisableAsync(site);
            await AssertCollectedAsync(site, restored.Context);
            Assert.Empty(site.HostServices.GetRequiredService<PluginLoader>().Diagnostics().Loaded);
            await using (var scope = site.CreateScope())
            {
                Assert.Equal("标题", scope.ServiceProvider.GetRequiredService<IHooks>().Apply(ContentHooks.Title, "标题", new ContentRef(1, "post")));
            }

            // —— 步骤：当前是预发布版：预览版也算新版本 ——
            TestFeed.Publish(feed, TestFeed.Package("1.0.0-beta.1"), "1.0.0-beta.1");
            await using var prerelease = await CreateAsync(fixture, Path.Combine(root, "pre"), feed);
            await InstallAsync(prerelease, "1.0.0-beta.1");
            await TestFeed.EnableAsync(prerelease, TestFeed.PluginId, "1.0.0-beta.1");

            var fromPrerelease = Assert.Single(await Updater(prerelease).CheckAsync(Ct));

            Assert.Equal(SemanticVersion.Parse("2.0.0-preview.1"), fromPrerelease.Latest);
        }
        finally
        {
            TestFeed.Cleanup(root);
        }
    }

    [Fact]
    public async Task 没启用时拒绝_开了自动更新自己更新_上一版本没了同版本与不可变部署都失败()
    {
        var root = TestFeed.NewRoot();
        try
        {
            var feed = TestFeed.WriteFeed(root, "1.0.0", "1.1.0");
            await using var fixture = new ShellFixture();
            await using var site = await CreateAsync(fixture, root, feed);
            await InstallAsync(site, "1.0.0");

            // —— 步骤：没启用的插件不能更新 ——
            var disabled = await Updater(site).UpdateAsync(TestFeed.PluginId, cancellationToken: Ct);
            Assert.False(disabled.Succeeded);
            Assert.Equal("not-enabled", disabled.Code);
            Assert.Contains("没有启用", disabled.Message!, StringComparison.Ordinal);
            Assert.Single(Versions(site));

            // —— 步骤：没开自动更新：检查只是查出有新版本 ——
            await TestFeed.EnableAsync(site, TestFeed.PluginId, "1.0.0");
            var checker = site.HostServices.GetRequiredService<PluginUpdateChecker>();

            Assert.Equal(0, await checker.RunOnceAsync(Ct));
            Assert.Single(Updater(site).Available);
            Assert.Equal("1.0.0", TestFeed.EnabledVersion(site, TestFeed.PluginId));

            // —— 步骤：开了自动更新的插件检查时自己更新 ——
            Assert.False(await Updater(site).SetAutoUpdateAsync("acme.nope", true, Ct));
            Assert.True(await Updater(site).SetAutoUpdateAsync(TestFeed.PluginId, true, Ct));

            Assert.Equal(1, await checker.RunOnceAsync(Ct));

            Assert.Equal("1.1.0", TestFeed.EnabledVersion(site, TestFeed.PluginId));
            var state = await StateAsync(site);
            Assert.True(state.AutoUpdate);
            Assert.Equal("1.0.0", state.PreviousVersion!.ToNormalizedString());

            // —— 步骤：已经是最新：没有可用更新，什么也不做 ——
            Assert.Equal(0, await checker.RunOnceAsync(Ct));
            Assert.Empty(Updater(site).Available);

            // —— 步骤：上一版本卸掉了就回滚不了 ——
            Assert.True((await Installer(site).UninstallAsync(TestFeed.PluginId, SemanticVersion.Parse("1.0.0"), Ct)).Succeeded);

            var gone = await Updater(site).RollbackAsync(TestFeed.PluginId, Ct);
            Assert.False(gone.Succeeded);
            Assert.Equal("not-installed", gone.Code);
            Assert.Contains("已经不在了", gone.Message!, StringComparison.Ordinal);
            Assert.Equal("1.1.0", TestFeed.EnabledVersion(site, TestFeed.PluginId));

            // —— 步骤：同一个版本再更新一次：不算更新 ——
            var same = await Updater(site).UpdateAsync(TestFeed.PluginId, "1.1.0", Ct);
            Assert.False(same.Succeeded);
            Assert.Equal("same-version", same.Code);
            Assert.Contains("已经是 1.1.0", same.Message!, StringComparison.Ordinal);

            // —— 步骤：不可变部署拒绝更新 ——
            await using var frozen = await CreateAsync(fixture, Path.Combine(root, "frozen"), feed, static options => options.AllowRuntimeInstall = false);
            var refused = await Updater(frozen).UpdateAsync(TestFeed.PluginId, cancellationToken: Ct);
            Assert.False(refused.Succeeded);
            Assert.Equal("immutable", refused.Code);
            Assert.Contains("不可变部署模式", refused.Message!, StringComparison.Ordinal);
        }
        finally
        {
            TestFeed.Cleanup(root);
        }
    }

    [Fact]
    public async Task 更新后Shell构建失败时描述不动新包留着()
    {
        var root = TestFeed.NewRoot();
        try
        {
            // 1.1.0 依赖一个装了但没启用的插件：安装审计过得去（目录里有），Shell 的 Resolve 步过不去
            var feed = TestFeed.WriteFeed(root, "1.0.0");
            TestFeed.Publish(feed, TestFeed.Package("1.0.0", TestFeed.HelperId), "1.0.0", TestFeed.HelperId);
            TestFeed.Publish(feed, TestFeed.Package("1.1.0", dependencies: [TestFeed.HelperId]), "1.1.0");

            await using var fixture = new ShellFixture();
            await using var site = await CreateAsync(fixture, root, feed);
            var helper = await Installer(site).InstallAsync(TestFeed.HelperId, "1.0.0", cancellationToken: Ct);
            Assert.True(helper.Succeeded, Why(helper));
            await InstallAsync(site, "1.0.0");
            await TestFeed.EnableAsync(site, TestFeed.PluginId, "1.0.0");
            var before = site.Shell;

            var result = await Updater(site).UpdateAsync(TestFeed.PluginId, "1.1.0", Ct);

            Assert.False(result.Succeeded);
            Assert.Equal("build-failed", result.Code);
            Assert.Contains("Resolve", result.Message!, StringComparison.Ordinal);
            Assert.Contains(TestFeed.HelperId, result.Message!, StringComparison.Ordinal);
            Assert.Same(before, site.Shell);
            Assert.Equal("1.0.0", TestFeed.EnabledVersion(site, TestFeed.PluginId));
            Assert.Equal(2, site.Store.Current!.Version);
            Assert.Equal(["1.0.0", "1.1.0"], Versions(site));   // 新包留在本地，修好依赖再启用
            Assert.Empty(Updater(site).Observations);
            Assert.Equal("1.0.0", (await StateAsync(site)).Version.ToNormalizedString());
        }
        finally
        {
            TestFeed.Cleanup(root);
        }
    }

    /// <summary>沿用私有依赖测试的编译夹具，生成两个程序集版本和标题输出都不同的插件。</summary>
    private static byte[] CompileVersion(string version) => PrivateDependencyPlugins.Emit(
        Path.GetFileNameWithoutExtension(TestPackages.AssemblyFile),
        $$"""
        [assembly: System.Reflection.AssemblyVersion("{{version}}.0")]
        [assembly: NetPress.Plugins.PluginEntry(typeof(Acme.UpdatePlugin))]
        namespace Acme;
        public sealed class UpdatePlugin : NetPress.Plugin
        {
            public override void Configure(NetPress.IShellBuilder shell) => shell.Hooks.Filter(
                NetPress.Contents.ContentHooks.Title, static (title, _) => title + "[{{version}}]", id: "version");
        }
        """,
        PrivateDependencyPlugins.PlatformReferences());

    /// <summary>在独立栈帧执行钩子并读取已加载镜像，只把值类型和字符串带回回收断言。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(string Context, Guid Module, string Path)> AssertVersionAsync(TestSite site, string version)
    {
        await using var scope = site.CreateScope();
        Assert.Equal("标题[" + version + "]", scope.ServiceProvider.GetRequiredService<IHooks>().Apply(ContentHooks.Title, "标题", new ContentRef(1, "post")));
        var loaded = site.Shell.Plugins.Single(static p => p.Context.Id == TestFeed.PluginId).Loaded;
        Assert.True(loaded.IsCollectible);
        Assert.Equal(version, loaded.Descriptor.Version.ToNormalizedString());
        Assert.Equal(new Version(version + ".0"), loaded.Assembly.GetName().Version);
        Assert.Equal("Acme.UpdatePlugin", loaded.EntryType.FullName);
        Assert.Equal(Path.Combine(loaded.Directory, TestPackages.AssemblyFile), loaded.Assembly.Location);
        Assert.True(File.Exists(loaded.Assembly.Location), $"当前活动插件的影子程序集已被清扫：{loaded.Assembly.Location}");
        Assert.Equal($"plugin:{TestFeed.PluginId}@{version}", loaded.Context!.Name);
        TestContext.Current.TestOutputHelper?.WriteLine($"已执行 {loaded.EntryType.FullName}，程序集版本={loaded.Assembly.GetName().Version}，上下文={loaded.Context.Name}，MVID={loaded.Assembly.ManifestModule.ModuleVersionId}，输出=标题[{version}]，镜像={loaded.Assembly.Location}");
        return (loaded.Context.Name!, loaded.Assembly.ManifestModule.ModuleVersionId, loaded.Assembly.Location);
    }

    /// <summary>先等旧 Shell 退休，再在干净续体上验证旧上下文回收。</summary>
    private static async Task AssertCollectedAsync(TestSite site, string context)
    {
        var loader = site.HostServices.GetRequiredService<PluginLoader>();
        await TestFeed.WaitAsync(() => loader.Diagnostics().Unloaded.Any(u => u.Name == context), () => $"{context} 尚未卸载");
        await Task.Yield();
        for (var i = 0; i < 10; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (loader.Diagnostics().Unloaded.Where(u => u.Name == context).All(static u => !u.IsAlive))
            {
                TestContext.Current.TestOutputHelper?.WriteLine($"已回收 {context}，IsAlive=false");
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail($"热替换后的旧加载上下文仍存活：{context}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task DisableAsync(TestSite site)
    {
        var result = await site.ReloadAsync([typeof(AlphaPlugin)], Ct);
        Assert.True(result.Succeeded, result.Error?.Message);
        await result.Retirement!.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    private static Task<TestSite> CreateAsync(ShellFixture fixture, string root, string feed, Action<PluginOptions>? configure = null) =>
        TestFeed.CreateSiteAsync(fixture, root, options =>
        {
            options.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed });
            configure?.Invoke(options);
        });

    private static async Task InstallAsync(TestSite site, string version)
    {
        var result = await Installer(site).InstallAsync(TestFeed.PluginId, version, cancellationToken: Ct);
        Assert.True(result.Succeeded, Why(result));
        Assert.Equal(version, result.Version!.ToNormalizedString());
    }

    private static async Task<PluginState> StateAsync(TestSite site) =>
        (await site.HostServices.GetRequiredService<IPluginStateStore>().LoadAsync(Ct))[TestFeed.PluginId];

    private static List<string> Versions(TestSite site) =>
        [.. Installer(site).Installed().Where(static p => p.Id == TestFeed.PluginId).Select(static p => p.Version).Order(StringComparer.Ordinal)];

    private static IPluginInstaller Installer(TestSite site) => site.HostServices.GetRequiredService<IPluginInstaller>();

    private static IPluginUpdater Updater(TestSite site) => site.HostServices.GetRequiredService<IPluginUpdater>();

    private static string Why(PluginInstallResult result) => string.Join("；", result.Findings.Select(static f => $"{f.Severity} {f.Code}：{f.Message}"));
}
