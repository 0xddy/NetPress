using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace NetPress.Cli.Tests;

/// <summary>
/// 主题包的命令行：<c>theme pack</c>（zip / nupkg）→ <c>theme install</c>（已存在时比较、<c>--replace</c> 升级）→ <c>theme list</c>（来源列）/ <c>installed</c>
/// → <c>theme use</c>（核对要求：缺插件拒绝并列出，要的插件已装就一并启用）→ <c>theme delete</c>（当前主题、随部署的拒绝）。
/// 主题安装根是数据目录下的 <c>themes/</c>，随部署的主题是仓库的 <c>themes/</c>。
/// </summary>
public sealed class ThemePackageCliTests : IDisposable
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "netpress-tests", $"cli-themes-{Guid.NewGuid():N}");

    /// <summary>仓库根：themes/ 与 appsettings 的起点（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static string RepositoryRoot { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(ThemePackageCliTests).Assembly.Location)!, "..", "..", "..", ".."));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 打包安装列出替换启用与删除主题包()
    {
        Assert.Equal(0, (await RunAsync("install", "--name", "主题包站")).ExitCode);
        var source = await WriteThemeAsync("acme", "1.0.0", """, "requires": { "plugins": { "netpress.seo": "*" } } """);

        // pack：zip 的文件在 {id}/ 下（同 WordPress），点开头的文件不打进去
        await File.WriteAllTextAsync(Path.Combine(source, ".editorconfig"), "root = true", Ct);
        var zipPath = Path.Combine(_dataDirectory, "out", "acme.zip");
        var pack = await RunAsync("theme", "pack", source, "-o", zipPath);
        Assert.Equal(0, pack.ExitCode);
        Assert.Contains($"已打包主题 Acme（acme 1.0.0）→ {zipPath}：3 个文件", pack.Output, StringComparison.Ordinal);
        Assert.Contains("SHA-256 ", pack.Output, StringComparison.Ordinal);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            Assert.Equal(["acme/assets/main.css", "acme/templates/index.liquid", "acme/theme.json"], zip.Entries.Select(static e => e.FullName).Order(StringComparer.Ordinal));
        }

        // pack --nupkg：nuspec 的 id / version 同清单，packageType NetPressTheme、标签 netpress-theme，文件在包根
        var nupkgPath = Path.Combine(_dataDirectory, "out", "acme.1.0.0.nupkg");
        Assert.Equal(0, (await RunAsync("theme", "pack", source, "--nupkg", "-o", nupkgPath)).ExitCode);
        using (var nupkg = ZipFile.OpenRead(nupkgPath))
        {
            var names = nupkg.Entries.Select(static e => e.FullName).ToList();
            Assert.Contains("theme.json", names);
            Assert.Contains("templates/index.liquid", names);
            Assert.Contains("[Content_Types].xml", names);
            Assert.Contains("_rels/.rels", names);
            await using var nuspecStream = nupkg.GetEntry("acme.nuspec")!.Open();
            var nuspec = await XDocument.LoadAsync(nuspecStream, LoadOptions.None, Ct);
            XNamespace ns = "http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd";
            var metadata = nuspec.Root!.Element(ns + "metadata")!;
            Assert.Equal("acme", metadata.Element(ns + "id")!.Value);
            Assert.Equal("1.0.0", metadata.Element(ns + "version")!.Value);
            Assert.Equal("测试", metadata.Element(ns + "authors")!.Value);
            Assert.Equal("netpress-theme", metadata.Element(ns + "tags")!.Value);
            Assert.Equal("NetPressTheme", metadata.Element(ns + "packageTypes")!.Element(ns + "packageType")!.Attribute("name")!.Value);
        }

        Assert.Equal(1, (await RunAsync("theme", "pack", Path.Combine(_dataDirectory, "nope"))).ExitCode);

        // install：「主题安装成功。」，装到数据目录的 themes/ 下；装了不等于启用
        var install = await RunAsync("theme", "install", zipPath);
        Assert.Equal(0, install.ExitCode);
        Assert.Contains("主题安装成功。", install.Output, StringComparison.Ordinal);
        Assert.Contains("acme 1.0.0 → " + Path.Combine(_dataDirectory, "themes", "acme"), install.Output, StringComparison.Ordinal);
        Assert.Contains("来源 upload", install.Output, StringComparison.Ordinal);
        Assert.Contains("用 theme use acme 启用", install.Output, StringComparison.Ordinal);

        // list：来源一列；installed：每个主题一条
        var list = await RunAsync("theme", "list");
        Assert.Equal(0, list.ExitCode);
        Assert.Contains("[当前] aurora", list.Output, StringComparison.Ordinal);
        Assert.Contains("Aurora  随部署", list.Output, StringComparison.Ordinal);
        Assert.Contains("[    ] acme 1.0.0 Acme  已安装", list.Output, StringComparison.Ordinal);
        Assert.Contains("主题安装目录：" + Path.Combine(_dataDirectory, "themes"), list.Output, StringComparison.Ordinal);
        var installed = await RunAsync("theme", "installed");
        Assert.Contains("已安装的主题包 1 个", installed.Output, StringComparison.Ordinal);
        Assert.Contains("  acme 1.0.0  安装于 ", installed.Output, StringComparison.Ordinal);
        Assert.Contains("来源 upload  签名 无", installed.Output, StringComparison.Ordinal);

        // 同 ID 再装：「该主题已安装。」带比较，提示 --replace；带上 --replace 用 nupkg 升级
        await File.WriteAllTextAsync(Path.Combine(source, "theme.json"), Manifest("acme", "1.1.0", """, "requires": { "plugins": { "netpress.seo": "*" } } """), Ct);
        var newer = Path.Combine(_dataDirectory, "out", "acme.1.1.0.nupkg");
        Assert.Equal(0, (await RunAsync("theme", "pack", source, "--nupkg", "-o", newer)).ExitCode);
        var exists = await RunAsync("theme", "install", newer);
        Assert.Equal(1, exists.ExitCode);
        Assert.Contains("该主题已安装。", exists.Error, StringComparison.Ordinal);
        Assert.Contains("版本：1.0.0 → 1.1.0（不同）", exists.Error, StringComparison.Ordinal);
        Assert.Contains("加 --replace 使用上传的版本替换已安装版本。", exists.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_dataDirectory, "themes", ".pending")) && Directory.EnumerateFiles(Path.Combine(_dataDirectory, "themes", ".pending")).Any(), "命令行不该留下暂存的包");
        var upgrade = await RunAsync("theme", "install", newer, "--replace");
        Assert.Equal(0, upgrade.ExitCode);
        Assert.Contains("主题升级成功。", upgrade.Output, StringComparison.Ordinal);
        Assert.Contains("acme 1.1.0（原为 1.0.0）", upgrade.Output, StringComparison.Ordinal);
        Assert.Contains("[    ] acme 1.1.0 Acme  已安装", (await RunAsync("theme", "list")).Output, StringComparison.Ordinal);

        // 上传装的没有来源：update 失败；updates 没记录
        var update = await RunAsync("theme", "update", "acme");
        Assert.Equal(1, update.ExitCode);
        Assert.Contains("主题升级失败。", update.Error, StringComparison.Ordinal);
        Assert.Contains("no-source", update.Error, StringComparison.Ordinal);
        Assert.Contains("您的所有主题均为最新版本。", (await RunAsync("theme", "updates", "--check")).Output, StringComparison.Ordinal);

        // 当前主题不能删；随部署的不能删
        Assert.Equal(0, (await RunAsync("theme", "use", "acme")).ExitCode);
        var active = await RunAsync("theme", "delete", "acme");
        Assert.Equal(1, active.ExitCode);
        Assert.Contains("是当前主题", active.Error, StringComparison.Ordinal);
        Assert.Equal(0, (await RunAsync("theme", "use", "aurora")).ExitCode);
        var bundled = await RunAsync("theme", "delete", "aurora");
        Assert.Equal(1, bundled.ExitCode);
        Assert.Contains("随部署的", bundled.Error, StringComparison.Ordinal);

        // 删除：「主题已删除。」，列表里没了，再删「请求的主题不存在。」
        var delete = await RunAsync("theme", "delete", "acme", "--delete-data");
        Assert.Equal(0, delete.ExitCode);
        Assert.Contains("主题已删除。acme，设置、模板覆盖与区域已一并删除", delete.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("acme", (await RunAsync("theme", "list")).Output, StringComparison.Ordinal);
        Assert.Contains("已安装的主题包 0 个", (await RunAsync("theme", "installed")).Output, StringComparison.Ordinal);
        var again = await RunAsync("theme", "delete", "acme");
        Assert.Equal(1, again.ExitCode);
        Assert.Contains("请求的主题不存在。", again.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 切换主题核对要求()
    {
        Assert.Equal(0, (await RunAsync("install", "--name", "主题要求站")).ExitCode);
        var lonely = await WriteThemeAsync("lonely", "1.0.0", """, "requires": { "plugins": { "acme.missing": ">=1.0.0" } } """);
        var needy = await WriteThemeAsync("needy", "1.0.0", """, "requires": { "plugins": { "netpress.seo": "*" } } """);
        var orphan = await WriteThemeAsync("orphan", "1.0.0", """, "parent": "ghost" """);
        foreach (var directory in new[] { lonely, needy, orphan })
        {
            var package = Path.Combine(_dataDirectory, "out", Path.GetFileName(directory) + ".zip");
            Assert.Equal(0, (await RunAsync("theme", "pack", directory, "-o", package)).ExitCode);
            var installed = await RunAsync("theme", "install", package);
            Assert.True(installed.ExitCode == 0, installed.Error);
        }

        // 缺插件、缺父主题：拒绝并列出原因，站点描述不动
        var missing = await RunAsync("theme", "use", "lonely");
        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("无法启用主题「Lonely」：", missing.Error, StringComparison.Ordinal);
        Assert.Contains("[plugin-missing]", missing.Error, StringComparison.Ordinal);
        Assert.Contains("acme.missing", missing.Error, StringComparison.Ordinal);
        Assert.Contains("站点描述未改动。", missing.Error, StringComparison.Ordinal);
        var parentless = await RunAsync("theme", "use", "orphan");
        Assert.Equal(1, parentless.ExitCode);
        Assert.Contains("[parent-missing]", parentless.Error, StringComparison.Ordinal);
        Assert.Contains("[当前] aurora", (await RunAsync("theme", "list")).Output, StringComparison.Ordinal);

        // 要的插件已装而没启用（先停用内置的 netpress.seo）：一并启用
        Assert.Equal(0, (await RunAsync("plugin", "disable", "netpress.seo")).ExitCode);
        Assert.Contains("[停用] netpress.seo", (await RunAsync("plugin", "list")).Output, StringComparison.Ordinal);
        var use = await RunAsync("theme", "use", "needy");
        Assert.Equal(0, use.ExitCode);
        Assert.Contains("已切换到主题 needy；描述版本 3", use.Output, StringComparison.Ordinal);
        Assert.Contains("已一并启用主题「Needy」所需的插件：netpress.seo。", use.Output, StringComparison.Ordinal);
        Assert.Contains("[启用] netpress.seo", (await RunAsync("plugin", "list")).Output, StringComparison.Ordinal);
        Assert.Contains("当前主题已经是 needy。", (await RunAsync("theme", "use", "needy")).Output, StringComparison.Ordinal);

        // 当前主题要的插件不能停用（--with-dependents 也不行）
        var required = await RunAsync("plugin", "disable", "netpress.seo", "--with-dependents");
        Assert.Equal(1, required.ExitCode);
        Assert.Contains("当前主题「Needy」需要插件 netpress.seo", required.Error, StringComparison.Ordinal);

        // install --activate：装好就启用
        var starter = Path.Combine(_dataDirectory, "out", "kid.zip");
        var kid = await WriteThemeAsync("kid", "1.0.0", """, "parent": "aurora" """);
        Assert.Equal(0, (await RunAsync("theme", "pack", kid, "-o", starter)).ExitCode);
        var activated = await RunAsync("theme", "install", starter, "--activate");
        Assert.Equal(0, activated.ExitCode);
        Assert.Contains("主题安装成功。", activated.Output, StringComparison.Ordinal);
        Assert.Contains("已切换到主题 kid", activated.Output, StringComparison.Ordinal);
        Assert.Contains("[当前] kid 1.0.0 Kid  已安装，父主题 aurora", (await RunAsync("theme", "list")).Output, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_dataDirectory))
            {
                Directory.Delete(_dataDirectory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 留给系统临时目录清理
        }
    }

    private static string Manifest(string id, string version, string extra) =>
        $$"""{ "id": "{{id}}", "name": "{{CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id)}}", "version": "{{version}}", "author": "测试", "description": "{{id}} 主题"{{extra}} }""";

    /// <summary>在数据目录的 src/ 下写一个最小的主题目录：清单、首页模板、样式。</summary>
    private async Task<string> WriteThemeAsync(string id, string version, string extra)
    {
        var directory = Path.Combine(_dataDirectory, "src", id);
        Directory.CreateDirectory(Path.Combine(directory, "templates"));
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        await File.WriteAllTextAsync(Path.Combine(directory, "theme.json"), Manifest(id, version, extra), Ct);
        await File.WriteAllTextAsync(Path.Combine(directory, "templates", "index.liquid"), "{% layout 'base' %}<p>" + id + "</p>", Ct);
        await File.WriteAllTextAsync(Path.Combine(directory, "assets", "main.css"), "body { color: #123456; }", Ct);
        return directory;
    }

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await CliApp.RunAsync(["--data-directory", _dataDirectory, .. args], output, error, RepositoryRoot, Ct);
        return (exitCode, output.ToString(), error.ToString());
    }
}
