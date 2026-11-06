using NetPress.Localization.Extraction;
using NetPress.Localization.Po;

namespace NetPress.Kernel.Tests.Localization;

/// <summary>源码提取器：C# / Razor 的各种调用形态、Liquid 与 TS、注释与译者说明、未翻译中文扫描、合成 POT 条目。</summary>
public sealed class PotExtractorTests
{
    [Fact]
    public void API错误延迟翻译入口只提取实际翻译的键和标题()
    {
        const string source = """
            Problems.BadRequest("Errors.Invalid", new[] { "外部错误" }, Get(1, 2));
            Problems.NotFound(key: "Errors.Missing");
            Problems.Conflict("Errors.Conflict", "格式参数");
            Problems.InvalidPackageUrl("Errors.InvalidUrl");
            Problems.Rejected("Errors.Rejected");
            Problems.Rejected(messages);
            Problems.WithDetail(original, "Errors.Activation", "外部说明");
            Problems.Problem(StatusCodes.Status400BadRequest, "Errors.Title", "Errors.Detail", code: "协议错误码");
            Problems.Detail(StatusCodes.Status403Forbidden, "Errors.Forbidden", "外部说明", "协议错误码");
            Problems.Detail(code: "协议错误码", detail: "外部说明", title: "Errors.NamedTitle", statusCode: 400);
            Problems.BadRequestDetail("已翻译说明", code: "协议错误码");
            Problems.NotFoundDetail("外部说明");
            Problems.ConflictDetail("外部说明");
            Problems.InvalidPackageUrlDetail("外部说明");
            Problems.BadRequest(dynamicKey);
            Problems.BadRequest("Errors.Prefix" + suffix);
            Other.BadRequest("不是翻译入口");
            // Problems.NotFound("注释里的键");
            """;
        var messages = SourceScanner.Scan("src/NetPress.Api/Endpoints/Demo.cs", source);
        Assert.Equal(new[] { "Errors.Invalid", "Errors.Missing", "Errors.Conflict", "Errors.InvalidUrl", "Errors.Rejected",
            "Errors.Activation", "Errors.Title", "Errors.Detail", "Errors.Forbidden", "Errors.NamedTitle" }, messages.Select(static m => m.Id));

        // ApiSupport 包装器的裸调用中 title 会翻译，Detail 的正文和 code 均不翻译。
        var wrappers = SourceScanner.Scan("src/NetPress.Api/ApiSupport.cs", """
            Problem(400, "Errors.Title", "Errors.Invalid", arguments, code: "url");
            Detail(400, "Errors.Title", detail, "url");
            """);
        Assert.Equal(new[] { "Errors.Title", "Errors.Invalid", "Errors.Title" }, wrappers.Select(static m => m.Id));
    }

