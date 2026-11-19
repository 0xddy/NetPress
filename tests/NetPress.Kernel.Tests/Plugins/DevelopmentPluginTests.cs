using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Shells;
using NetPress.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>开发目录插件：目录诊断、影子副本、钩子、真实文件监视热替换，以及停用和替换后的上下文回收。</summary>
public sealed class DevelopmentPluginTests : IDisposable
{
    private const string SampleId = "netpress.samples.hello-hooks";
    private const string ReplacementId = "acme.dev-replacement";
    private const string ReplacementAssembly = "Acme.DevReplacement.dll";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "netpress-tests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>示例插件的输出目录：与本测试程序集同一配置（artifacts/bin/{项目}/{debug|release}）。</summary>
    private static string SampleDirectory
    {
        get
        {
            var testDirectory = Path.GetDirectoryName(typeof(DevelopmentPluginTests).Assembly.Location)!;
            var configuration = Path.GetFileName(testDirectory);
            return Path.GetFullPath(Path.Combine(testDirectory, "..", "..", "NetPress.Samples.HelloHooks", configuration));
        }
    }

    /// <summary>影子副本目录。</summary>
    private string Shadow => Path.Combine(_root, "shadow");

    [Fact]
    public async Task 目录描述开发插件并报告未编译的_插件进可回收上下文停用后卸载()
    {
        Assert.True(File.Exists(Path.Combine(SampleDirectory, "plugin.json")), $"示例插件尚未编译：{SampleDirectory}");

        // —— 步骤：目录描述开发插件；没编译的目录报出来 ——
        var descriptor = await DirectoryPluginSource.DescribeDirectoryAsync(SampleDirectory, Ct);

        Assert.Equal(SampleId, descriptor.Id);
        Assert.Equal(PluginOrigin.Development, descriptor.Origin);
        Assert.Equal(Path.Combine(SampleDirectory, "NetPress.Samples.HelloHooks.dll"), descriptor.AssemblyPath);
        Assert.Null(descriptor.Assembly);

        var empty = Path.Combine(_root, "not-built");
        Directory.CreateDirectory(empty);
        await File.WriteAllTextAsync(Path.Combine(empty, "plugin.json"), """{ "id": "acme.unbuilt", "name": "x", "version": "1.0.0", "assembly": "Acme.Unbuilt.dll" }""", Ct);
        var ex = await Assert.ThrowsAsync<PluginLoadException>(() => DirectoryPluginSource.DescribeDirectoryAsync(empty, Ct).AsTask());
        Assert.Contains("可能还没有编译", ex.Message, StringComparison.Ordinal);

        var development = Path.Combine(_root, "replacement");
        Directory.CreateDirectory(development);
        await File.WriteAllTextAsync(Path.Combine(development, "plugin.json"), """{ "id": "acme.dev-replacement", "name": "开发热替换", "version": "1.0.0", "assembly": "Acme.DevReplacement.dll" }""", Ct);
        var v1 = CompileReplacement("v1");
        var v2 = CompileReplacement("v2");
        Assert.False(v1.AsSpan().SequenceEqual(v2));
        await File.WriteAllBytesAsync(Path.Combine(development, ReplacementAssembly), v1, Ct);

        // —— 步骤：开发目录里的插件进可回收上下文（影子副本）、钩子生效 ——
        await using var fixture = new ShellFixture();
        var sink = new LogSink();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: k => k.ConfigurePlugins(o =>
            {
                o.DevPaths.Add(SampleDirectory);
                o.DevPaths.Add(development);
                o.WatchDevPaths = true;
                o.ShadowCopyDirectory = Shadow;
            }),
            hostServices: s => s.AddLogSink(sink),
            cancellationToken: Ct);

        await EnableAndAssertAsync(site, sink);

        // —— 步骤：停用后卸载并被回收 ——
        await DisableAsync(site);

        // 换到干净的栈上再判断：await 的续体在完成方的状态机帧里同步执行，那一帧还引用着旧 Shell
        await Task.Yield();

        var loader = site.HostServices.GetRequiredService<PluginLoader>();
        var unloaded = Assert.Single(loader.Diagnostics().Unloaded);
        Assert.StartsWith($"plugin:{SampleId}@", unloaded.Name, StringComparison.Ordinal);

        // 与原型 S1 相同的回收循环：卸载后要先回收插件对象、跑完 LoaderAllocator 的终结器，再回收上下文本身
        var alive = true;
        for (var i = 0; i < 10 && alive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            alive = loader.Diagnostics().Unloaded[0].IsAlive;
        }

        Assert.False(alive, "示例插件的加载上下文在 10 轮 GC 后仍未回收");
        Assert.Empty(loader.Diagnostics().Loaded);

