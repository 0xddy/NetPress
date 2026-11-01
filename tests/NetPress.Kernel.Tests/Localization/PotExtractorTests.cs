using NetPress.Localization.Extraction;

namespace NetPress.Kernel.Tests.Localization;

/// <summary>源码提取器：C# / Razor 的各种调用形态、Liquid 与 TS、注释与译者说明、未翻译中文扫描、合成 POT 条目。</summary>
public sealed class PotExtractorTests
{
    [Fact]
    public void CSharp与Razor的各种调用形态都提取到_逐字内插原始字面量不认()
    {
        const string source = """"
            using NetPress.Localization;

            internal sealed class Demo
            {
                private readonly ITranslator _translator;

                public string Title => T["标题"];

                public string Hello(string name) => this.T["你好 {0}", name];

                public string Both() => _translator["甲"] + Translator["乙"];

                public string Calls(long count) => _translator.Translate("原文\n第二行")
                    + _translator.TranslateContext("状态", "发布")
                    + _translator.TranslatePlural(
                        "{0} 条评论",
                        "{0} 条评论（复数）",
                        count)
                    + _translator.TranslatePluralContext("计数", "一项", "多项", count);

                public static readonly string Label = I18n.Mark("内容类型");
                public static readonly string Other = Mark("分类法");
                public static readonly string Raw = @"逐字" + $"内插{Label}" + """原始""";
            }
            """";

        var messages = SourceScanner.Scan("src/Demo/Demo.cs", source);

        string[] expected = ["标题", "你好 {0}", "甲", "乙", "原文\n第二行", "发布", "{0} 条评论", "一项", "内容类型", "分类法"];
        Assert.Equal(expected, messages.Select(static m => m.Id).ToArray());
        Assert.Equal("状态", messages[5].Context);
        Assert.Equal("{0} 条评论（复数）", messages[6].PluralId);
        Assert.Equal("计数", messages[7].Context);
        Assert.Equal("多项", messages[7].PluralId);
        Assert.All(messages, static m => Assert.Equal("src/Demo/Demo.cs", m.File));

        // 行号是原文字面量所在行（复数调用的单数原文另起一行）
        var lines = source.Split('\n');
        Assert.Equal(Array.FindIndex(lines, static l => l.Contains("T[\"标题\"]", StringComparison.Ordinal)) + 1, messages[0].Line);
        Assert.Equal(Array.FindIndex(lines, static l => l.Contains("\"{0} 条评论\",", StringComparison.Ordinal)) + 1, messages[6].Line);

        const string razor = """"
            @* translators: 后台顶栏 *@
            <h1>@T["仪表盘"]</h1>
            @* @T["注释里的"] *@
            <!-- @T["HTML 注释里的"] -->
            <a href="https://example.com/a//b">@T["链接"]</a>
            @code {
                private string Name => T["名字"];
            }
            """";

        var razorMessages = SourceScanner.Scan("src/Admin/Page.razor", razor);

        Assert.Equal(["仪表盘", "链接", "名字"], razorMessages.Select(static m => m.Id).ToArray());
        Assert.Equal("后台顶栏", razorMessages[0].Comment);
        Assert.True(SourceScanner.Supports("src/Admin/Page.RAZOR"));
        Assert.False(SourceScanner.Supports("docs/plan/41.html"));
    }

    [Fact]
    public void Liquid与TS的调用形态都提取到()
    {
        const string liquid = """"
            {# translators: 文章列表标题 #}
            <h2>{{ '文章' | t }}</h2>
            {{ "评论" | t }}
            {% comment %}{{ '注释里的' | t }}{% endcomment %}
            {{ '不是翻译' | upcase }}
            {{ "带转义 \" 的" | t }}
            """";

        var liquidMessages = SourceScanner.Scan("themes/demo/templates/list.liquid", liquid);

        Assert.Equal(["文章", "评论", "带转义 \" 的"], liquidMessages.Select(static m => m.Id).ToArray());
        Assert.Equal("文章列表标题", liquidMessages[0].Comment);

        const string script = """"
            import { __, _x, _n, _nx } from "./i18n";

            // translators: 保存按钮
            const a = __("保存");
            const b = _x("状态", "发布");
            const c = _n("%d 条", "%d 条（复数）", n);
            const d = _nx("计数", "一项", "多项", n);
            const e = foo__("不是调用");
            const f = __(`反引号`);
            const g = __(`不认 ${x}`);
            /* 注释 __("注释里的") */
            const h = __("带转义\n的");
            """";

        var scriptMessages = SourceScanner.Scan("client/editor/src/ui.tsx", script);

        Assert.Equal(["保存", "发布", "%d 条", "一项", "反引号", "带转义\n的"], scriptMessages.Select(static m => m.Id).ToArray());
        Assert.Equal("保存按钮", scriptMessages[0].Comment);
        Assert.Equal("状态", scriptMessages[1].Context);
        Assert.Equal("%d 条（复数）", scriptMessages[2].PluralId);
        Assert.Equal("计数", scriptMessages[3].Context);
        Assert.Equal("多项", scriptMessages[3].PluralId);
    }