    [Fact]
    public void 稳定键资源从提取到三端编译保留上下文并拒绝损坏资源()
    {
        var messages = SourceScanner.Scan("src/Demo.cs", """
            var a = T["Common.Save"];
            var b = translator.TranslatePluralContext("计数", "List.Items", "List.Items", count);
            var c = Mark("Common.Save");
            """);
        var template = PotExtractor.ToCatalog(messages, "netpress");
        Assert.Equal(2, template.Entries.Count);
        Assert.Equal("List.Items", template.Entries[1].PluralId);
        var mixed = messages.Concat([new ExtractedMessage(null, "Common.Save", "Common.Save", "src/Demo.cs", 4, null)]).ToArray();
        var merged = PotExtractor.ToCatalog(mixed, "netpress");
        Assert.Equal("Common.Save", merged.Entries[0].PluralId);
        Assert.Equal(PoWriter.Write(merged), PoWriter.Write(PotExtractor.ToCatalog(mixed.Reverse(), "netpress")));
        Assert.Throws<InvalidOperationException>(() => PotExtractor.ToCatalog(messages.Concat(
            [new ExtractedMessage("计数", "List.Items", "List.OtherItems", "src/Demo.cs", 4, null)]), "netpress"));

        var chinese = PoParser.Parse("""
            msgid ""
            msgstr ""
            "Language: zh-CN\n"
            "Plural-Forms: nplurals=1; plural=0;\n"

            #: src/NetPress.UI/NpText.cs:8 client/demo.tsx:4
            msgid "Common.Save"
            msgstr "保存 \"草稿\"\n下一行"

            #: client/demo.ts:5
            msgctxt "计数"
            msgid "List.Items"
            msgid_plural "List.Items"
            msgstr[0] "{0} 项"
            """);
        var english = PoParser.Parse("""
            msgid ""
            msgstr ""
            "Language: en-US\n"
            "Plural-Forms: nplurals=2; plural=(n != 1);\n"

            msgid "Common.Save"
            msgstr "Save draft"

            msgctxt "计数"
            msgid "List.Items"
            msgid_plural "List.Items"
            msgstr[0] "{0} item"
            msgstr[1] "{0} items"
            """);
        Assert.Empty(CatalogCompiler.Validate(template, chinese, english));
        var sdk = CatalogCompiler.RenderSdk(chinese);
        Assert.Contains("\\u0004List.Items", sdk, StringComparison.Ordinal);
        Assert.Contains("IReadOnlyDictionary<string, string[]>", sdk, StringComparison.Ordinal);
        Assert.Contains("\\n", sdk, StringComparison.Ordinal);
        var ui = CatalogCompiler.RenderUi(chinese);
        Assert.Contains("namespace NetPress.UI;", ui, StringComparison.Ordinal);
        Assert.Contains("Common.Save", ui, StringComparison.Ordinal);
        Assert.DoesNotContain("List.Items", ui, StringComparison.Ordinal);
        var script = CatalogCompiler.RenderScript(chinese);
        Assert.Contains("sourcePlurals", script, StringComparison.Ordinal);
        Assert.Contains("rule: \"0\"", script, StringComparison.Ordinal);
        Assert.Contains("\\u0004List.Items", script, StringComparison.Ordinal);
        var reversed = new PoCatalog(chinese.Headers, chinese.Entries.Reverse().ToArray());
        Assert.Equal(sdk, CatalogCompiler.RenderSdk(reversed));
        Assert.Equal(script, CatalogCompiler.RenderScript(reversed));
        Assert.Equal(ui, CatalogCompiler.RenderUi(reversed));

        // 翻译保留旧出处或未同步出处时，浏览器与 UI 都按当前源码提取的 POT 选键。
        var currentSources = PotExtractor.ToCatalog(messages.Concat([
            new ExtractedMessage(null, "Common.Save", null, "src/NetPress.UI/NpText.cs", 8, null),
            new ExtractedMessage("计数", "List.Items", "List.Items", "client/demo.ts", 5, null),
        ]), "netpress");
        var noReferences = PoParser.Parse(string.Join('\n', PoWriter.Write(chinese).Split('\n').Where(static line => !line.StartsWith("#:", StringComparison.Ordinal))));
        Assert.Equal(ui, CatalogCompiler.RenderUi(noReferences, currentSources));
        var currentScript = CatalogCompiler.RenderScript(noReferences, currentSources);
        Assert.Contains("\\u0004List.Items", currentScript, StringComparison.Ordinal);
        Assert.DoesNotContain("Common.Save", CatalogCompiler.RenderScript(chinese, currentSources), StringComparison.Ordinal);

        // 两端实际共用的标签元数据需要参与提取和浏览器回退；名称、SVG 和普通 JSON 均不能误入。
        const string coreLabels = """
            [
              { "name": "Not.AKey", "label": "Common.Save", "content": "<svg aria-label=\"Not.AKey\"/>" }
            ]
            """;
        const string socialLabels = """
            { "demo": { "title": "Not.AKey", "titleKey": "Common.Save" } }
            """;
        var labels = PotExtractor.ScanLabelMetadata("src/NetPress.Blocks/Icons/core-icons.json", coreLabels)
            .Concat(PotExtractor.ScanLabelMetadata("client/npui/icons/social-icons/social-icons.json", socialLabels)).ToArray();
        Assert.Equal(["Common.Save", "Common.Save"], labels.Select(static item => item.Id));
        Assert.Equal([2, 1], labels.Select(static item => item.Line));
        Assert.Empty(PotExtractor.ScanLabelMetadata("content/untrusted.json", coreLabels));
        var labelSources = PotExtractor.ToCatalog(labels, "netpress");
        var labelScript = CatalogCompiler.RenderScript(noReferences, labelSources);
        Assert.Contains("Common.Save", labelScript, StringComparison.Ordinal);
        Assert.DoesNotContain("List.Items", labelScript, StringComparison.Ordinal);

        // 同一资源集经历损坏：重复 POT、缺项、未知项、空译文与占位符损坏都必须报错。
        var duplicate = new PoCatalog(template.Headers, template.Entries.Concat([template.Entries[0]]).ToArray());
        Assert.Contains(CatalogCompiler.Validate(duplicate, chinese, english), static e => e.Contains("POT 重复键", StringComparison.Ordinal));
        var damaged = new PoCatalog(english.Headers,
        [
            new PoEntry { Id = "Unknown.Key", Translations = ["unknown"] },
            new PoEntry { Context = "计数", Id = "List.Items", PluralId = "List.Items", Translations = ["item", ""] },
        ]);
        var errors = CatalogCompiler.Validate(template, chinese, damaged);
        Assert.Contains(errors, static e => e.Contains("缺失键", StringComparison.Ordinal));
        Assert.Contains(errors, static e => e.Contains("未知键", StringComparison.Ordinal));
        Assert.Contains(errors, static e => e.Contains("译文或复数形式不全", StringComparison.Ordinal));
        Assert.Contains(errors, static e => e.Contains("占位符不一致", StringComparison.Ordinal));
        var oldKeys = new PoCatalog(template.Headers,
        [
            new PoEntry { Id = "旧中文键" },
            new PoEntry { Id = "Common.Valid", PluralId = "旧复数键" },
            new PoEntry { Id = "Common.Bad_Key" },
            new PoEntry { Id = "Common.Bad\n" },
        ]);
        Assert.Equal(4, CatalogCompiler.Validate(oldKeys, chinese, english)
            .Count(static e => e.Contains("POT 非稳定语义键", StringComparison.Ordinal)));
    }

    [Fact]
    public void CSharp与Razor的各种调用形态都提取到_逐字内插原始字面量不认()
    {
        const string source = """"
            using NetPress.Localization;

            internal sealed class Demo
            {
                private readonly IStringLocalizer _translator;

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
                public string Dynamic(string suffix) => T["Not.AKey" + suffix]
                    + _translator.Translate("Not.AKey" + suffix) + I18n.Mark("Not.AKey" + suffix);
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
            const i = __("Not.AKey" + suffix);
            const j = _n("Not.AKey", "Not.AKey" + suffix, n);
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