        // —— 步骤：同 ID、同版本的开发程序集经真实监视器热替换，旧上下文仍须回收 ——
        await ReplaceDevelopmentAsync(site, fixture, sink, development, v2);
        await Task.Yield();
        await AssertAllCollectedAsync(loader, expectedCount: 2);
        Assert.Single(loader.Diagnostics().Loaded);

        await DisableAsync(site);
        await Task.Yield();
        await AssertAllCollectedAsync(loader, expectedCount: 3);
        Assert.Empty(loader.Diagnostics().Loaded);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 影子副本在上下文回收前仍被锁定，留给系统临时目录清理
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task EnableAndAssertAsync(TestSite site, LogSink sink)
    {
        await site.Catalog.RefreshAsync(Ct);
        var available = Assert.Single(site.Catalog.Find(SampleId));
        Assert.Equal(PluginOrigin.Development, available.Origin);

        var descriptor = site.DescriptorFor([typeof(AlphaPlugin)]) with
        {
            Plugins = [new PluginRef(TestPlugin.IdOf<AlphaPlugin>(), NuGet.Versioning.SemanticVersion.Parse("1.0.0")), new PluginRef(SampleId, available.Version)],
        };
        var result = await site.ShellHost.ReloadAsync(descriptor, Ct);
        Assert.True(result.Succeeded, result.Error?.Message);

        var plugin = site.Shell.Plugins.Single(static p => p.Context.Id == SampleId);
        Assert.True(plugin.Loaded.IsCollectible);
        Assert.StartsWith($"plugin:{SampleId}@", plugin.Loaded.Context!.Name, StringComparison.Ordinal);
        Assert.StartsWith(Shadow, plugin.Loaded.Directory, StringComparison.Ordinal);
        Assert.Equal(plugin.Loaded.Directory, plugin.Context.Directory);
        Assert.False(plugin.Context.IsBuiltIn);
        Assert.Equal("NetPress.Samples.HelloHooks", plugin.Loaded.Assembly.GetName().Name);
        Assert.NotSame(typeof(Plugin).Assembly, plugin.Loaded.Assembly);
        Assert.Same(typeof(Plugin), plugin.Loaded.EntryType.BaseType);

        Assert.Contains(site.Shell.Hooks.Describe(ShellHooks.Ready), static h => h.Id == $"{SampleId}.log-ready");
        Assert.Contains(sink.Entries, static e => e.Message.Contains("HelloHooks 已就绪", StringComparison.Ordinal));
        Assert.Equal([TestPlugin.IdOf<AlphaPlugin>(), SampleId], site.Shell.Plugins.Select(static p => p.Context.Id));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task DisableAsync(TestSite site)
    {
        var result = await site.ReloadAsync([typeof(AlphaPlugin)], Ct);
        Assert.True(result.Succeeded, result.Error?.Message);
        await result.Retirement!.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.DoesNotContain(site.Shell.Plugins, static p => p.Context.Id == SampleId);
        Assert.DoesNotContain(site.Shell.Plugins, static p => p.Context.Id == ReplacementId);
    }

    /// <summary>固定插件与程序集身份，仅改变钩子实现，生成不同的真实 DLL。</summary>
    private static byte[] CompileReplacement(string marker) => PrivateDependencyPlugins.Emit(
        Path.GetFileNameWithoutExtension(ReplacementAssembly),
        $$"""
        [assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
        [assembly: NetPress.Plugins.PluginEntry(typeof(Acme.DevReplacement))]
        namespace Acme;
        public sealed class DevReplacement : NetPress.Plugin
        {
            public override void Configure(NetPress.IShellBuilder shell) => shell.Hooks.Filter(
                NetPress.Contents.ContentHooks.Title, static (title, _) => title + "[{{marker}}]", id: "replacement");
        }
        """,
        PrivateDependencyPlugins.PlatformReferences());

    /// <summary>在独立栈帧启用和替换插件；仅真实文件事件与可控时钟驱动热替换。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task ReplaceDevelopmentAsync(TestSite site, ShellFixture fixture, LogSink sink, string development, byte[] v2)
    {
        var available = Assert.Single(site.Catalog.Find(ReplacementId));
        var descriptor = site.DescriptorFor([typeof(AlphaPlugin)]) with
        {
            Plugins = [new PluginRef(TestPlugin.IdOf<AlphaPlugin>(), NuGet.Versioning.SemanticVersion.Parse("1.0.0")), new PluginRef(ReplacementId, available.Version)],
        };
        var result = await site.ShellHost.ReloadAsync(descriptor, Ct);
        Assert.True(result.Succeeded, result.Error?.Message);
        var before = await AssertReplacementAsync(site, development, "v1");

        var watcher = ActivatorUtilities.CreateInstance<DevPluginWatcher>(site.HostServices);
        try
        {
            await watcher.StartAsync(Ct);

            // .NET 10 的后台服务异步安装监视器；触碰清单并等真实事件日志，避免 StartAsync 与写 DLL 竞争。
            // 此时不推进时钟，安静期不会结束，也不会提前重建 Shell。
            var manifest = Path.Combine(development, "plugin.json");
            var manifestWrite = File.GetLastWriteTimeUtc(manifest).AddSeconds(1);
            await TestFeed.WaitAsync(() =>
            {
                if (sink.Entries.Any(e => e.Category == typeof(DevPluginWatcher).FullName && e.Message.Contains(manifest, StringComparison.Ordinal)))
                {
                    return true;
                }

                File.SetLastWriteTimeUtc(manifest, manifestWrite);
                return false;
            }, () => "开发目录监视器尚未收到真实文件事件");

            var assemblyPath = Path.Combine(development, ReplacementAssembly);
            var previousWrite = File.GetLastWriteTimeUtc(assemblyPath);
            await File.WriteAllBytesAsync(assemblyPath, v2, Ct);
            File.SetLastWriteTimeUtc(assemblyPath, previousWrite.AddSeconds(1));

            await TestFeed.WaitAsync(() =>
            {
                fixture.Clock.Advance(TimeSpan.FromSeconds(1));
                return HasReplacementModule(site, before.Module);
            }, () => "真实开发目录监视器尚未替换程序集");

            var after = await AssertReplacementAsync(site, development, "v2");
            Assert.NotEqual(before.Module, after.Module);
            Assert.NotEqual(before.Path, after.Path);
            Assert.Equal(before.Context, after.Context);
        }
        finally
        {
            try
            {
                await watcher.StopAsync(Ct);
            }
            finally
            {
                watcher.Dispose();
            }
        }
    }

    /// <summary>短栈帧只返回模块比较结果，轮询不持有可回收程序集。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HasReplacementModule(TestSite site, Guid previous) =>
        site.Shell.Plugins.Single(static p => p.Context.Id == ReplacementId).Loaded.Assembly.ManifestModule.ModuleVersionId != previous;

    /// <summary>验证身份、影子镜像和钩子输出，只把字符串与 MVID 带回回收断言。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<(string Context, Guid Module, string Path)> AssertReplacementAsync(TestSite site, string development, string marker)
    {
        await using var scope = site.CreateScope();
        Assert.Equal("title[" + marker + "]", scope.ServiceProvider.GetRequiredService<IHooks>().Apply(ContentHooks.Title, "title", new ContentRef(1, "post")));
        var plugin = site.Shell.Plugins.Single(static p => p.Context.Id == ReplacementId);
        var loaded = plugin.Loaded;
        Assert.True(loaded.IsCollectible);
        Assert.Equal(ReplacementId, loaded.Descriptor.Id);
        Assert.Equal("1.0.0", loaded.Descriptor.Version.ToNormalizedString());
        Assert.Equal(PluginOrigin.Development, loaded.Descriptor.Origin);
        Assert.Equal("Acme.DevReplacement", loaded.Assembly.GetName().Name);
        Assert.Equal(new Version(1, 0, 0, 0), loaded.Assembly.GetName().Version);
        Assert.Equal($"plugin:{ReplacementId}@1.0.0", loaded.Context!.Name);
        Assert.StartsWith(Shadow, loaded.Directory, StringComparison.Ordinal);
        Assert.Equal(loaded.Directory, plugin.Context.Directory);
        Assert.Equal(Path.Combine(loaded.Directory, ReplacementAssembly), loaded.Assembly.Location);
        Assert.NotEqual(Path.Combine(development, ReplacementAssembly), loaded.Assembly.Location);
        Assert.NotEmpty(await File.ReadAllBytesAsync(loaded.Assembly.Location, Ct));
        return (loaded.Context.Name!, loaded.Assembly.ManifestModule.ModuleVersionId, loaded.Assembly.Location);
    }

    /// <summary>等待退休卸载后按数量与全部弱引用判定回收，同版本的上下文名不能区分代际。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task AssertAllCollectedAsync(PluginLoader loader, int expectedCount)
    {
        await TestFeed.WaitAsync(() => loader.Diagnostics().Unloaded.Count >= expectedCount, () => $"应卸载 {expectedCount} 个开发插件上下文");
        await Task.Yield();
        for (var i = 0; i < 10; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (loader.Diagnostics().Unloaded.All(static u => !u.IsAlive))
            {
                break;
            }

            await Task.Yield();
        }

        var unloaded = loader.Diagnostics().Unloaded;
        Assert.Equal(expectedCount, unloaded.Count);
        Assert.Equal(expectedCount - 1, unloaded.Count(static u => u.Name == $"plugin:{ReplacementId}@1.0.0"));
        Assert.All(unloaded, static u => Assert.False(u.IsAlive, $"开发插件上下文在 10 轮 GC 后仍未回收：{u.Name}"));
    }
}
