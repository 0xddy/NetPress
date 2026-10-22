using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Tests.Shells;
using NetPress.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 跨插件的契约程序集（清单 <c>exports</c>）：Events 示例导出 <c>NetPress.Samples.Events.Contracts</c>，
/// EventReminders 示例依赖它。两个插件各自私有加载，契约却只有一份——在导出者的上下文里。
/// 清单层面对 <c>exports</c> 的校验在 <see cref="PluginManifestTests"/> 里。
/// </summary>
public sealed class PluginExportsTests
{
    /// <summary>导出者（Events 示例）的插件 ID。</summary>
    private const string EventsId = "netpress.samples.events";

    /// <summary>依赖方（EventReminders 示例）的插件 ID。</summary>
    private const string RemindersId = "netpress.samples.event-reminders";

    /// <summary>导出的契约程序集简单名。</summary>
    private const string Contracts = "NetPress.Samples.Events.Contracts";

    /// <summary>包里放程序集的目录（安装时平铺到版本目录的根）。</summary>
    private const string LibPrefix = "lib/net10.0/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 导出的契约由依赖方从导出者的上下文解析()
    {
        var root = NewRoot();
        try
        {
            var sink = new LogSink();
            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root, sink);
            var installer = site.HostServices.GetRequiredService<IPluginInstaller>();

            // 1. 导出者先装：契约程序集随它一起进版本目录（清单 exports 里的名字必须在包里，否则 exports-missing）
            var events = await InstallAsync(installer, EventsPackage());
            Assert.True(events.Succeeded, Why(events));
            Assert.True(File.Exists(Path.Combine(events.Directory!, Contracts + ".dll")), "导出的契约程序集应当随导出者一起安装");

            // 2. 依赖方：编译期引用契约（Private=false），自己的输出与包里都没有它的副本
            var reminders = await InstallAsync(installer, RemindersPackage());
            Assert.True(reminders.Succeeded, Why(reminders));
            Assert.False(File.Exists(Path.Combine(reminders.Directory!, Contracts + ".dll")), "依赖方不该带契约程序集的私有副本：项目引用要写 Private=\"false\"");

            await EnableAsync(site, EventsId, RemindersId);

            var eventsPlugin = site.Shell.Plugins.Single(static p => p.Context.Id == EventsId);
            var remindersPlugin = site.Shell.Plugins.Single(static p => p.Context.Id == RemindersId);
            Assert.NotSame(eventsPlugin.Loaded.Context, remindersPlugin.Loaded.Context);

            // 3. 契约只在导出者的上下文里加载了一份；依赖方看到的就是那一份
            var contractsInEvents = eventsPlugin.Loaded.Context!.Assemblies.Single(static a => a.GetName().Name == Contracts);
            var seenByReminders = (Type)remindersPlugin.Loaded.EntryType.GetProperty("ContractType")!.GetValue(null)!;

            Assert.Same(contractsInEvents, seenByReminders.Assembly);
            Assert.DoesNotContain(remindersPlugin.Loaded.Context!.Assemblies, static a => a.GetName().Name == Contracts);

            // 4. 类型一致的后果：拿依赖方看到的那个接口类型去同一个容器里解析，取回的是导出者注册的实现
            await using (var scope = site.Shell.CreateScope())
            {
                var calendar = scope.ServiceProvider.GetRequiredService(seenByReminders);
                Assert.Same(eventsPlugin.Loaded.Assembly, calendar.GetType().Assembly);
            }

            // 5. 依赖方的就绪钩子已经用它查过一次，并把契约程序集的全名记进了日志
            Assert.Contains(sink.Entries, e => e.Message.StartsWith("事件提醒：", StringComparison.Ordinal) && e.Message.Contains(Contracts, StringComparison.Ordinal));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 没有启用依赖时依赖方不能启用()
    {
        // 依赖装着但没启用：解析阶段就拦住，旧 Shell 继续服务
        var root = NewRoot();
        try
        {
            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root, new LogSink());
            var installer = site.HostServices.GetRequiredService<IPluginInstaller>();
            var events = await InstallAsync(installer, EventsPackage());
            Assert.True(events.Succeeded, Why(events));
            var reminders = await InstallAsync(installer, RemindersPackage());
            Assert.True(reminders.Succeeded, Why(reminders));

            var result = await site.ShellHost.ReloadAsync(DescriptorWith(site, RemindersId), Ct);

            Assert.False(result.Succeeded, "依赖没启用时不该构建成功");
            Assert.Equal(ShellBuildStep.Resolve, result.Error!.Step);
            Assert.Equal(RemindersId, result.Error.PluginId);
            Assert.Contains(EventsId, result.Error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(site.Shell.Plugins, static p => p.Context.Id == RemindersId);
        }
        finally
        {
            Cleanup(root);
        }
    }

    /// <summary>导出者的包：自己的输出加上导出的契约程序集。</summary>
    private static byte[] EventsPackage() =>
        Package("NetPress.Samples.Events", Path.Combine(SampleDirectory("NetPress.Samples.Events.Contracts"), Contracts + ".dll"));

    /// <summary>依赖方的包：只有自己的输出，没有契约程序集。</summary>
    private static byte[] RemindersPackage() => Package("NetPress.Samples.EventReminders");

    /// <summary>示例插件的输出目录：与本测试程序集同一配置（artifacts/bin/{项目}/{debug|release}）。</summary>
    private static string SampleDirectory(string project)
    {
        var testDirectory = Path.GetDirectoryName(typeof(PluginExportsTests).Assembly.Location)!;
        var configuration = Path.GetFileName(testDirectory);
        return Path.GetFullPath(Path.Combine(testDirectory, "..", "..", project, configuration));
    }

    /// <summary>
    /// 把一个示例插件的输出目录打成 nupkg（与 <c>dotnet pack</c> 出来的插件包同一布局）：<c>plugin.json</c> 放根部，
    /// 程序集放 <c>lib/net10.0/</c>，安装时平铺到版本目录的根。
    /// </summary>
    /// <param name="project">项目名（= 输出目录名）。</param>
    /// <param name="alsoInclude">
    /// 额外塞进 <c>lib/</c> 的程序集。导出的契约由单独的项目编译，本该由插件构建 SDK 作为私有依赖带进导出者的
    /// 输出与包里；构建 SDK 的 <c>NetPressRemoveSharedAssemblies</c> 目前会把所有 copy-local 程序集一起摘掉，
    /// 所以这里直接从契约项目的输出目录取。
    /// </param>
    /// <returns>nupkg 内容。</returns>
    private static byte[] Package(string project, params string[] alsoInclude)
    {
        var directory = SampleDirectory(project);
        var manifest = Path.Combine(directory, "plugin.json");
        Assert.True(File.Exists(manifest), $"示例插件尚未编译：{directory}");

        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, "*.dll"))
        {
            files[Path.GetFileName(file)] = file;
        }