    [Fact]
    public void 注释里的调用不提取_译者说明取紧挨着的上一行()
    {
        const string source = """"
            internal sealed class Demo
            {
                // 这里是 T["行注释里的"]
                /* 块注释 T["块里的"] */
                /// <summary>T["文档注释里的"]</summary>
                public string Url => "https://example.com//x" + T["网址"];

                public char Quote => '"';

                public string Quoted => T["引号之后"];

                // translators: 侧栏标题
                public string A => T["侧栏"];

                /* translators: 按钮 */
                public string B => T["保存"];

                public string C => T["没有说明"];
            }
            """";

        var messages = SourceScanner.Scan("src/Demo/Demo.cs", source);

        Assert.Equal(["网址", "引号之后", "侧栏", "保存", "没有说明"], messages.Select(static m => m.Id).ToArray());
        Assert.Equal([null, null, "侧栏标题", "按钮", null], messages.Select(static m => m.Comment).ToArray());
    }

    [Fact]
    public void 未翻译的中文扫描跳过注释日志与翻译调用()
    {
        const string source = """"
            internal sealed partial class Demo
            {
                private readonly ILogger<Demo> _logger;

                // 这是注释里的中文，不算
                /// <summary>文档注释里的中文，不算</summary>
                public string A => T["翻译过的"];

                public string B => "写死的中文";

                private const string Note = "另一处写死";

                public void Run()
                {
                    _logger.LogInformation("日志里的中文 {Id}", 1);
                    Logger.Error("另一处日志中文");
                    var key = nameof(中文属性);
                }

                [LoggerMessage(Level = LogLevel.Information, Message = "带中文的日志模板")]
                private partial void Logged();

                public string D => "放行的中文"; // i18n: ignore
            }
            """";

        var hits = UntranslatedText.Find("src/Demo/Demo.cs", source);

        var lines = source.Split('\n');
        Assert.Equal(["public string B => \"写死的中文\";", "private const string Note = \"另一处写死\";"], hits.Select(static h => h.Text).ToArray());
        Assert.All(hits, h => Assert.Equal(lines[h.Line - 1].Trim(), h.Text));

        const string script = """"
            // 注释里的中文
            const a = __("翻译过的");
            const b = "写死的中文";
            const c = "放行"; // i18n: ignore
            const expression = /^```[，'"/]/g;
            // 正则里的引号和反引号不能吞掉后面的注释。
            const html = `<img src="${src.replace(/"/g, "&quot;")}" />`;
            /* 模板插值中正则后的注释也不算文案 */
            const ratio = width / height;
            const d = __("除法之后");
            """";

        Assert.Equal(["const b = \"写死的中文\";"], UntranslatedText.Find("client/npui/src/x.ts", script).Select(static h => h.Text).ToArray());
    }

    [Fact]
    public void 合成POT时同一条原文并成一条_出处去重并排序()
    {
        List<ExtractedMessage> messages =
        [
            new(null, "乙", null, "src/B.cs", 10, "说明"),
            new(null, "乙", null, "src/A.cs", 3, "说明"),
            new(null, "乙", null, "src/B.cs", 10, null),
            new("状态", "乙", null, "src/C.cs", 1, null),
            new(null, "甲 {0} 项", "甲 {0} 项（复数）", "src/A.cs", 20, null),
        ];

        var entries = PotExtractor.BuildEntries(messages);

        Assert.Equal(3, entries.Count);
        Assert.Null(entries[0].Context);
        Assert.Equal("乙", entries[0].Id);
        Assert.Equal(["src/A.cs:3", "src/B.cs:10"], entries[0].References);
        Assert.Equal(["说明"], entries[0].ExtractedComments);
        Assert.Equal([""], entries[0].Translations);
        Assert.Empty(entries[0].Flags);
        Assert.Equal("状态", entries[1].Context);
        Assert.Equal("甲 {0} 项", entries[2].Id);
        Assert.Equal("甲 {0} 项（复数）", entries[2].PluralId);
        Assert.Equal(["", ""], entries[2].Translations);
        Assert.Equal(["csharp-format"], entries[2].Flags);

        // 头部固定、顺序固定，不带日期
        var headers = PotExtractor.Headers("acme.plugin");
        Assert.Equal(
            ["Project-Id-Version", "MIME-Version", "Content-Type", "Content-Transfer-Encoding", "Language", "Plural-Forms", "X-Generator"],
            headers.Select(static h => h.Key).ToArray());
        Assert.Equal("acme.plugin", headers[0].Value);
        Assert.Equal(string.Empty, headers[4].Value);
        Assert.Equal("netpress i18n extract", headers[6].Value);
    }
}
