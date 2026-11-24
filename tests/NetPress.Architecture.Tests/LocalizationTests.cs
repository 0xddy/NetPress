using NetPress.Localization.Extraction;
using NetPress.Localization.Po;

namespace NetPress.Architecture.Tests;

/// <summary>
/// 界面文案都走翻译：后台、组件库、REST、核心区块、内置模块、核心模板与账号邮件的源码里不许有写死的中文——
/// 要么在翻译调用里（<c>T["…"]</c>、<c>Translate…(…)</c>、<c>I18n.Mark(…)</c>、Liquid 的 <c>| t</c>），要么是日志，要么那一行标了 <c>i18n: ignore</c>。
/// 这样 <c>netpress i18n extract</c> 提取出的 POT 才覆盖全部界面字符串。
/// </summary>
public sealed class LocalizationTests
{
    /// <summary>仓库根（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static readonly string Root = FindRoot();

    /// <summary>整目录扫的范围。</summary>
    private static readonly string[] Directories =
    [
        "src/NetPress.Admin",
        "src/NetPress.UI",
        "src/NetPress.Api",
        "src/NetPress.Blocks",
        "src/NetPress.Theming/core",
        "client/editor/src",
        "client/editor-sdk/src",
        "client/npui/src",
        "modules",
    ];

    /// <summary>单独点名的文件。</summary>
    private static readonly string[] Files =
    [
        "src/NetPress.Sdk/Mail/AccountMail.cs",
        "src/NetPress.Identity/CapabilityRegistry.cs",
        "src/NetPress.Identity/OAuthApplicationService.cs",
        "src/NetPress.Identity/OAuthEndpoints.cs",
    ];

    /// <summary>不扫：构建产物、迁移、生成代码、后台的规范页（设计板，不是给站点用户看的）。</summary>
    private static readonly string[] Excluded = ["/wwwroot/", "/obj/", "/bin/", "/Migrations/", "/Components/Pages/UiSpec/"];

    [Fact]
    public void 界面文案没有漏网的写死中文()
    {
        var hits = new List<string>();
        foreach (var file in Sources())
        {
            var relative = Path.GetRelativePath(Root, file).Replace('\\', '/');
            foreach (var (line, text) in UntranslatedText.Find(relative, File.ReadAllText(file)))
            {
                hits.Add($"{relative}:{line}: {text}");
            }
        }

        Assert.True(hits.Count == 0, $"{hits.Count} 处写死的中文（前 80 处）：\n{string.Join("\n", hits.Take(80))}");
    }

    [Fact]
    public void 源码稳定键全部存在于中英文资源中()
    {
        var extractor = new PotExtractor(Root);
        var actual = PotExtractor.ToCatalog(extractor.Scan(extractor.DefaultFiles()), "netpress");
        var languages = Path.Combine(Root, "src/NetPress.Localization/Languages");
        var chinese = PoParser.Parse(File.ReadAllText(Path.Combine(languages, "netpress-zh-CN.po")));
        var english = PoParser.Parse(File.ReadAllText(Path.Combine(languages, "netpress-en-US.po")));
        var errors = CatalogCompiler.Validate(actual, chinese, english);
        Assert.True(errors.Count == 0, string.Join("\n", errors));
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

    private static IEnumerable<string> Sources()
    {
        foreach (var directory in Directories)
        {
            var path = Path.Combine(Root, directory);
            if (!Directory.Exists(path))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var normalized = file.Replace('\\', '/');
                if (!SourceScanner.Supports(file) || normalized.EndsWith(".g.cs", StringComparison.Ordinal) || normalized.Contains(".test.", StringComparison.Ordinal) || normalized.EndsWith("/testing.ts", StringComparison.Ordinal))
                {
                    continue;
                }

                if (Excluded.Any(part => normalized.Contains(part, StringComparison.Ordinal)))
                {
                    continue;
                }

                yield return file;
            }
        }

        foreach (var file in Files)
        {
            yield return Path.Combine(Root, file);
        }
    }
}
