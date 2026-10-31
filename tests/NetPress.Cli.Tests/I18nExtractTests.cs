using System.Globalization;
using System.Text.RegularExpressions;
using NetPress.Localization.Po;

namespace NetPress.Cli.Tests;

/// <summary>
/// 界面翻译（42 第 6 周）：<c>netpress i18n extract</c> 重新提取到临时文件，与仓库里的 <c>netpress.pot</c> 逐字比对——改了界面文案没重新提取就挂；
/// 英文翻译表 <c>netpress-en-US.po</c> 要覆盖 POT 里的每一条（含复数的每一形），占位符不能丢。
/// </summary>
public sealed partial class I18nExtractTests : IDisposable
{
    private readonly string _output = Path.Combine(Path.GetTempPath(), "netpress-tests", $"i18n-{Guid.NewGuid():N}", "netpress.pot");

    /// <summary>仓库根（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static string RepositoryRoot { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(I18nExtractTests).Assembly.Location)!, "..", "..", "..", ".."));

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
    public async Task 英文翻译表覆盖全部原文且占位符齐全()
    {
        var pot = PoParser.Parse(await File.ReadAllTextAsync(Path.Combine(Languages, "netpress.pot"), Ct));
        var english = PoParser.Parse(await File.ReadAllTextAsync(Path.Combine(Languages, "netpress-en-US.po"), Ct));
        Assert.Equal("en-US", english.Header("Language"));
        Assert.Equal(2, english.Plural.Count);

        var problems = new List<string>();
        foreach (var entry in pot.Entries)
        {
            if (!english.TryGet(entry.Context, entry.Id, out var translated) || !translated.IsTranslated)
            {
                problems.Add($"没有译文：{Describe(entry)}");
                continue;
            }

            var forms = entry.PluralId is null ? 1 : english.Plural.Count;
            if (translated.Translations.Count < forms || translated.Translations.Take(forms).Any(static t => t.Length == 0))
            {
                problems.Add($"复数形式不全：{Describe(entry)}");
                continue;
            }

            // 单数形按 msgid 查占位符，复数形按 msgid_plural 查（英文的单数常常不带数字：One plugin has an update available）
            for (var index = 0; index < forms; index++)
            {
                var form = translated.Translations[index];
                var sources = Placeholders(index == 0 ? entry.Id : entry.PluralId!);
                var missing = sources.Except(Placeholders(form), StringComparer.Ordinal).ToList();
                if (missing.Count > 0)
                {
                    problems.Add($"译文丢了占位符 {string.Join(" ", missing)}：{Describe(entry)} → {form}");
                }
            }
        }

        var stale = english.Entries.Where(e => !pot.TryGet(e.Context, e.Id, out _)).Select(Describe).ToList();
        Assert.True(problems.Count == 0, $"{problems.Count} 条（前 60 条）：\n{string.Join("\n", problems.Take(60))}");
        Assert.True(stale.Count == 0, $"netpress-en-US.po 里有 {stale.Count} 条 POT 里已经没有的原文（删掉或重新提取）：\n{string.Join("\n", stale.Take(60))}");
    }

    private static string Describe(PoEntry entry) => entry.Context is null ? entry.Id : $"[{entry.Context}] {entry.Id}";

    private static HashSet<string> Placeholders(string text) => PlaceholderPattern().Matches(text).Select(static m => m.Value).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderPattern();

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
