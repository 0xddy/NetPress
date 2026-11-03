using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Shells;
using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 更新、回滚、包同步用的插件包与本地目录插件源：包 ID 与插件 ID 相同（装包、查版本都按插件 ID 走），
/// 主程序集默认借用示例插件；可传入自行编译的镜像，验证更新后真实程序集和行为发生变化。
/// </summary>
internal static class TestFeed
{
    /// <summary>被更新的插件（同时是包 ID 与安装目录名）。</summary>
    public const string PluginId = "acme.update";

    /// <summary>只装不启用的插件：让 1.1.0 的清单依赖它，审计过得去而 Shell 的 Resolve 步过不去。</summary>
    public const string HelperId = "acme.helper";

    /// <summary>拼一个包。</summary>
    /// <param name="version">版本。</param>
    /// <param name="pluginId">插件 ID（= 包 ID）。</param>
    /// <param name="dependencies">清单里的 <c>dependencies</c>（插件 ID 列表，约束一律 <c>*</c>）。</param>
    /// <param name="assemblyImage">主程序集镜像；为空时使用示例插件。</param>
    /// <returns>nupkg 内容。</returns>
    public static byte[] Package(string version, string pluginId = PluginId, IReadOnlyList<string>? dependencies = null, byte[]? assemblyImage = null)
    {
        var dependsOn = dependencies is { Count: > 0 }
            ? ",\n  \"dependencies\": { " + string.Join(", ", dependencies.Select(static d => $"\"{d}\": \"*\"")) + " }"
            : "";
        var manifest = $$"""
            {
              "id": "{{pluginId}}",
              "name": "更新测试插件",
              "version": "{{version}}",
              "assembly": "{{TestPackages.AssemblyFile}}"{{dependsOn}}
            }
            """;

        var package = TestPackages.BuildRaw(
        [
            ("plugin.json", Encoding.UTF8.GetBytes(manifest)),
            (TestPackages.LibPrefix + TestPackages.AssemblyFile, assemblyImage ?? File.ReadAllBytes(Path.Combine(TestPackages.SampleDirectory, TestPackages.AssemblyFile))),
            ($"{pluginId}.nuspec", Encoding.UTF8.GetBytes(Nuspec(pluginId, version))),
        ]);
        if (assemblyImage is null)
        {
            return package;
        }

        // 真程序集版本使用相同包内时间，覆盖 NuGet 可复现构建或同一 ZIP 时间粒度下的影子目录碰撞。
        using var buffer = new MemoryStream();
        buffer.Write(package);
        buffer.Position = 0;
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (var entry in zip.Entries)
            {
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>在 <c>{root}/feed</c> 下放若干版本的包，返回插件源目录。</summary>
    /// <param name="root">站点根目录。</param>
    /// <param name="versions">版本。</param>
    /// <returns>插件源目录。</returns>
    public static string WriteFeed(string root, params string[] versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var feed = Path.Combine(root, "feed");
        Directory.CreateDirectory(feed);
        foreach (var version in versions)
        {
            Publish(feed, Package(version), version);
        }

        return feed;
    }

    /// <summary>往插件源里再放一个包。</summary>
    /// <param name="feed">插件源目录。</param>
    /// <param name="package">包内容。</param>
    /// <param name="version">版本。</param>
    /// <param name="pluginId">插件 ID。</param>
    public static void Publish(string feed, byte[] package, string version, string pluginId = PluginId) =>
        File.WriteAllBytes(Path.Combine(feed, $"{pluginId}.{version}.nupkg"), package);

    /// <summary>一个只有内核的站点：插件装到 <c>{root}/plugins</c>，影子副本放 <c>{root}/shadow</c>，站点描述同步写进存储。</summary>
    /// <param name="fixture">夹具。</param>
    /// <param name="root">站点根目录。</param>
    /// <param name="configure">调整插件选项（插件源、同步开关、不可变部署）。</param>
    /// <param name="hostServices">往宿主容器里加服务。</param>
    /// <param name="kernel">再调整内核（Shell 选项等）。</param>
    /// <returns>站点。</returns>
    public static async Task<TestSite> CreateSiteAsync(ShellFixture fixture, string root, Action<PluginOptions>? configure = null, Action<IServiceCollection>? hostServices = null, Action<KernelBuilder>? kernel = null)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: builder =>
            {
                builder.ConfigurePlugins(options =>
                {
                    options.InstallDirectory = InstallRoot(root);
                    options.ShadowCopyDirectory = Path.Combine(root, "shadow");
                    configure?.Invoke(options);
                });
                kernel?.Invoke(builder);
            },
            hostServices: hostServices,
            cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            await site.Store.SaveAsync(site.Shell.Descriptor, TestContext.Current.CancellationToken);
            return site;
        }
        catch
        {
            await site.DisposeAsync();
            throw;
        }
    }

