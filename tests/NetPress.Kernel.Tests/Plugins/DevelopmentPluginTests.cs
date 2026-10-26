using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Shells;
using NetPress.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>把示例插件 HelloHooks 当作开发目录里的插件：目录描述（并报告未编译的）、可回收上下文、影子副本、钩子生效、停用后卸载并被回收。</summary>
public sealed class DevelopmentPluginTests : IDisposable
{
    private const string SampleId = "netpress.samples.hello-hooks";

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

        // —— 步骤：开发目录里的插件进可回收上下文（影子副本）、钩子生效 ——
        await using var fixture = new ShellFixture();
        var sink = new LogSink();
        await using var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: k => k.ConfigurePlugins(o =>
            {
                o.DevPaths.Add(SampleDirectory);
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
    }
}
