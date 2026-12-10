using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Tests.Shells;
using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 插件包安装器：上传安装并启用（同一版本重复安装覆盖）；安装校验——哈希、布局、清单、大小上限不落盘，审计（宿主版本、依赖、冲突）阻止而 Force 越过、
/// 共享程序集的私有副本只警告且不解包，要求签名与不可变部署拒绝；本地插件源的搜索与安装、卸载（启用着的先停用、卸载后目录与目录项消失）与已安装目录的问题；
/// 卸载时调用入口类的卸载回调（删数据与不删数据、回调抛异常照样删包只记日志）；从地址安装（本机起静态文件服务器：内网地址缺省拒绝、跳转到内网也拒绝、
/// 放开后跟着跳转装上、404、声明超限、哈希不符）。
/// </summary>
public sealed class PluginInstallerTests : IClassFixture<UninstallCallbackPlugin>
{
    private const string SampleId = "netpress.samples.hello-hooks";

    private readonly UninstallCallbackPlugin _uninstallable;

    public PluginInstallerTests(UninstallCallbackPlugin uninstallable)
    {
        ArgumentNullException.ThrowIfNull(uninstallable);
        _uninstallable = uninstallable;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 安装上传的包并启用()
    {
        // 上传 nupkg：解包到 {安装目录}/{id}/{版本}/（lib/net10.0 平铺到根，wwwroot 等原样）、留包与元数据、刷新目录，再按版本启用
        var root = NewRoot();
        try
        {
            var package = TestPackages.Build(extra: [("wwwroot/admin/hello.js", System.Text.Encoding.UTF8.GetBytes("export default () => () => {};\n"))]);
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
            Assert.True(File.Exists(Path.Combine(directory, "wwwroot", "admin", "hello.js")), "包里 lib 之外的文件（wwwroot）没有原样解包，JS 应用页的模块就出不去");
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

            // 强制越过审计仍要构建候选。候选失败后，同版本原目录和当前运行时都要恢复。
            var running = site.ShellHost.Current;
            var broken = TestPackages.Build(Manifest("\"dependencies\": { \"netpress.missing\": \"*\" }"));
            var rejected = await InstallAsync(installer, broken, new PluginInstallOptions { Force = true });
            Assert.False(rejected.Succeeded);
            Assert.Contains(rejected.Errors, static f => f.Code == "activation");
            Assert.Same(running, site.ShellHost.Current);
            Assert.Equal(TestPackages.Sha256(package), Assert.Single(installer.Installed()).Sha256);
            Assert.Equal(package, await File.ReadAllBytesAsync(Path.Combine(directory, "package.nupkg"), Ct));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 随附插件可启停并切换到安装版()
    {
        var root = NewRoot();
        try
        {
            var bundledRoot = Path.Combine(root, "bundled-plugins");
            var bundledDirectory = Path.Combine(bundledRoot, SampleId);
            Directory.CreateDirectory(bundledDirectory);
            File.Copy(Path.Combine(TestPackages.SampleDirectory, TestPackages.AssemblyFile), Path.Combine(bundledDirectory, TestPackages.AssemblyFile));
            File.Copy(Path.Combine(TestPackages.SampleDirectory, "plugin.json"), Path.Combine(bundledDirectory, "plugin.json"));
            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root, hostServices: services =>
                services.AddSingleton<IPluginSource>(new BundledPluginSource(bundledRoot)));

            var defaults = await site.ShellHost.CreateDefaultDescriptorAsync(cancellationToken: Ct);
            Assert.DoesNotContain(defaults.Plugins, static p => p.Id == SampleId);
            var bundled = Assert.Single(site.Catalog.Find(SampleId));
            Assert.Equal(PluginOrigin.Bundled, bundled.Origin);
            await EnableAsync(site, bundled);
            Assert.Equal(PluginOrigin.Bundled, site.Shell.Plugins.Single(static p => p.Context.Id == SampleId).Loaded.Descriptor.Origin);

            var installedVersion = new SemanticVersion(bundled.Version.Major, bundled.Version.Minor, bundled.Version.Patch + 1);
            var package = TestPackages.Build(Manifest("\"description\": \"安装版\"", installedVersion.ToNormalizedString()));
            var installer = Installer(site);
            var installed = await InstallAsync(installer, package);

            Assert.True(installed.Succeeded, Why(installed));
            Assert.NotNull(installed.Switched);
            Assert.True(installed.Switched.Succeeded);
            Assert.Equal([PluginOrigin.Installed, PluginOrigin.Bundled], site.Catalog.Find(SampleId).Select(static p => p.Origin));
            var active = site.Shell.Plugins.Single(static p => p.Context.Id == SampleId);
            Assert.Equal(PluginOrigin.Installed, active.Loaded.Descriptor.Origin);
            Assert.Equal(installedVersion, active.Context.Version);

            var disabled = await site.ShellHost.ReloadAsync(defaults with { Version = site.Shell.Descriptor.Version + 1 }, Ct);
            Assert.True(disabled.Succeeded, disabled.Error?.Message);
            Assert.DoesNotContain(site.Shell.Plugins, static p => p.Context.Id == SampleId);
            await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
            var removed = await installer.UninstallAsync(SampleId, installedVersion, Ct);
            Assert.True(removed.Succeeded, removed.Message);
            Assert.Equal(PluginOrigin.Bundled, Assert.Single(site.Catalog.Find(SampleId)).Origin);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 安装校验_哈希布局清单_审计阻止与强制_要求签名与不可变部署()
    {
        var root = NewRoot();
        try
        {
            var package = TestPackages.Build();
            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root);
            var installer = Installer(site);

            // —— 步骤：哈希不符、根目录没有 plugin.json、清单不是合法 JSON、没有主程序集、超过大小上限：都不落盘 ——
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

            // —— 步骤：宿主版本不满足、依赖没装、与已启用的插件冲突都是错误级（Force 可越过） ——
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

            // —— 步骤：带共享程序集的私有副本只是警告，且不解包 ——
            var shared = await InstallAsync(installer, TestPackages.Build(extra: [(TestPackages.LibPrefix + "NetPress.Sdk.dll", File.ReadAllBytes(typeof(Plugin).Assembly.Location))]));
            Assert.True(shared.Succeeded, Why(shared));
            Assert.Contains(shared.Findings, static f => f.Code == "shared-copy" && f.Severity == PluginAuditSeverity.Warning);
            Assert.True(File.Exists(Path.Combine(shared.Directory!, TestPackages.AssemblyFile)));
            Assert.False(File.Exists(Path.Combine(shared.Directory!, "NetPress.Sdk.dll")), "共享程序集的私有副本不应解包");

            // —— 步骤：RequireSignedPackages：未签名的包不能装；AllowRuntimeInstall=false：谁也不能装 ——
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
    public async Task 本地插件源的搜索与安装_卸载与已安装目录的问题()
    {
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

            // —— 步骤：一个目录就是一个插件源：搜得到、按 ID 装得上（来源记成源名） ——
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

            // —— 步骤：ID 或版本不在源里是 not-found；没有配源是 source ——
            var unknown = await installer.InstallAsync("acme.nope", cancellationToken: Ct);
            Assert.Equal("not-found", Assert.Single(unknown.Errors).Code);

            var unknownVersion = await installer.InstallAsync(TestPackages.PackageId, "9.9.9", cancellationToken: Ct);
            Assert.Equal("not-found", Assert.Single(unknownVersion.Errors).Code);

            await using var sourceless = await CreateSiteAsync(fixture, Path.Combine(root, "sourceless"));
            var noSource = await Installer(sourceless).InstallAsync(TestPackages.PackageId, cancellationToken: Ct);
            Assert.Equal("source", Assert.Single(noSource.Errors).Code);

            // —— 步骤：启用着的不能卸载（先停用）；停用后卸载删目录、元数据与目录项一起消失 ——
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

            // —— 步骤：目录名与清单 id 不一致算目录问题 ——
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

    [Fact]
    public async Task 从地址安装_内网地址缺省拒绝含跳转_放开后装上_下载失败超限与哈希不符()
    {
        // 本机起一个静态文件服务器（127.0.0.1，随机端口）：包、跳到包的地址、跳到另一个内网地址的地址、声明 10 GB 的包；没映射的路径 404
        var root = NewRoot();
        try
        {
            var package = TestPackages.Build();
            await using var server = await StartPackageServerAsync(package);
            var port = new Uri(server.Urls.First()).Port;
            var url = (string path) => new Uri($"http://127.0.0.1:{port}/{path}");

            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root);
            await using var open = await CreateSiteAsync(fixture, Path.Combine(root, "open"), static options => options.AllowPrivatePackageUrls = true);
            var installer = Installer(site);

            // —— 步骤：缺省不连本机与内网地址：连接时挡下（private-address），不落盘 ——
            var refused = await installer.InstallFromUrlAsync(url("acme.nupkg"), cancellationToken: Ct);
            Assert.False(refused.Succeeded);
            Assert.Equal("private-address", Assert.Single(refused.Errors).Code);

            // —— 步骤：入口地址当作公网时，跳转到另一个内网地址照样被挡（每一跳都在连接时核对）；不是 http / https 的地址是 url ——
            site.HostServices.GetRequiredService<PackagePipeline>().TreatAsPublic = endpoint => endpoint.Port == port && endpoint.Address.Equals(IPAddress.Loopback);
            var hop = await installer.InstallFromUrlAsync(url("hop.nupkg"), cancellationToken: Ct);
            Assert.Equal("private-address", Assert.Single(hop.Errors).Code);
            Assert.Contains("127.0.0.2", hop.Errors.Single().Message, StringComparison.Ordinal);
            Assert.Equal("url", Assert.Single((await installer.InstallFromUrlAsync(new Uri("ftp://127.0.0.1/acme.nupkg"), cancellationToken: Ct)).Errors).Code);
            Assert.Empty(installer.Installed());

            // —— 步骤：打开 AllowPrivatePackageUrls 后装上：跟了跳转，来源记成给的地址（去掉用户信息） ——
            var openInstaller = Installer(open);
            var installed = await openInstaller.InstallFromUrlAsync(new Uri($"http://user:secret@127.0.0.1:{port}/latest.nupkg"), cancellationToken: Ct);
            Assert.True(installed.Succeeded, Why(installed));
            Assert.Equal(SampleId, installed.Id);
            Assert.Equal(TestPackages.Sha256(package), installed.Sha256);
            var record = Assert.Single(openInstaller.Installed());
            Assert.Equal(url("latest.nupkg").ToString(), record.Source);

            // —— 步骤：404 是 download（带状态码）；声明的 Content-Length 超过上限不下（too-large）；期望哈希不符是 hash ——
            var missing = await openInstaller.InstallFromUrlAsync(url("missing.nupkg"), cancellationToken: Ct);
            var notFound = Assert.Single(missing.Errors);
            Assert.Equal("download", notFound.Code);
            Assert.Contains("404", notFound.Message, StringComparison.Ordinal);

            var huge = await openInstaller.InstallFromUrlAsync(url("huge.nupkg"), cancellationToken: Ct);
            Assert.Equal("too-large", Assert.Single(huge.Errors).Code);

            var mismatch = await openInstaller.InstallFromUrlAsync(url("acme.nupkg"), new PluginInstallOptions { ExpectedSha256 = new string('0', 64) }, Ct);
            Assert.Equal("hash", Assert.Single(mismatch.Errors).Code);
            Assert.Equal(TestPackages.Sha256(package), mismatch.Sha256);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 卸载回调_删数据_不删数据_回调抛异常照样删包只记日志()
    {
        // 删包之前先临时加载入口类，在当前 Shell 的作用域里调 OnUninstallingAsync；deleteData 一路传到上下文，再逐个调 IPluginDataEraser
        var root = NewRoot();
        UninstallCallbackPlugin.ClearMarkers();
        try
        {
            var eraser = new RecordingEraser();
            var sink = new LogSink();
            await using var fixture = new ShellFixture();
            await using var site = await CreateSiteAsync(fixture, root, hostServices: services => services.AddSingleton<IPluginDataEraser>(eraser).AddLogSink(sink));

            // —— 步骤：删数据：回调收到 deleteData，核心再调数据擦除器 ——
            var directory = _uninstallable.InstallInto(InstallRoot(root));
            await site.Catalog.RefreshAsync(Ct);
            Assert.Single(site.Catalog.Find(UninstallCallbackPlugin.Id));

            var erased = await Installer(site).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: true, Ct);

            Assert.True(erased.Succeeded, erased.Message);
            Assert.Equal($"deleteData=True;context=True;plugin={UninstallCallbackPlugin.Id}", UninstallCallbackPlugin.Marker);
            Assert.Equal([UninstallCallbackPlugin.Id], eraser.Erased);
            Assert.False(Directory.Exists(directory), "卸载后版本目录应当删掉");
            Assert.Empty(site.Catalog.Find(UninstallCallbackPlugin.Id));

            // —— 步骤：不删数据时回调照调但不清数据 ——
            UninstallCallbackPlugin.ClearMarkers();
            _uninstallable.InstallInto(InstallRoot(root));
            await site.Catalog.RefreshAsync(Ct);

            var kept = await Installer(site).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: false, Ct);

            Assert.True(kept.Succeeded, kept.Message);
            Assert.Equal($"deleteData=False;context=False;plugin={UninstallCallbackPlugin.Id}", UninstallCallbackPlugin.Marker);
            Assert.Equal([UninstallCallbackPlugin.Id], eraser.Erased);

            // —— 步骤：卸载回调抛异常时照样删包，只记一条告警 ——
            UninstallCallbackPlugin.ClearMarkers();
            UninstallCallbackPlugin.MakeCallbackThrow();
            directory = _uninstallable.InstallInto(InstallRoot(root));
            await site.Catalog.RefreshAsync(Ct);

            var survived = await Installer(site).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: false, Ct);

            Assert.True(survived.Succeeded, survived.Message);
            Assert.NotNull(survived.Warning);
            Assert.Contains("卸载回调执行失败", survived.Warning, StringComparison.Ordinal);
            Assert.NotNull(UninstallCallbackPlugin.Marker);
            Assert.False(Directory.Exists(directory), "回调失败也要照常删包");
            var failure = Assert.Single(sink.Entries, static e => e.Message.Contains("卸载回调失败", StringComparison.Ordinal));
            Assert.Contains(UninstallCallbackPlugin.Id, failure.Message, StringComparison.Ordinal);
            Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, failure.Level);

            // —— 步骤：多版本并存时卸载旧版本拒绝删数据，不删数据时只删该版本包且不触发卸载回调或数据擦除 ——
            UninstallCallbackPlugin.ClearMarkers();
            var v1Dir = _uninstallable.InstallInto(InstallRoot(root), "1.0.0");
            var v2Dir = _uninstallable.InstallInto(InstallRoot(root), "2.0.0");
            await site.Catalog.RefreshAsync(Ct);
            Assert.Equal(2, site.Catalog.Find(UninstallCallbackPlugin.Id).Count);

            var refusedDeleteData = await Installer(site).UninstallAsync(UninstallCallbackPlugin.Id, NuGet.Versioning.SemanticVersion.Parse("1.0.0"), deleteData: true, Ct);
            Assert.False(refusedDeleteData.Succeeded);
            Assert.Equal("other-versions-installed", refusedDeleteData.Code);
            Assert.True(Directory.Exists(v1Dir));
            Assert.True(Directory.Exists(v2Dir));
            Assert.Null(UninstallCallbackPlugin.Marker);
            Assert.Equal([UninstallCallbackPlugin.Id], eraser.Erased);

            var removedOldOnly = await Installer(site).UninstallAsync(UninstallCallbackPlugin.Id, NuGet.Versioning.SemanticVersion.Parse("1.0.0"), deleteData: false, Ct);
            Assert.True(removedOldOnly.Succeeded, removedOldOnly.Message);
            Assert.False(Directory.Exists(v1Dir));
            Assert.True(Directory.Exists(v2Dir));
            Assert.Null(UninstallCallbackPlugin.Marker);
            Assert.Equal([UninstallCallbackPlugin.Id], eraser.Erased);

            // —— 步骤：共享包存储删除失败时中止卸载并保留本地目录，仅存于共享存储的残留包也能被彻底清除 ——
            var store = new StubPackageStore();
            await using var sharedSite = await CreateSiteAsync(
                fixture,
                Path.Combine(root, "shared"),
                hostServices: services => services.AddSingleton<IPluginPackageStore>(store));
            var sharedDir = _uninstallable.InstallInto(InstallRoot(Path.Combine(root, "shared")), "1.0.0");
            store.Add(UninstallCallbackPlugin.Id, "1.0.0");
            store.FailRemove = true;
            var storeFailed = await Installer(sharedSite).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: false, Ct);
            Assert.False(storeFailed.Succeeded);
            Assert.Equal("package-store", storeFailed.Code);
            Assert.True(Directory.Exists(sharedDir), "共享存储删除失败时不应先删本地目录导致重启拉回幽灵包");

            store.FailRemove = false;
            Directory.Delete(sharedDir, recursive: true);
            var remoteOnly = await Installer(sharedSite).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: false, Ct);
            Assert.True(remoteOnly.Succeeded, remoteOnly.Message);
            Assert.Empty(await store.ListAsync(Ct));

            // —— 步骤：deleteData=true 严禁回调或擦除失败仍删包；修复后可重试成功 ——
            UninstallCallbackPlugin.ClearMarkers();
            UninstallCallbackPlugin.MakeCallbackThrow();
            var strictRoot = Path.Combine(root, "strict");
            var strictStore = new StubPackageStore();
            var strictEraser = new RecordingEraser();
            await using var strictSite = await CreateSiteAsync(
                fixture,
                strictRoot,
                hostServices: services => services
                    .AddSingleton<IPluginPackageStore>(strictStore)
                    .AddSingleton<IPluginDataEraser>(strictEraser));
            var strictDir = _uninstallable.InstallInto(InstallRoot(strictRoot), "1.0.0");
            strictStore.Add(UninstallCallbackPlugin.Id, "1.0.0");
            await strictSite.Catalog.RefreshAsync(Ct);

            var callbackFailedStrict = await Installer(strictSite).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: true, Ct);
            Assert.False(callbackFailedStrict.Succeeded);
            Assert.Equal("cleanup-failed", callbackFailedStrict.Code);
            Assert.True(Directory.Exists(strictDir), "deleteData=true 回调失败必须保留本地包以便排查重试");
            Assert.Single(await strictStore.ListAsync(Ct));
            Assert.Empty(strictEraser.Erased);

            // 修复回调但擦除器抛错 → 仍中止并保留共享包与本地目录
            UninstallCallbackPlugin.ClearMarkers();
            strictEraser.FailErase = true;
            var eraseFailedStrict = await Installer(strictSite).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: true, Ct);
            Assert.False(eraseFailedStrict.Succeeded);
            Assert.Equal("cleanup-failed", eraseFailedStrict.Code);
            Assert.True(Directory.Exists(strictDir));
            Assert.Single(await strictStore.ListAsync(Ct));

            // 擦除器恢复但共享存储删除失败 → 报告数据已清且引导仅删包重试
            strictEraser.FailErase = false;
            strictStore.FailRemove = true;
            var storeFailedAfterCleanup = await Installer(strictSite).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: true, Ct);
            Assert.False(storeFailedAfterCleanup.Succeeded);
            Assert.Equal("package-store", storeFailedAfterCleanup.Code);
            Assert.Contains("数据已清理", storeFailedAfterCleanup.Message, StringComparison.Ordinal);
            Assert.True(Directory.Exists(strictDir));
            Assert.Single(strictEraser.Erased);