        foreach (var file in alsoInclude)
        {
            Assert.True(File.Exists(file), $"找不到要放进包里的文件：{file}");
            _ = files.TryAdd(Path.GetFileName(file), file);
        }

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add("plugin.json", manifest);
            foreach (var (name, path) in files)
            {
                Add(LibPrefix + name, path);
            }

            void Add(string entryPath, string file)
            {
                using var stream = zip.CreateEntry(entryPath, CompressionLevel.NoCompression).Open();
                stream.Write(File.ReadAllBytes(file));
            }
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// 一个完整站点：插件装到 <c>{root}/plugins</c>，影子副本放 <c>{root}/shadow</c>，站点描述同步写进存储
    /// （安装器按它判断启用状态）。Events 示例要注册内容类型与分类法，所以不能用只有内核的夹具。
    /// </summary>
    private static async Task<TestSite> CreateSiteAsync(ShellFixture fixture, string root, LogSink sink)
    {
        var site = await fixture.CreateSiteAsync(
            new TestSiteOptions(),
            plugins: [typeof(AlphaPlugin)],
            configure: kernel => kernel.ConfigurePlugins(options =>
            {
                options.InstallDirectory = Path.Combine(root, "plugins");
                options.ShadowCopyDirectory = Path.Combine(root, "shadow");
            }),
            hostServices: services => services.AddLogSink(sink),
            cancellationToken: Ct);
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

    /// <summary>当前站点描述加上几个已安装插件。</summary>
    private static ShellDescriptor DescriptorWith(TestSite site, params string[] ids) =>
        site.Shell.Descriptor with
        {
            Version = site.Shell.Descriptor.Version + 1,
            Plugins = [.. site.Shell.Descriptor.Plugins, .. ids.Select(id => new PluginRef(id, Assert.Single(site.Catalog.Find(id)).Version))],
        };

    /// <summary>启用几个已安装的插件。</summary>
    private static async Task EnableAsync(TestSite site, params string[] ids)
    {
        var descriptor = DescriptorWith(site, ids);

        var result = await site.ShellHost.ReloadAsync(descriptor, Ct);

        Assert.True(result.Succeeded, result.Error?.Message);
        await site.Store.SaveAsync(descriptor, Ct);
    }

    private static async Task<PluginInstallResult> InstallAsync(IPluginInstaller installer, byte[] package)
    {
        using var stream = new MemoryStream(package);
        return await installer.InstallAsync(stream, null, Ct);
    }

    /// <summary>失败时把审计发现一起报出来。</summary>
    private static string Why(PluginInstallResult result) => string.Join("；", result.Findings.Select(static f => $"{f.Severity} {f.Code}：{f.Message}"));

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "netpress-tests", Guid.NewGuid().ToString("N"));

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
            // 影子副本在加载上下文回收前仍被锁定，留给系统临时目录清理
        }
    }
}