    /// <summary>把已安装的某个版本加进站点描述并启用（描述同步写进存储）。</summary>
    /// <param name="site">站点。</param>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">版本。</param>
    public static async Task EnableAsync(TestSite site, string pluginId, string version)
    {
        ArgumentNullException.ThrowIfNull(site);
        var ct = TestContext.Current.CancellationToken;
        await site.Catalog.RefreshAsync(ct);
        var descriptor = site.Shell.Descriptor with
        {
            Version = site.Shell.Descriptor.Version + 1,
            Plugins = [.. site.Shell.Descriptor.Plugins, new PluginRef(pluginId, SemanticVersion.Parse(version))],
        };

        var result = await site.ShellHost.ReloadAsync(descriptor, ct);

        Assert.True(result.Succeeded, result.Error?.Message);
        await site.Store.SaveAsync(descriptor, ct);
        Assert.Contains(site.Shell.Plugins, p => p.Context.Id == pluginId);
    }

    /// <summary>当前描述里某个插件的版本；不在描述里为 <see langword="null"/>。</summary>
    /// <param name="site">站点。</param>
    /// <param name="pluginId">插件 ID。</param>
    /// <returns>版本。</returns>
    public static string? EnabledVersion(TestSite site, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(site);
        foreach (var plugin in site.ShellHost.Current.Descriptor.Plugins)
        {
            if (plugin.Id == pluginId)
            {
                return plugin.Version.ToNormalizedString();
            }
        }

        return null;
    }

    /// <summary>安装目录。</summary>
    /// <param name="root">站点根目录。</param>
    /// <returns>目录。</returns>
    public static string InstallRoot(string root) => Path.Combine(root, "plugins");

    /// <summary>一个新的临时根目录。</summary>
    /// <returns>目录。</returns>
    public static string NewRoot() => Path.Combine(Path.GetTempPath(), "netpress-tests", Guid.NewGuid().ToString("N"));

    /// <summary>删掉临时根目录；影子副本可能还被锁着，删不掉就留给系统临时目录清理。</summary>
    /// <param name="root">目录。</param>
    public static void Cleanup(string root)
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
            // 加载上下文回收前程序集仍被锁定
        }
    }

    /// <summary>轮询等一个条件成立（熔断、回滚都在后台任务里跑）。</summary>
    /// <param name="condition">条件。</param>
    /// <param name="what">超时时报什么。</param>
    /// <param name="timeout">超时；缺省 30 秒。</param>
    public static async Task WaitAsync(Func<bool> condition, Func<string> what, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(what);
        var deadline = Environment.TickCount64 + (long)(timeout ?? TimeSpan.FromSeconds(30)).TotalMilliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                Assert.Fail("等不到：" + what());
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private static string Nuspec(string pluginId, string version) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
          <metadata>
            <id>{pluginId}</id>
            <version>{version}</version>
            <description>更新测试</description>
            <authors>netpress</authors>
          </metadata>
        </package>
        """;
}
