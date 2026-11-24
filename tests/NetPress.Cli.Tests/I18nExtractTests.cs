using System.Globalization;
using NetPress.Localization.Extraction;
using NetPress.Localization.Po;

namespace NetPress.Cli.Tests;

/// <summary>
/// 界面翻译（42 第 6 周）：<c>netpress i18n extract</c> 重新提取到临时文件，与仓库里的 <c>netpress.pot</c> 逐字比对——改了界面文案没重新提取就挂；
/// 中文与英文 PO 覆盖全部稳定键，中文回退表可重复生成，中英文译文占位符一致。
/// </summary>
public sealed class I18nExtractTests : IDisposable
{
    private readonly string _output = Path.Combine(Path.GetTempPath(), "netpress-tests", $"i18n-{Guid.NewGuid():N}", "netpress.pot");

    /// <summary>仓库根（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static string RepositoryRoot { get; } = FindRoot();

    private static string Languages => Path.Combine(RepositoryRoot, "src", "NetPress.Localization", "Languages");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 提取出的原文清单与仓库里的一字不差()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await CliApp.RunAsync(["i18n", "extract", "--root", RepositoryRoot, "--output", _output], output, error, RepositoryRoot, Ct);
        Assert.Equal(0, exitCode);
        Assert.Contains("已提取", output.ToString(), StringComparison.Ordinal);

        var expected = Path.Combine(Languages, "netpress.pot");
        Assert.True(File.Exists(expected), "仓库里没有 src/NetPress.Localization/Languages/netpress.pot：在仓库根运行 dotnet run --project src/NetPress.Cli -- i18n extract --output src/NetPress.Localization/Languages/netpress.pot 生成后提交");
        var actual = await File.ReadAllTextAsync(_output, Ct);
        Assert.True(
            string.Equals(await File.ReadAllTextAsync(expected, Ct), actual, StringComparison.Ordinal),
            "netpress.pot 与源码不一致：在仓库根运行 dotnet run --project src/NetPress.Cli -- i18n extract --output src/NetPress.Localization/Languages/netpress.pot 重新提取后提交，并给 netpress-en-US.po 补上新原文的译文");
    }

    [Fact]
    public async Task 两种语言覆盖全部稳定键且生成结果可重复()
    {
        var pot = PoParser.Parse(await File.ReadAllTextAsync(Path.Combine(Languages, "netpress.pot"), Ct));
        var chinese = PoParser.Parse(await File.ReadAllTextAsync(Path.Combine(Languages, "netpress-zh-CN.po"), Ct));
        var english = PoParser.Parse(await File.ReadAllTextAsync(Path.Combine(Languages, "netpress-en-US.po"), Ct));
        var errors = CatalogCompiler.Validate(pot, chinese, english);
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var directory = Path.GetDirectoryName(_output)!;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        string[] args = ["i18n", "compile", "--root", RepositoryRoot,
            "--sdk-output", Path.Combine(directory, "SourceMessages.g.cs"),
            "--client-output", Path.Combine(directory, "source.ts"),
            "--ui-output", Path.Combine(directory, "NpTextDefaults.g.cs")];
        Assert.Equal(0, await CliApp.RunAsync(args, output, error, RepositoryRoot, Ct));
        var expected = new[]
        {
            ("SourceMessages.g.cs", "src/NetPress.Sdk/Localization/SourceMessages.g.cs", CatalogCompiler.RenderSdk(chinese)),
            ("source.ts", "client/i18n/src/source.ts", CatalogCompiler.RenderScript(chinese, pot)),
            ("NpTextDefaults.g.cs", "src/NetPress.UI/NpTextDefaults.g.cs", CatalogCompiler.RenderUi(chinese, pot)),
        };
        foreach (var (name, committed, content) in expected)
        {
            Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(directory, name), Ct));
            Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(RepositoryRoot, committed), Ct));
        }

        Assert.Equal(0, await CliApp.RunAsync(args, output, error, RepositoryRoot, Ct));
        foreach (var (name, _, content) in expected)
        {
            Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(directory, name), Ct));
        }

        // 同一场景中模拟译者误加未知键，失败的编译不能覆盖上次成功结果。
        var invalidEnglish = new PoCatalog(english.Headers,
            english.Entries.Concat([new PoEntry { Id = "Unknown.Key", Translations = ["unknown"] }]).ToArray());
        var invalidPath = Path.Combine(directory, "invalid-en-US.po");
        await File.WriteAllTextAsync(invalidPath, PoWriter.Write(invalidEnglish), Ct);
        Assert.NotEqual(0, await CliApp.RunAsync([.. args, "--english", invalidPath], output, error, RepositoryRoot, Ct));
        Assert.Contains("Unknown.Key", error.ToString(), StringComparison.Ordinal);
        foreach (var (name, _, content) in expected)
        {
            Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(directory, name), Ct));
        }
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NetPress.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("找不到 NetPress 仓库根目录");
    }

    public void Dispose()
    {
        try
        {
            var directory = Path.GetDirectoryName(_output)!;
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // 留给系统临时目录清理
        }
    }
}
