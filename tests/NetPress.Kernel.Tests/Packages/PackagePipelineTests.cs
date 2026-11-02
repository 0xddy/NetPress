using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Plugins;
using NuGet.Packaging;
using NuGet.Packaging.Signing;

namespace NetPress.Kernel.Tests.Packages;

/// <summary>
/// 插件包与主题包共用的包管线：落盘（大小上限、期望哈希）与从本地源取包（最新稳定版、指定版本、没有、没有源、哈希不符）、按 packageType / 标签搜；
/// nuspec 的 packageTypes 与标签、没有 nuspec 的普通 zip（签名按没签名处理、读不出 nuspec、不是 zip 的签名错误）；
/// 安全解包（越界、非法路径、剥顶级目录、lib 平铺、跳过的条目、保留文件名、文件数与大小上限）；整体替换、目录被占用时不动；
/// 程序集审计、读已安装元数据跳过暂存目录。
/// </summary>
public sealed class PackagePipelineTests : IDisposable
{
    private const string ThemeId = "acme-theme";
    private readonly string _root = TestFeed.NewRoot();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => TestFeed.Cleanup(_root);

    [Fact]
    public async Task 落盘限大小比哈希_本地源取包与按类型标签搜()
    {
        // —— 步骤：落盘时限大小并比对期望哈希 ——
        var package = Zip(("theme.json", "{}"), ("assets/main.css", new string('x', 4096)));
        var pipeline = Pipeline();

        using (var ok = await pipeline.SpoolAsync(new MemoryStream(package), TestPackages.Sha256(package).ToUpperInvariant(), cancellationToken: Ct))
        {
            Assert.True(ok.Succeeded);
            Assert.Equal(TestPackages.Sha256(package), ok.Sha256);
            Assert.Equal(package.Length, ok.Length);
            Assert.Equal("upload", ok.Source);
            Assert.True(File.Exists(ok.FilePath));
            var path = ok.FilePath;
            ok.Dispose();
            Assert.False(File.Exists(path), "释放后应删掉临时文件");
        }

        using var badHash = await pipeline.SpoolAsync(new MemoryStream(package), "deadbeef", cancellationToken: Ct);
        Assert.Equal("hash", badHash.Error!.Code);
        Assert.Equal(TestPackages.Sha256(package), badHash.Sha256);

        using var tooLarge = await Pipeline(static o => o.MaxPackageSize = 1024).SpoolAsync(new MemoryStream(package), cancellationToken: Ct);
        Assert.Equal("too-large", tooLarge.Error!.Code);
        Assert.Null(tooLarge.Sha256);

        // —— 步骤：本地源取包：最新稳定版、指定版本、没有、没有源、哈希不符 ——
        var feed = TestFeed.WriteFeed(_root, "1.0.0", "1.1.0", "2.0.0-preview.1");
        File.WriteAllBytes(Path.Combine(feed, $"{ThemeId}.1.0.0.nupkg"), ThemePackage("1.0.0"));
        pipeline = Pipeline(o => o.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed }));

        using (var latest = await pipeline.FetchAsync(TestFeed.PluginId, cancellationToken: Ct))
        {
            Assert.True(latest.Succeeded, latest.Error?.Message);
            Assert.Equal("1.1.0", latest.Version);
            Assert.Equal("local", latest.Source);
            Assert.Equal(TestPackages.Sha256(File.ReadAllBytes(Path.Combine(feed, $"{TestFeed.PluginId}.1.1.0.nupkg"))), latest.Sha256);
        }

        using (var preview = await pipeline.FetchAsync(TestFeed.PluginId, "2.0.0-preview.1", cancellationToken: Ct))
        {
            Assert.Equal("2.0.0-preview.1", preview.Version);
        }

        using var missing = await pipeline.FetchAsync("acme.nope", cancellationToken: Ct);
        Assert.Equal("not-found", missing.Error!.Code);
        using var wrongVersion = await pipeline.FetchAsync(TestFeed.PluginId, "9.9.9", cancellationToken: Ct);
        Assert.Equal("not-found", wrongVersion.Error!.Code);
        using var noSource = await pipeline.FetchAsync(TestFeed.PluginId, sourceName: "nope", cancellationToken: Ct);
        Assert.Equal("source", noSource.Error!.Code);
        using var hash = await pipeline.FetchAsync(TestFeed.PluginId, "1.0.0", expectedSha256: "deadbeef", cancellationToken: Ct);
        Assert.Equal("hash", hash.Error!.Code);
        Assert.NotNull(hash.Sha256);

        // —— 步骤：按 packageType / 标签搜，列版本 ——
        var themes = await pipeline.SearchAsync("acme", packageType: PackagePipeline.ThemePackageType, tag: PackagePipeline.ThemeTag, cancellationToken: Ct);
        Assert.Equal([ThemeId], themes.Select(static p => p.Id));

        var tagged = await pipeline.SearchAsync("acme", tag: PackagePipeline.ThemeTag, cancellationToken: Ct);
        Assert.Equal([ThemeId], tagged.Select(static p => p.Id));

        var all = await pipeline.SearchAsync("acme", cancellationToken: Ct);
        Assert.Contains(all, static p => p.Id == TestFeed.PluginId);
        Assert.Contains(all, static p => p.Id == ThemeId);

        var versions = await pipeline.VersionsAsync(TestFeed.PluginId, Ct);
        Assert.Equal(["1.0.0", "1.1.0", "2.0.0-preview.1"], versions.Select(static v => v.Version).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task nuspec读出包类型与标签_没有nuspec的普通zip按没签名处理()
    {
        // —— 步骤：nuspec 读出包类型与标签 ——
        var theme = Write("theme.nupkg", ThemePackage("1.2.0"));

        var nuspec = await PackagePipeline.ReadNuspecAsync(theme, Ct);

        Assert.NotNull(nuspec);
        Assert.Equal(ThemeId, nuspec.Id);
        Assert.Equal("1.2.0", nuspec.Version);
        Assert.Equal([PackagePipeline.ThemePackageType], nuspec.PackageTypes);
        Assert.Contains(PackagePipeline.ThemeTag, nuspec.Tags);

        // —— 步骤：没有 nuspec 的普通 zip 按没签名处理，要求签名时是错误，读不出 nuspec ——
        var path = Write("plain.zip", Zip(("theme.json", "{}"), ("templates/index.liquid", "hi")));

        var findings = new List<PluginAuditFinding>();
        Assert.Null(await Pipeline().VerifySignatureAsync(path, findings, Ct));
        Assert.Empty(findings);

        var required = new List<PluginAuditFinding>();
        Assert.Null(await Pipeline(static o => o.RequireSignedPackages = true).VerifySignatureAsync(path, required, Ct));
        var error = Assert.Single(required);
        Assert.Equal(PluginAuditSeverity.Error, error.Severity);
        Assert.Equal("signature", error.Code);

        // 验证器不可用时按同一策略处理，不能把“必须验证”的包降级为警告后继续安装。
        using var reader = new PackageArchiveReader(path);
        foreach (var strict in new[] { true, false })
        {
            var unavailable = new List<PluginAuditFinding>();
            Assert.False(await PackagePipeline.VerifyChainAsync(reader, new UnavailableVerifier(), strict, unavailable, Ct));
            var result = Assert.Single(unavailable);
            Assert.Equal("signature", result.Code);
            Assert.Equal(strict ? PluginAuditSeverity.Error : PluginAuditSeverity.Warning, result.Severity);
        }

        Assert.Null(await PackagePipeline.ReadNuspecAsync(path, Ct));

        // —— 步骤：根本不是 zip：签名读不出来是错误 ——
        var garbage = Write("garbage.nupkg", Encoding.UTF8.GetBytes("not a zip"));
        var broken = new List<PluginAuditFinding>();
        await Pipeline().VerifySignatureAsync(garbage, broken, Ct);
        Assert.Equal("signature", Assert.Single(broken).Code);
    }

    [Fact]
    public async Task 安全解包_越界作废_剥顶级目录_lib平铺_文件数与大小超限()
    {
        var pipeline = Pipeline();
        var target = Path.Combine(_root, "themes", ThemeId, "1.0.0");

        // —— 步骤：越界与非法路径整个作废，暂存目录也清掉 ——
        var slip = await pipeline.ExtractAsync(Write("slip.zip", Zip(("theme.json", "{}"), ("../../evil.txt", "boom"))), target, cancellationToken: Ct);
        Assert.False(slip.Succeeded);
        Assert.Equal("layout", slip.Error!.Code);
        Assert.False(File.Exists(Path.Combine(_root, "themes", "evil.txt")));

        var stream = await pipeline.ExtractAsync(Write("ads.zip", Zip(("theme.json", "{}"), ("assets/a.css:hidden", "x"))), target, cancellationToken: Ct);
        Assert.Equal("layout", stream.Error!.Code);

        var garbage = await pipeline.ExtractAsync(Write("garbage.zip", Encoding.UTF8.GetBytes("not a zip")), target, cancellationToken: Ct);
        Assert.Equal("layout", garbage.Error!.Code);

        Assert.False(Directory.Exists(target));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(target)!));

        // —— 步骤：剥掉唯一顶级目录并跳过元数据条目 ——
        var package = Write("wp-style.zip", Zip(
            ($"{ThemeId}/theme.json", "{}"),
            ($"{ThemeId}/assets/main.css", "body{}"),
            ($"__MACOSX/{ThemeId}/._theme.json", "junk"),
            ("[Content_Types].xml", "<Types/>"),
            ($"{ThemeId}/install.json", "{\"id\":\"fake\"}")));
        var entries = PackagePipeline.ListEntries(package);

        var top = PackagePipeline.FindTopFolder(entries);
        Assert.Equal($"{ThemeId}/", top);
        Assert.Null(PackagePipeline.FindTopFolder(["theme.json", "assets/main.css"]));
        Assert.Null(PackagePipeline.FindTopFolder(["a/theme.json", "b/main.css"]));

        var stripped = await pipeline.ExtractAsync(package, target, new PackageExtractOptions { StripPrefix = top }, Ct);

        Assert.True(stripped.Succeeded, stripped.Error?.Message);
        Assert.Equal(2, stripped.Files);
        Assert.True(File.Exists(Path.Combine(target, "theme.json")));
        Assert.True(File.Exists(Path.Combine(target, "assets", "main.css")));
        Assert.False(Directory.Exists(Path.Combine(target, "__MACOSX")));
        Assert.False(File.Exists(Path.Combine(target, "install.json")), "包里带的 install.json 不能冒充安装元数据");
        Assert.False(File.Exists(Path.Combine(target, "[Content_Types].xml")));

        // —— 步骤：lib 按目标框架平铺、排除指定条目、写元数据 ——
        var lib = Write("lib.nupkg", Zip(
            ("theme.json", "{}"),
            ("lib/net10.0/Acme.Theme.dll", "main"),
            ("lib/net10.0/NetPress.Sdk.dll", "shared"),
            ("lib/net9.0/Acme.Theme.dll", "old"),
            ("acme-theme.nuspec", "<package/>")));
        var prefix = PackagePipeline.FindLibPrefix(PackagePipeline.ListEntries(lib), "Acme.Theme.dll");
        Assert.Equal("lib/net10.0/", prefix);

        var flattened = Path.Combine(_root, "themes", ThemeId, "1.1.0");
        var metadata = new InstalledPackageInfo { Id = ThemeId, Version = "1.1.0", Sha256 = "abc", Source = "upload" };
        var result = await pipeline.ExtractAsync(lib, flattened, new PackageExtractOptions { LibPrefix = prefix, Excluded = new HashSet<string>(StringComparer.Ordinal) { "lib/net10.0/NetPress.Sdk.dll" }, Metadata = metadata }, Ct);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal("main", await File.ReadAllTextAsync(Path.Combine(flattened, "Acme.Theme.dll"), Ct));
        Assert.False(File.Exists(Path.Combine(flattened, "NetPress.Sdk.dll")));
        Assert.False(Directory.Exists(Path.Combine(flattened, "lib")));
        Assert.False(File.Exists(Path.Combine(flattened, "acme-theme.nuspec")));
        Assert.True(File.Exists(Path.Combine(flattened, PackagePipeline.PackageCopyFileName)));
        var read = pipeline.ReadMetadata(flattened);
        Assert.NotNull(read);
        Assert.Equal(ThemeId, read.Id);
        Assert.Equal(flattened, read.Directory);

        // —— 步骤：文件数与解开大小超限都拒绝 ——
        var many = Write("many.zip", Zip(("theme.json", "{}"), ("a.txt", "a"), ("b.txt", new string('b', 2048))));
        var limited = Path.Combine(_root, "themes", ThemeId, "2.0.0");

        var tooMany = await Pipeline(static o => o.MaxPackageEntries = 2).ExtractAsync(many, limited, cancellationToken: Ct);
        Assert.Equal("too-large", tooMany.Error!.Code);

        var tooBig = await Pipeline(static o => o.MaxExtractedSize = 1024).ExtractAsync(many, limited, cancellationToken: Ct);
        Assert.Equal("too-large", tooBig.Error!.Code);

        Assert.False(Directory.Exists(limited));
        Assert.Equal(20_000, Pipeline().MaxEntries);
        Assert.Equal(Pipeline().MaxPackageSize * 10, Pipeline().MaxExtractedSize);
    }

    [Fact]
    public async Task 已有目录整体替换不留暂存与旧目录_旧目录被占用时不动它()
    {
        var target = Path.Combine(_root, "themes", ThemeId, "1.0.0");
        var pipeline = Pipeline();
        Assert.True((await pipeline.ExtractAsync(Write("v1.zip", Zip(("theme.json", "{}"), ("old.css", "old"))), target, cancellationToken: Ct)).Succeeded);

        // —— 步骤：已有目录整体替换，不留暂存与旧目录 ——
        var second = await pipeline.ExtractAsync(Write("v2.zip", Zip(("theme.json", "{}"), ("new.css", "new"))), target, cancellationToken: Ct);

        Assert.True(second.Succeeded, second.Error?.Message);
        Assert.True(second.Replaced);
        Assert.True(File.Exists(Path.Combine(target, "new.css")));
        Assert.False(File.Exists(Path.Combine(target, "old.css")), "替换是整个目录换掉，不是覆盖合并");
        Assert.Equal([target], Directory.EnumerateDirectories(Path.GetDirectoryName(target)!));

        // —— 步骤：旧目录被占用时不动它（只有 Windows 上打开的文件会挡住挪目录） ——
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        PackageExtractResult locked;
        await using (new FileStream(Path.Combine(target, "new.css"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            locked = await pipeline.ExtractAsync(Write("v3.zip", Zip(("theme.json", "{}"), ("newer.css", "newer"))), target, cancellationToken: Ct);
        }

        Assert.False(locked.Succeeded);
        Assert.Equal("locked", locked.Error!.Code);
        Assert.True(File.Exists(Path.Combine(target, "new.css")));
        Assert.False(File.Exists(Path.Combine(target, "newer.css")));
        Assert.Equal([target], Directory.EnumerateDirectories(Path.GetDirectoryName(target)!));
    }

    [Fact]
    public async Task 程序集审计找出共享副本_读已安装元数据跳过点开头的暂存与旧目录()
    {
        // —— 步骤：程序集审计找出共享副本且同版本 SDK 不报错 ——
        var sample = File.ReadAllBytes(Path.Combine(TestPackages.SampleDirectory, TestPackages.AssemblyFile));
        var sdk = File.ReadAllBytes(typeof(Plugin).Assembly.Location);
        var package = Write("assemblies.nupkg", TestPackages.BuildRaw(
        [
            ("theme.json", Encoding.UTF8.GetBytes("{}")),
            (TestPackages.LibPrefix + TestPackages.AssemblyFile, sample),
            (TestPackages.LibPrefix + "NetPress.Sdk.dll", sdk),
        ]));
        var findings = new List<PluginAuditFinding>();
        var shared = new HashSet<string>(StringComparer.Ordinal);

        await Pipeline().AuditAssembliesAsync(package, [TestPackages.LibPrefix + TestPackages.AssemblyFile, TestPackages.LibPrefix + "NetPress.Sdk.dll"], TestPackages.AssemblyFile, auditVulnerabilities: false, findings, shared, Ct);

        Assert.Equal([TestPackages.LibPrefix + "NetPress.Sdk.dll"], shared);
        Assert.Contains(findings, static f => f.Code == "shared-copy" && f.Severity == PluginAuditSeverity.Warning);
        Assert.DoesNotContain(findings, static f => f.Code == "sdk-version");

        // —— 步骤：读已安装元数据跳过点开头的暂存与旧目录 ——
        var root = Path.Combine(_root, "installed");
        WriteMetadata(Path.Combine(root, ThemeId, "1.0.0"), "1.0.0");
        WriteMetadata(Path.Combine(root, ThemeId, ".1.1.0.staging-abc"), "1.1.0");
        WriteMetadata(Path.Combine(root, ThemeId, ".1.0.0.old-def"), "0.9.0");

        var installed = Pipeline().ReadInstalled(root);

        var only = Assert.Single(installed);
        Assert.Equal("1.0.0", only.Version);
        Assert.Empty(Pipeline().ReadInstalled(Path.Combine(_root, "nope")));
        Assert.Empty(Pipeline().ReadInstalled(null));
    }

    private static PackagePipeline Pipeline(Action<PluginOptions>? configure = null)
    {
        var options = new PluginOptions();
        configure?.Invoke(options);
        return new PackagePipeline(Options.Create(options), NullLogger<PackagePipeline>.Instance);
    }

    private static byte[] Zip(params (string Path, string Content)[] entries) =>
        TestPackages.BuildRaw(entries.Select(static e => (e.Path, Encoding.UTF8.GetBytes(e.Content))));

    /// <summary>一个主题 nupkg：nuspec 声明 packageType <c>NetPressTheme</c> 与标签 <c>netpress-theme</c>。</summary>
    private static byte[] ThemePackage(string version) => Zip(
        ("theme.json", $$"""{ "id": "{{ThemeId}}", "name": "Acme", "version": "{{version}}" }"""),
        ($"{ThemeId}.nuspec", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>{ThemeId}</id>
                <version>{version}</version>
                <description>acme theme</description>
                <authors>netpress</authors>
                <tags>{PackagePipeline.ThemeTag} blog</tags>
                <packageTypes>
                  <packageType name="{PackagePipeline.ThemePackageType}" />
                </packageTypes>
              </metadata>
            </package>
            """));

    private static void WriteMetadata(string directory, string version)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, PackagePipeline.MetadataFileName), $$"""{ "id": "{{ThemeId}}", "version": "{{version}}", "sha256": "x", "source": "upload" }""");
    }

    private sealed class UnavailableVerifier : IPackageSignatureVerifier
    {
        public Task<VerifySignaturesResult> VerifySignaturesAsync(ISignedPackageReader package, SignedPackageVerifierSettings settings, CancellationToken token, Guid telemetryOperationId) =>
            throw new PlatformNotSupportedException("测试平台不提供证书链验证");
    }

    private string Write(string name, byte[] content)
    {
        var directory = Path.Combine(_root, "packages");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, content);
        return path;
    }
}
