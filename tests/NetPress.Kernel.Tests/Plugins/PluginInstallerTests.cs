using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Shells;
using NetPress.Shells;
using NetPress.Testing;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 插件包安装器：上传安装并启用、哈希与布局与清单的校验、审计（宿主版本、依赖、冲突、共享程序集副本）与强制安装、
/// 要求签名与不可变部署、本地插件源的搜索与安装、卸载与已安装目录的问题。
/// </summary>
public sealed class PluginInstallerTests
{
    private const string SampleId = "netpress.samples.hello-hooks";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 安装上传的包并启用()
    {
        // 上传 nupkg：解包到 {安装目录}/{id}/{版本}/（lib/net10.0 平铺到根）、留包与元数据、刷新目录，再按版本启用
        var root = NewRoot();
        try
        {
            var package = TestPackages.Build();
            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root);
            var installer = Installer(site);

            var result = await InstallAsync(installer, package);

            Assert.True(result.Succeeded, Why(result));
            Assert.Equal(SampleId, result.Id);
            var directory = Path.Combine(InstallRoot(root), SampleId, result.Version!.ToNormalizedString());
            Assert.Equal(directory, result.Directory);
            Assert.True(File.Exists(Path.Combine(directory, "plugin.json")), "清单没有解包");
            Assert.True(File.Exists(Path.Combine(directory, TestPackages.AssemblyFile)), "主程序集没有平铺到版本目录的根");
            Assert.True(File.Exists(Path.Combine(directory, "package.nupkg")), "没有留下包文件");
            Assert.True(File.Exists(Path.Combine(directory, "install.json")), "没有写安装元数据");

            var installed = Assert.Single(installer.Installed());
            Assert.Equal(SampleId, installed.Id);
            Assert.Equal("upload", installed.Source);
            Assert.Equal(TestPackages.Sha256(package), installed.Sha256);
            Assert.Equal(directory, installed.Directory);

            var available = Assert.Single(site.Catalog.Find(SampleId));
            Assert.Equal(PluginOrigin.Installed, available.Origin);

            await EnableAsync(site, available);

            var plugin = site.Shell.Plugins.Single(static p => p.Context.Id == SampleId);
            Assert.False(plugin.Context.IsBuiltIn);
            Assert.Equal("NetPress.Samples.HelloHooks", plugin.Loaded.Assembly.GetName().Name);

            var again = await InstallAsync(installer, package);

            Assert.True(again.Succeeded, Why(again));
            Assert.True(again.Replaced, "同一版本重复安装应当覆盖");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 哈希与布局与清单的错误()
    {
        // 哈希不符、根目录没有 plugin.json、清单不是合法 JSON、没有主程序集、超过大小上限：都不落盘
        var root = NewRoot();
        try
        {
            var package = TestPackages.Build();
            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root);
            var installer = Installer(site);

            var hash = await InstallAsync(installer, package, new PluginInstallOptions { ExpectedSha256 = "deadbeef" });
            Assert.False(hash.Succeeded);
            Assert.Equal("hash", Assert.Single(hash.Errors).Code);
            Assert.Equal(TestPackages.Sha256(package), hash.Sha256);

            var noManifest = await InstallAsync(installer, TestPackages.BuildRaw([(TestPackages.LibPrefix + TestPackages.AssemblyFile, File.ReadAllBytes(Path.Combine(TestPackages.SampleDirectory, TestPackages.AssemblyFile)))]));
            Assert.Equal("layout", Assert.Single(noManifest.Errors).Code);

            var badManifest = await InstallAsync(installer, TestPackages.Build("""{ "id": 1 }"""));
            Assert.Equal("manifest", Assert.Single(badManifest.Errors).Code);

            var noAssembly = await InstallAsync(installer, TestPackages.Build(includeMainAssembly: false));
            Assert.Equal("layout", Assert.Single(noAssembly.Errors).Code);
            Assert.Equal(SampleId, noAssembly.Id);

            Assert.Empty(installer.Installed());

            await using var limited = await CreateSiteAsync(fixture, Path.Combine(root, "limited"), static options => options.MaxPackageSize = 1024);
            var tooLarge = await InstallAsync(Installer(limited), package);
            Assert.Equal("too-large", Assert.Single(tooLarge.Errors).Code);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 审计阻止与强制安装()
    {
        // 宿主版本不满足、依赖没装、与已启用的插件冲突都是错误级（Force 可越过）；带共享程序集的私有副本只是警告，且不解包
        var root = NewRoot();
        try
        {
            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root);
            var installer = Installer(site);

            var future = TestPackages.Build(Manifest("""
                "requires": { "netpress": ">=99.0.0" }
                """));
            var blocked = await InstallAsync(installer, future);
            Assert.False(blocked.Succeeded);
            Assert.Contains(blocked.Errors, static f => f.Code == "host-version");
            Assert.Empty(installer.Installed());

            var forced = await InstallAsync(installer, future, new PluginInstallOptions { Force = true });
            Assert.True(forced.Succeeded, Why(forced));
            Assert.Contains(forced.Findings, static f => f.Code == "host-version");
            Assert.Single(installer.Installed());

            var missing = await InstallAsync(installer, TestPackages.Build(Manifest("""
                "dependencies": { "acme.missing": "*" }
                """)));
            Assert.False(missing.Succeeded);
            Assert.Contains(missing.Errors, static f => f.Code == "dependency-missing");

            var alpha = TypePluginSource.Describe(typeof(AlphaPlugin)).Id;
            var conflicting = await InstallAsync(installer, TestPackages.Build(Manifest($$"""
                "conflicts": { "{{alpha}}": "*" }
                """)));
            Assert.False(conflicting.Succeeded);
            Assert.Contains(conflicting.Errors, static f => f.Code == "conflict");

            var shared = await InstallAsync(installer, TestPackages.Build(extra: [(TestPackages.LibPrefix + "NetPress.Sdk.dll", File.ReadAllBytes(typeof(Plugin).Assembly.Location))]));
            Assert.True(shared.Succeeded, Why(shared));
            Assert.Contains(shared.Findings, static f => f.Code == "shared-copy" && f.Severity == PluginAuditSeverity.Warning);
            Assert.True(File.Exists(Path.Combine(shared.Directory!, TestPackages.AssemblyFile)));
            Assert.False(File.Exists(Path.Combine(shared.Directory!, "NetPress.Sdk.dll")), "共享程序集的私有副本不应解包");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 要求签名与不可变部署()
    {
        // RequireSignedPackages：未签名的包不能装；AllowRuntimeInstall=false：谁也不能装
        var root = NewRoot();
        try
        {
            var package = TestPackages.Build();
            await using var fixture = new ShellFixture();

            await using var signed = await CreateSiteAsync(fixture, Path.Combine(root, "signed"), static options => options.RequireSignedPackages = true);
            var unsigned = await InstallAsync(Installer(signed), package);
            Assert.False(unsigned.Succeeded);
            Assert.Equal("signature", Assert.Single(unsigned.Errors).Code);
            Assert.Null(unsigned.Signature);
            Assert.Empty(Installer(signed).Installed());

            await using var frozen = await CreateSiteAsync(fixture, Path.Combine(root, "frozen"), static options => options.AllowRuntimeInstall = false);
            var refused = await InstallAsync(Installer(frozen), package);
            Assert.False(refused.Succeeded);
            Assert.Equal("runtime-install-disabled", Assert.Single(refused.Errors).Code);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 本地插件源的搜索与安装()
    {
        // 一个目录就是一个插件源：搜得到、按 ID 装得上（来源记成源名）；ID 或版本不在源里是 not-found；没有配源是 source
        var root = NewRoot();
        try
        {
            var feed = Path.Combine(root, "feed");
            Directory.CreateDirectory(feed);
            var package = TestPackages.Build();
            await File.WriteAllBytesAsync(Path.Combine(feed, $"{TestPackages.PackageId}.{TestPackages.SampleVersion}.nupkg"), package, Ct);

            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root, options => options.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed }));
            var installer = Installer(site);

            var found = await installer.SearchAsync("hello", cancellationToken: Ct);
            var listed = Assert.Single(found);
            Assert.Equal(TestPackages.PackageId, listed.Id);
            Assert.Equal("local", listed.Source);

            var result = await installer.InstallAsync(TestPackages.PackageId, cancellationToken: Ct);
            Assert.True(result.Succeeded, Why(result));
            Assert.Equal(SampleId, result.Id);
            var installed = Assert.Single(installer.Installed());
            Assert.Equal("local", installed.Source);
            Assert.Equal(TestPackages.Sha256(package), installed.Sha256);

            var unknown = await installer.InstallAsync("acme.nope", cancellationToken: Ct);
            Assert.Equal("not-found", Assert.Single(unknown.Errors).Code);

            var unknownVersion = await installer.InstallAsync(TestPackages.PackageId, "9.9.9", cancellationToken: Ct);
            Assert.Equal("not-found", Assert.Single(unknownVersion.Errors).Code);

            await using var sourceless = await CreateSiteAsync(fixture, Path.Combine(root, "sourceless"));
            var noSource = await Installer(sourceless).InstallAsync(TestPackages.PackageId, cancellationToken: Ct);
            Assert.Equal("source", Assert.Single(noSource.Errors).Code);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 卸载与已安装目录的问题()
    {
        // 启用着的不能卸载（先停用）；停用后卸载删目录、元数据与目录项一起消失；目录名与清单 id 不一致算目录问题
        var root = NewRoot();
        try
        {
            var package = TestPackages.Build();
            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root);
            var installer = Installer(site);

            var result = await InstallAsync(installer, package);
            Assert.True(result.Succeeded, Why(result));
            await EnableAsync(site, Assert.Single(site.Catalog.Find(SampleId)));

            var busy = await installer.UninstallAsync(SampleId, cancellationToken: Ct);
            Assert.False(busy.Succeeded);
            Assert.Contains("停用", busy.Message!, StringComparison.Ordinal);
            Assert.True(Directory.Exists(result.Directory));

            var disabled = await site.ReloadAsync([typeof(AlphaPlugin)], Ct);
            Assert.True(disabled.Succeeded, disabled.Error?.Message);
            await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
            await disabled.Retirement!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            Assert.DoesNotContain(site.Store.Current!.Plugins, static p => p.Id == SampleId);
            var removed = await installer.UninstallAsync(SampleId, cancellationToken: Ct);
            Assert.True(removed.Succeeded, removed.Message);
            Assert.Null(removed.Message);
            Assert.False(Directory.Exists(Path.Combine(InstallRoot(root), SampleId)), "卸载后版本目录应当删掉");
            Assert.Empty(installer.Installed());
            Assert.Empty(site.Catalog.Find(SampleId));

            var wrong = Path.Combine(InstallRoot(root), "wrong-name", "1.0.0");
            Directory.CreateDirectory(wrong);
            await File.WriteAllTextAsync(Path.Combine(wrong, "plugin.json"), TestPackages.ReadSampleManifest(), Ct);
            await File.WriteAllBytesAsync(Path.Combine(wrong, TestPackages.AssemblyFile), [0], Ct);

            await site.Catalog.RefreshAsync(Ct);

            Assert.Contains(site.Catalog.Problems, static p => p.Message.Contains("wrong-name", StringComparison.Ordinal));
            Assert.Empty(site.Catalog.Find(SampleId));
        }
        finally
        {
            Cleanup(root);
        }
    }

    /// <summary>示例插件的清单，末尾按需加一段属性（requires / dependencies / conflicts）。</summary>
    private static string Manifest(string property) =>
        $$"""
        {
          "id": "{{SampleId}}",
          "name": "HelloHooks 示例",
          "version": "{{TestPackages.SampleVersion}}",
          "assembly": "{{TestPackages.AssemblyFile}}",
          {{property}}
        }
        """;

    /// <summary>一个只有内核的站点：插件装到 <c>{root}/plugins</c>，影子副本放 <c>{root}/shadow</c>，站点描述同步写进存储（安装器按它判断启用状态）。</summary>
    private static async Task<TestSite> CreateSiteAsync(ShellFixture fixture, string root, Action<PluginOptions>? configure = null)
    {
        var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: kernel => kernel.ConfigurePlugins(options =>
            {
                options.InstallDirectory = InstallRoot(root);
                options.ShadowCopyDirectory = Path.Combine(root, "shadow");
                configure?.Invoke(options);
            }),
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

    /// <summary>把已安装的某个版本加进站点描述并启用。</summary>
    private static async Task EnableAsync(TestSite site, PluginDescriptor available)
    {
        var descriptor = site.Shell.Descriptor with
        {
            Version = site.Shell.Descriptor.Version + 1,
            Plugins = [.. site.Shell.Descriptor.Plugins, new PluginRef(available.Id, available.Version)],
        };

        var result = await site.ShellHost.ReloadAsync(descriptor, Ct);

        Assert.True(result.Succeeded, result.Error?.Message);
        await site.Store.SaveAsync(descriptor, Ct);
        Assert.Contains(site.Shell.Plugins, p => p.Context.Id == available.Id);
    }

    private static IPluginInstaller Installer(TestSite site) => site.HostServices.GetRequiredService<IPluginInstaller>();

    private static async Task<PluginInstallResult> InstallAsync(IPluginInstaller installer, byte[] package, PluginInstallOptions? options = null)
    {
        using var stream = new MemoryStream(package);
        return await installer.InstallAsync(stream, options, Ct);
    }

    /// <summary>失败时把审计发现一起报出来。</summary>
    private static string Why(PluginInstallResult result) => string.Join("；", result.Findings.Select(static f => $"{f.Severity} {f.Code}：{f.Message}"));

    private static string InstallRoot(string root) => Path.Combine(root, "plugins");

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