            // 共享存储恢复后，按仅删包重试收尾（或再次 deleteData=true 亦可幂等完成）
            strictStore.FailRemove = false;
            var finishedAfterStore = await Installer(strictSite).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: false, Ct);
            Assert.True(finishedAfterStore.Succeeded, finishedAfterStore.Message);
            Assert.False(Directory.Exists(strictDir));
            Assert.Empty(await strictStore.ListAsync(Ct));

            // —— 步骤：存在随附版（已启用 / 停用）时，deleteData=true 卸载覆盖包必须被拒；deleteData=false 跳过整插件回调 ——
            UninstallCallbackPlugin.ClearMarkers();
            var bundledRoot = Path.Combine(root, "bundled-host");
            var bundledDir = Path.Combine(bundledRoot, "bundled-plugins");
            var bundledEraser = new RecordingEraser();
            _uninstallable.InstallInto(bundledDir, "1.0.0", flatBundled: true);
            await using var bundledSite = await CreateSiteAsync(
                fixture,
                bundledRoot,
                configure: o => o.ShadowCopyDirectory = Path.Combine(bundledRoot, "shadow"),
                hostServices: services => services
                    .AddSingleton<IPluginSource>(new BundledPluginSource(bundledDir))
                    .AddSingleton<IPluginDataEraser>(bundledEraser));
            await bundledSite.Catalog.RefreshAsync(Ct);
            var bundledDescriptor = Assert.Single(bundledSite.Catalog.Find(UninstallCallbackPlugin.Id), static d => d.Origin == PluginOrigin.Bundled);
            await EnableAsync(bundledSite, bundledDescriptor);
            var overrideDir = _uninstallable.InstallInto(InstallRoot(bundledRoot), "2.0.0");
            await bundledSite.Catalog.RefreshAsync(Ct);

            var activeBundledBlocked = await Installer(bundledSite).UninstallAsync(
                UninstallCallbackPlugin.Id,
                NuGet.Versioning.SemanticVersion.Parse("2.0.0"),
                deleteData: true,
                Ct);
            Assert.False(activeBundledBlocked.Succeeded);
            Assert.Equal("enabled", activeBundledBlocked.Code);
            Assert.True(Directory.Exists(overrideDir));
            Assert.Null(UninstallCallbackPlugin.Marker);
            Assert.Empty(bundledEraser.Erased);

            // 停用随附版后仍存在随附版：deleteData=true 仍拒绝，deleteData=false 只删覆盖包且不跑整插件回调
            var disableBundled = await bundledSite.ReloadAsync([typeof(AlphaPlugin)], Ct);
            Assert.True(disableBundled.Succeeded, disableBundled.Error?.Message);
            await bundledSite.Store.SaveAsync(bundledSite.Shell.Descriptor, Ct);

            var inactiveBundledBlocked = await Installer(bundledSite).UninstallAsync(
                UninstallCallbackPlugin.Id,
                NuGet.Versioning.SemanticVersion.Parse("2.0.0"),
                deleteData: true,
                Ct);
            Assert.False(inactiveBundledBlocked.Succeeded);
            Assert.Equal("other-versions-installed", inactiveBundledBlocked.Code);
            Assert.Null(UninstallCallbackPlugin.Marker);
            Assert.Empty(bundledEraser.Erased);

            var removedOverrideOnly = await Installer(bundledSite).UninstallAsync(
                UninstallCallbackPlugin.Id,
                NuGet.Versioning.SemanticVersion.Parse("2.0.0"),
                deleteData: false,
                Ct);
            Assert.True(removedOverrideOnly.Succeeded, removedOverrideOnly.Message);
            Assert.False(Directory.Exists(overrideDir));
            Assert.Null(UninstallCallbackPlugin.Marker);
            Assert.Empty(bundledEraser.Erased);

            // —— 步骤：deleteData=true 下 Shell 未就绪返回 not-ready；仅剩远端包返回 cleanup-unavailable ——
            var unreadyRoot = Path.Combine(root, "unready");
            var unreadyServices = new ServiceCollection();
            unreadyServices.AddLogging();
            unreadyServices.AddSingleton(TimeProvider.System);
            unreadyServices.AddSingleton<IShellDescriptorStore>(new InMemoryShellDescriptorStore());
            unreadyServices.AddSingleton<IPluginDataEraser>(strictEraser);
            unreadyServices.AddNetPressKernel(configure: kernel => kernel.ConfigurePlugins(options =>
            {
                options.InstallDirectory = InstallRoot(unreadyRoot);
                options.ShadowCopyDirectory = Path.Combine(unreadyRoot, "shadow");
            }));
            await using (var unreadyProvider = unreadyServices.BuildServiceProvider())
            {
                var unreadyDir = _uninstallable.InstallInto(InstallRoot(unreadyRoot), "1.0.0");
                var unreadyResult = await unreadyProvider.GetRequiredService<IPluginInstaller>()
                    .UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: true, Ct);
                Assert.False(unreadyResult.Succeeded);
                Assert.Equal("not-ready", unreadyResult.Code);
                Assert.True(Directory.Exists(unreadyDir));
            }

            strictStore.Add(UninstallCallbackPlugin.Id, "1.0.0");
            var remoteOnlyStrict = await Installer(strictSite).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: true, Ct);
            Assert.False(remoteOnlyStrict.Succeeded);
            Assert.Equal("cleanup-unavailable", remoteOnlyStrict.Code);
            Assert.Single(await strictStore.ListAsync(Ct));
            var remoteOnlyPackageOnly = await Installer(strictSite).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: false, Ct);
            Assert.True(remoteOnlyPackageOnly.Succeeded, remoteOnlyPackageOnly.Message);

            // —— 步骤：带导出契约依赖的插件卸载时能正确解析依赖程序集 ——
            await VerifyDependencyExportUninstallCallbackAsync(fixture, root);
        }
        finally
        {
            UninstallCallbackPlugin.ClearMarkers();
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 单站点写锁并发互斥_可重入快失败_运行时激活校验与严格DI解析()
    {
        var reloadReentrantId = TestPlugin.IdOf<ReloadReentrantPlugin>();
        const string uninstallReentrantId = "acme.uninstall-reentrant";
        const string uninstallReentrantKey = "netpress.tests.uninstall-reentrant";
        const string uninstallActionKey = "netpress.tests.uninstall-reentrant-action";
        AppDomain.CurrentDomain.SetData(ReloadReentrantPlugin.ProbeKey, null);
        AppDomain.CurrentDomain.SetData(uninstallReentrantKey, null);
        AppDomain.CurrentDomain.SetData(uninstallActionKey, null);
        var root = NewRoot();
        try
        {
            // —— 步骤：独立宿主容器在 ValidateScopes + ValidateOnBuild 下无构造歧义并共享 SiteMutationLock ——
            var standalone = new ServiceCollection();
            standalone.AddLogging();
            standalone.AddNetPressKernel();
            standalone.AddSingleton<IShellDescriptorStore, InMemoryShellDescriptorStore>();
            await using (var provider = standalone.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }))
            {
                var mutationLock = provider.GetRequiredService<SiteMutationLock>();
                Assert.Same(mutationLock, provider.GetRequiredService<SiteMutationLock>());
                Assert.NotNull(provider.GetRequiredService<IPluginInstaller>());
                Assert.NotNull(provider.GetRequiredService<IPluginUpdater>());
                Assert.NotNull(provider.GetRequiredService<PluginCircuitBreaker>());
            }

            // —— 步骤：UninstallAsync 持有写锁时，并发 ShellChanges.EnablePluginAsync 必须阻塞至卸载完成后再返回 NotFound ——
            var blocker = new BlockingEraser();
            await using var fixture = new ShellFixture();
            await using var site = await fixture.CreateSiteAsync(
                plugins: [typeof(AlphaPlugin)],
                configure: kernel =>
                {
                    kernel.AddPluginSource(new TypePluginSource([TestPlugin.Of<ReloadReentrantPlugin>()]));
                    kernel.ConfigurePlugins(options =>
                    {
                        options.InstallDirectory = InstallRoot(root);
                        options.ShadowCopyDirectory = Path.Combine(root, "shadow");
                    });
                },
                hostServices: services =>
                {
                    services.AddSingleton<IPluginDataEraser>(blocker);
                    services.AddSingleton<NetPress.Themes.IThemeCatalog>(new FakeThemes());
                },
                cancellationToken: Ct);
            await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
            var hostLock = site.HostServices.GetRequiredService<SiteMutationLock>();
            Assert.Same(hostLock, site.HostServices.GetRequiredService<SiteMutationLock>());

            _uninstallable.InstallInto(InstallRoot(root), "1.0.0");
            await site.HostServices.GetRequiredService<IPluginCatalog>().RefreshAsync(Ct);

            var uninstallTask = Installer(site).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: true, Ct);
            await blocker.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            await using (var scope = site.Shell.Services.CreateAsyncScope())
            {
                var changes = scope.ServiceProvider.GetRequiredService<ShellChanges>();
                var enableTask = changes.EnablePluginAsync(UninstallCallbackPlugin.Id, Ct);
                await Task.Delay(50, Ct);
                Assert.False(enableTask.IsCompleted, "UninstallAsync 持有单站点写锁期间，并发启用必须互斥阻塞");

                blocker.Release();
                var uninstallResult = await uninstallTask;
                Assert.True(uninstallResult.Succeeded, uninstallResult.Message);
                var enableResult = await enableTask;
                Assert.Equal(ShellChangeKind.NotFound, enableResult.Kind);
            }

            // —— 步骤：未加锁的 ShellHost.ReloadAsync 进入 OnActivatedAsync 回调期间可重入写入口必须快速失败 ——
            var reloadDesc = site.Shell.Descriptor with
            {
                Version = site.Shell.Descriptor.Version + 1,
                Plugins = [.. site.Shell.Descriptor.Plugins, new PluginRef(reloadReentrantId, SemanticVersion.Parse("1.0.0"))],
            };
            var reloaded = await site.ShellHost.ReloadAsync(reloadDesc, Ct);
            Assert.True(reloaded.Succeeded, reloaded.Error?.Message);
            await site.Store.SaveAsync(reloadDesc, Ct);
            Assert.Equal(typeof(InvalidOperationException).FullName, AppDomain.CurrentDomain.GetData(ReloadReentrantPlugin.ProbeKey));

            // —— 步骤：OnUninstallingAsync 回调内重入 ShellChanges 必须快失败并中止删包 ——
            Func<IServiceProvider, CancellationToken, Task> reentrantAction = static (services, token) =>
                services.GetRequiredService<ShellChanges>().EnablePluginAsync("missing", token);
            AppDomain.CurrentDomain.SetData(uninstallActionKey, reentrantAction);
            var reentrantBytes = PrivateDependencyPlugins.Emit(
                "Acme.UninstallReentrant",
                $$"""
                [assembly: global::NetPress.Plugins.PluginEntry(typeof(global::Acme.UninstallReentrant.ReentrantPlugin))]
                namespace Acme.UninstallReentrant;
                public sealed class ReentrantPlugin : global::NetPress.Plugin
                {
                    public override async global::System.Threading.Tasks.Task OnUninstallingAsync(global::NetPress.PluginLifecycleContext context, bool deleteData)
                    {
                        if (global::System.AppDomain.CurrentDomain.GetData("{{uninstallActionKey}}")
                            is global::System.Func<global::System.IServiceProvider, global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task> action)
                        {
                            try
                            {
                                await action(context.Services, context.CancellationToken);
                            }
                            catch (global::System.InvalidOperationException ex)
                            {
                                global::System.AppDomain.CurrentDomain.SetData("{{uninstallReentrantKey}}", ex.GetType().FullName);
                                throw;
                            }
                        }
                    }
                }
                """,
                PrivateDependencyPlugins.PlatformReferences());
            var reentrantDir = Path.Combine(InstallRoot(root), uninstallReentrantId, "1.0.0");
            Directory.CreateDirectory(reentrantDir);
            await File.WriteAllBytesAsync(Path.Combine(reentrantDir, "Acme.UninstallReentrant.dll"), reentrantBytes, Ct);
            await File.WriteAllTextAsync(
                Path.Combine(reentrantDir, "plugin.json"),
                $$"""{"id":"{{uninstallReentrantId}}","name":"Reentrant","version":"1.0.0","assembly":"Acme.UninstallReentrant.dll"}""",
                Ct);
            await site.HostServices.GetRequiredService<IPluginCatalog>().RefreshAsync(Ct);

            var reentrantUninstall = await Installer(site).UninstallAsync(uninstallReentrantId, null, deleteData: true, Ct);
            Assert.False(reentrantUninstall.Succeeded);
            Assert.Equal("cleanup-failed", reentrantUninstall.Code);
            Assert.Equal(typeof(InvalidOperationException).FullName, AppDomain.CurrentDomain.GetData(uninstallReentrantKey));
            Assert.True((await Installer(site).UninstallAsync(uninstallReentrantId, null, deleteData: false, Ct)).Succeeded);

            // —— 步骤：descriptors.LoadAsync() 返回 null 时，只要运行时 Current.Descriptor 仍启用该插件就必须阻止卸载 ——
            var liveOnlyRoot = Path.Combine(root, "live-only");
            await using var liveSite = await fixture.CreateSiteAsync(
                plugins: [typeof(AlphaPlugin)],
                configure: kernel => kernel.ConfigurePlugins(options =>
                {
                    options.InstallDirectory = InstallRoot(liveOnlyRoot);
                    options.ShadowCopyDirectory = Path.Combine(liveOnlyRoot, "shadow");
                }),
                cancellationToken: Ct);
            _uninstallable.InstallInto(InstallRoot(liveOnlyRoot), "1.0.0");
            await liveSite.HostServices.GetRequiredService<IPluginCatalog>().RefreshAsync(Ct);
            Assert.Null(await liveSite.Store.LoadAsync(Ct));
            var liveEnabled = liveSite.Shell.Descriptor with
            {
                Version = liveSite.Shell.Descriptor.Version + 1,
                Plugins = [.. liveSite.Shell.Descriptor.Plugins, new PluginRef(UninstallCallbackPlugin.Id, SemanticVersion.Parse("1.0.0"))],
            };
            Assert.True((await liveSite.ShellHost.ReloadAsync(liveEnabled, Ct)).Succeeded);

            var blockedByLive = await Installer(liveSite).UninstallAsync(UninstallCallbackPlugin.Id, null, deleteData: false, Ct);
            Assert.False(blockedByLive.Succeeded);
            Assert.Equal("enabled", blockedByLive.Code);
        }
        finally
        {
            AppDomain.CurrentDomain.SetData(ReloadReentrantPlugin.ProbeKey, null);
            AppDomain.CurrentDomain.SetData(uninstallReentrantKey, null);
            AppDomain.CurrentDomain.SetData(uninstallActionKey, null);
            UninstallCallbackPlugin.ClearMarkers();
            Cleanup(root);
        }
    }

    /// <summary>示例插件的清单，末尾按需加一段属性（requires / dependencies / conflicts）。</summary>
    private static string Manifest(string property, string? version = null) =>
        $$"""
        {
          "id": "{{SampleId}}",
          "name": "HelloHooks 示例",
          "version": "{{version ?? TestPackages.SampleVersion}}",
          "assembly": "{{TestPackages.AssemblyFile}}",
          {{property}}
        }
        """;

    /// <summary>一个只有内核的站点：插件装到 <c>{root}/plugins</c>，影子副本放 <c>{root}/shadow</c>，站点描述同步写进存储（安装器按它判断启用状态）。</summary>
    private static async Task<TestSite> CreateSiteAsync(ShellFixture fixture, string root, Action<PluginOptions>? configure = null, Action<IServiceCollection>? hostServices = null)
    {
        var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: kernel => kernel.ConfigurePlugins(options =>
            {
                options.InstallDirectory = InstallRoot(root);
                options.ShadowCopyDirectory = Path.Combine(root, "shadow");
                configure?.Invoke(options);
            }),
            hostServices: hostServices,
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

    /// <summary>本机的小静态文件服务器（只听 127.0.0.1，随机端口）：<c>acme.nupkg</c> 是包，<c>latest.nupkg</c> 跳到它，<c>hop.nupkg</c> 跳到 127.0.0.2，<c>huge.nupkg</c> 声明 10 GB 后不发包体。</summary>
    private static async Task<WebApplication> StartPackageServerAsync(byte[] package)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.MapGet("/acme.nupkg", () => Results.Bytes(package, "application/octet-stream"));
        app.MapGet("/latest.nupkg", static () => Results.Redirect("/acme.nupkg"));
        app.MapGet("/hop.nupkg", static (HttpContext http) => Results.Redirect($"http://127.0.0.2:{http.Connection.LocalPort}/acme.nupkg"));
        app.MapGet("/huge.nupkg", static async (HttpContext http) =>
        {
            http.Response.ContentLength = 10L * 1024 * 1024 * 1024;
            await http.Response.StartAsync(http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);   // 把响应头真正发出去
            try
            {
                await Task.Delay(Timeout.Infinite, http.RequestAborted);   // 客户端看了响应头就断开
            }
            catch (OperationCanceledException)
            {
                // 连接断了
            }
        });
        await app.StartAsync(Ct);
        return app;
    }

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

    /// <summary>记下核心让谁删了数据。</summary>
    private sealed class RecordingEraser : IPluginDataEraser
    {
        public bool FailErase { get; set; }

        public List<string> Erased { get; } = [];

        public Task EraseAsync(string pluginId, CancellationToken cancellationToken = default)
        {
            if (FailErase)
            {
                throw new InvalidOperationException("宿主数据擦除炸了");
            }

            Erased.Add(pluginId);
            return Task.CompletedTask;
        }
    }

    private sealed class BlockingEraser : IPluginDataEraser
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public void Release() => _released.TrySetResult();

        public async Task EraseAsync(string pluginId, CancellationToken cancellationToken = default)
        {
            _entered.TrySetResult();
            await _released.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class ReloadReentrantPlugin : Plugin
    {
        public const string ProbeKey = "netpress.tests.reload-reentrant";

        public override async Task OnActivatedAsync(PluginLifecycleContext context)
        {
            try
            {
                await context.Services.GetRequiredService<ShellChanges>().EnablePluginAsync("missing", context.CancellationToken);
            }
            catch (InvalidOperationException ex)
            {
                AppDomain.CurrentDomain.SetData(ProbeKey, ex.GetType().FullName);
            }
        }
    }

    private static async Task VerifyDependencyExportUninstallCallbackAsync(ShellFixture fixture, string root)
    {
        const string depId = "acme.uninstall-dep";
        const string consumerId = "acme.uninstall-consumer";
        const string markerKey = "netpress.tests.uninstall-dep-marker";
        AppDomain.CurrentDomain.SetData(markerKey, null);

        var depRoot = Path.Combine(root, "dep-uninstall");
        var platform = PrivateDependencyPlugins.PlatformReferences();
        var contractBytes = PrivateDependencyPlugins.Emit(
            "Acme.UninstallDep.Contracts",
            """
            namespace Acme.UninstallDep.Contracts;
            public interface IUninstallProbe { string Value(); }
            """,
            platform);
        var contractRef = Microsoft.CodeAnalysis.MetadataReference.CreateFromImage(contractBytes);
        var depBytes = PrivateDependencyPlugins.Emit(
            "Acme.UninstallDep",
            """
            [assembly: global::NetPress.Plugins.PluginEntry(typeof(global::Acme.UninstallDep.DepPlugin))]
            namespace Acme.UninstallDep;
            public sealed class DepPlugin : global::NetPress.Plugin { }
            """,
            [.. platform, contractRef]);
        var consumerBytes = PrivateDependencyPlugins.Emit(
            "Acme.UninstallConsumer",
            """
            [assembly: global::NetPress.Plugins.PluginEntry(typeof(global::Acme.UninstallConsumer.ConsumerPlugin))]
            namespace Acme.UninstallConsumer;
            public sealed class ConsumerProbe : global::Acme.UninstallDep.Contracts.IUninstallProbe
            {
                public string Value() => "dep-contract-ok";
            }
            public sealed class ConsumerPlugin : global::NetPress.Plugin
            {
                public override global::System.Threading.Tasks.Task OnUninstallingAsync(global::NetPress.PluginLifecycleContext context, bool deleteData)
                {
                    global::Acme.UninstallDep.Contracts.IUninstallProbe probe = new ConsumerProbe();
                    global::System.AppDomain.CurrentDomain.SetData("netpress.tests.uninstall-dep-marker", probe.Value() + ":" + deleteData);
                    return global::System.Threading.Tasks.Task.CompletedTask;
                }
            }
            """,
            [.. platform, contractRef]);

        var depDir = Path.Combine(InstallRoot(depRoot), depId, "1.0.0");
        Directory.CreateDirectory(depDir);
        File.WriteAllBytes(Path.Combine(depDir, "Acme.UninstallDep.Contracts.dll"), contractBytes);
        File.WriteAllBytes(Path.Combine(depDir, "Acme.UninstallDep.dll"), depBytes);
        File.WriteAllText(
            Path.Combine(depDir, "Acme.UninstallDep.deps.json"),
            """
            {
              "runtimeTarget": { "name": ".NETCoreApp,Version=v10.0", "signature": "" },
              "compilationOptions": { },
              "targets": {
                ".NETCoreApp,Version=v10.0": {
                  "Acme.UninstallDep/1.0.0": {
                    "dependencies": { "Acme.UninstallDep.Contracts": "1.0.0" },
                    "runtime": { "Acme.UninstallDep.dll": { } }
                  },
                  "Acme.UninstallDep.Contracts/1.0.0": {
                    "runtime": { "Acme.UninstallDep.Contracts.dll": { } }
                  }
                }
              },
              "libraries": {
                "Acme.UninstallDep/1.0.0": { "type": "project", "serviceable": false, "sha512": "" },
                "Acme.UninstallDep.Contracts/1.0.0": { "type": "project", "serviceable": false, "sha512": "" }
              }
            }
            """);
        File.WriteAllText(
            Path.Combine(depDir, "plugin.json"),
            $$"""
            {
              "id": "{{depId}}",
              "name": "Dep",
              "version": "1.0.0",
              "assembly": "Acme.UninstallDep.dll",
              "exports": [ "Acme.UninstallDep.Contracts" ]
            }
            """);

        var consumerDir = Path.Combine(InstallRoot(depRoot), consumerId, "1.0.0");
        Directory.CreateDirectory(consumerDir);
        File.WriteAllBytes(Path.Combine(consumerDir, "Acme.UninstallConsumer.dll"), consumerBytes);
        File.WriteAllText(
            Path.Combine(consumerDir, "plugin.json"),
            $$"""
            {
              "id": "{{consumerId}}",
              "name": "Consumer",
              "version": "1.0.0",
              "assembly": "Acme.UninstallConsumer.dll",
              "dependencies": { "{{depId}}": ">=1.0.0" }
            }
            """);

        try
        {
            await using var depSite = await CreateSiteAsync(fixture, depRoot);
            await depSite.Catalog.RefreshAsync(Ct);
            var depDescriptor = Assert.Single(depSite.Catalog.Find(depId));
            await EnableAsync(depSite, depDescriptor);

            var removed = await Installer(depSite).UninstallAsync(consumerId, null, deleteData: true, Ct);
            Assert.True(removed.Succeeded, removed.Message);
            Assert.Equal("dep-contract-ok:True", AppDomain.CurrentDomain.GetData(markerKey) as string);
        }
        finally
        {
            AppDomain.CurrentDomain.SetData(markerKey, null);
        }
    }

    private sealed class StubPackageStore : IPluginPackageStore
    {
        private readonly List<StoredPackageInfo> _items = [];

        public bool FailRemove { get; set; }

        public void Add(string id, string version) =>
            _items.Add(new StoredPackageInfo(id, version, new string('a', 64), "test", null, null, DateTimeOffset.UnixEpoch, 1));

        public Task<IReadOnlyList<StoredPackageInfo>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StoredPackageInfo>>([.. _items]);

        public Task<Stream?> OpenAsync(string pluginId, string version, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream?>(null);

        public Task SaveAsync(StoredPackageInfo info, Stream content, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> RemoveAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default)
        {
            if (FailRemove)
            {
                throw new IOException("共享存储不可用");
            }

            var removed = _items.RemoveAll(p => p.Id == pluginId && (version is null || string.Equals(p.Version, version, StringComparison.OrdinalIgnoreCase)));
            return Task.FromResult(removed > 0);
        }
    }
}

/// <summary>
/// 现编一个入口类会在 <c>OnUninstallingAsync</c> 里留痕的插件（整个测试类只编一次）：
/// 它在另一个加载上下文里，没法直接共享对象，所以把参数写进进程级的 <see cref="AppDomain"/> 数据。
/// </summary>
public sealed class UninstallCallbackPlugin
{
    /// <summary>插件 ID（同时是安装目录名）。</summary>
    public const string Id = "acme.uninstall";

    /// <summary>版本（同时是版本目录名）。</summary>
    public const string Version = "1.0.0";

    /// <summary>主程序集文件名。</summary>
    public const string AssemblyFile = "Acme.Uninstall.dll";

    private const string MarkerKey = "netpress.tests.uninstalling";
    private const string ThrowKey = "netpress.tests.uninstall-throw";

    private const string Source = """
        [assembly: global::NetPress.Plugins.PluginEntry(typeof(global::Acme.Uninstall.UninstallPlugin))]

        namespace Acme.Uninstall;

        public sealed class UninstallPlugin : global::NetPress.Plugin
        {
            public override global::System.Threading.Tasks.Task OnUninstallingAsync(global::NetPress.PluginLifecycleContext context, bool deleteData)
            {
                global::System.AppDomain.CurrentDomain.SetData(
                    "netpress.tests.uninstalling",
                    "deleteData=" + deleteData + ";context=" + context.DeleteData + ";plugin=" + context.Plugin.Id);
                if (global::System.AppDomain.CurrentDomain.GetData("netpress.tests.uninstall-throw") != null)
                {
                    throw new global::System.InvalidOperationException("卸载回调炸了");
                }

                return global::System.Threading.Tasks.Task.CompletedTask;
            }
        }
        """;

    private readonly byte[] _assembly = PrivateDependencyPlugins.Emit("Acme.Uninstall", Source, PrivateDependencyPlugins.PlatformReferences());

    /// <summary>卸载回调留下的痕迹；没调过为 <see langword="null"/>。</summary>
    public static string? Marker => AppDomain.CurrentDomain.GetData(MarkerKey) as string;

    /// <summary>清掉上一个用例留下的痕迹与开关。</summary>
    public static void ClearMarkers()
    {
        AppDomain.CurrentDomain.SetData(MarkerKey, null);
        AppDomain.CurrentDomain.SetData(ThrowKey, null);
    }

    /// <summary>让下一次卸载回调抛异常。</summary>
    public static void MakeCallbackThrow() => AppDomain.CurrentDomain.SetData(ThrowKey, "1");

    /// <summary>把它按已安装包的样子摆进安装目录。</summary>
    /// <param name="installRoot">安装目录。</param>
    /// <param name="version">版本。</param>
    /// <param name="flatBundled">随附目录无版本号子目录。</param>
    /// <returns>版本目录。</returns>
    public string InstallInto(string installRoot, string version = Version, bool flatBundled = false)
    {
        var directory = flatBundled ? Path.Combine(installRoot, Id) : Path.Combine(installRoot, Id, version);
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "plugin.json"),
            $$"""
            {
              "id": "{{Id}}",
              "name": "卸载回调",
              "version": "{{version}}",
              "assembly": "{{AssemblyFile}}"
            }
            """);
        File.WriteAllBytes(Path.Combine(directory, AssemblyFile), _assembly);
        return directory;
    }
}
