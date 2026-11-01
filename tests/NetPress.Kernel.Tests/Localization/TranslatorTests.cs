using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NetPress.Localization;

namespace NetPress.Kernel.Tests.Localization;

/// <summary>翻译器：按请求语言查译文、翻译表的层叠与回退、文件改动重载、给客户端的 JSON。</summary>
public sealed class TranslatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "netpress-tests", "i18n-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        RequestLocale.Set(null);
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // 留着也无妨
        }
    }

    [Fact]
    public void 按请求语言查译文_完整语言盖过语言部分_核心找不到再查插件域_文件改了会重载()
    {
        var languages = Path.Combine(_root, "languages");
        var plugin = Path.Combine(_root, "plugins", "demo");
        Directory.CreateDirectory(languages);
        Directory.CreateDirectory(Path.Combine(plugin, "languages"));
        var core = Path.Combine(languages, "netpress-en-US.po");
        File.WriteAllText(core, """
            msgid ""
            msgstr ""
            "Content-Type: text/plain; charset=UTF-8\n"
            "Plural-Forms: nplurals=2; plural=(n != 1);\n"

            msgid "保存"
            msgstr "Save"

            msgid "已删除 {0} 项"
            msgstr "Deleted {0} items"

            msgctxt "动词"
            msgid "发布"
            msgstr "Publish"

            #: client/npui/src/demo.ts:1
            msgid "{0} 条评论"
            msgid_plural "{0} 条评论"
            msgstr[0] "{0} comment"
            msgstr[1] "{0} comments"

            #: client/editor/src/app/demo.ts:1
            msgid "客户端文案"
            msgstr "Client text"

            #, fuzzy
            msgid "待校对"
            msgstr "Fuzzy"

            """);
        File.WriteAllText(Path.Combine(languages, "netpress-en.po"), """
            msgid ""
            msgstr ""
            "Content-Type: text/plain; charset=UTF-8\n"

            msgid "保存"
            msgstr "Save (en)"

            msgid "只在 en 里"
            msgstr "Only in en"

            """);
        File.WriteAllText(Path.Combine(plugin, "languages", "demo-en-US.po"), """
            msgid ""
            msgstr ""
            "Content-Type: text/plain; charset=UTF-8\n"

            #: src/editor.ts:1
            msgid "插件标签"
            msgstr "Plugin label"

            #: components/Panel.tsx:12
            msgid "插件面板"
            msgstr "Plugin panel"

            """);

        var time = new FakeTimeProvider();
        var options = new LocalizationOptions { LanguagesDirectory = languages };
        var catalogs = new TranslationCatalogs(options, new Dictionary<string, string>(StringComparer.Ordinal) { ["demo"] = plugin }, NullLogger.Instance, time);
        var translator = new Translator(catalogs, site: null, options);

        // 没有请求语言也没有站点：源语言，原样返回
        RequestLocale.Set(null);
        Assert.Equal("zh-CN", translator.Locale);
        Assert.Equal("保存", translator["保存"]);
        Assert.Equal(TextDomains.Core, translator.Domain);

        RequestLocale.Set("en-US");
        Assert.Equal("en-US", translator.Locale);
        Assert.Equal("Save", translator["保存"]);
        Assert.Equal("Deleted 3 items", translator["已删除 {0} 项", 3]);
        // 程序集自带的核心翻译表垫在最底层：数据目录里没写的词从那里来；哪里都没有的原样返回
        Assert.Equal("Cancel", translator["取消"]);
        Assert.Equal("这句哪份表里都没有", translator["这句哪份表里都没有"]);
        Assert.Equal("Publish", translator.TranslateContext("动词", "发布"));
        Assert.Equal("发布", translator.TranslateContext("名词", "发布"));
        Assert.Equal("{0} comment", translator.TranslatePlural("{0} 条评论", "{0} 条评论", 1));
        Assert.Equal("{0} comments", translator.TranslatePlural("{0} 条评论", "{0} 条评论", 2));
        Assert.Equal("Only in en", translator["只在 en 里"]);
        Assert.Equal("待校对", translator["待校对"]);
        Assert.Equal("Plugin label", translator["插件标签"]);

        var demo = translator.ForDomain("demo");
        Assert.Equal("demo", demo.Domain);
        Assert.Equal("Plugin label", demo["插件标签"]);
        Assert.Equal("保存", demo["保存"]);
        Assert.Same(translator, translator.ForDomain(TextDomains.Core));

        // 中文（源语言）不查表
        RequestLocale.Set("zh-CN");
        Assert.Equal("保存", translator["保存"]);
        RequestLocale.Set("zh");
        Assert.Equal("保存", translator["保存"]);

        // 改了文件：几秒内还用缓存，过了重查节拍就重载
        RequestLocale.Set("en-US");
        var stamp = File.GetLastWriteTimeUtc(core);
        File.WriteAllText(core, File.ReadAllText(core).Replace("msgstr \"Save\"", "msgstr \"Save!\"", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(core, stamp.AddMinutes(1));
        Assert.Equal("Save", translator["保存"]);
        time.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal("Save!", translator["保存"]);

        // 客户端 JSON 带核心与插件的脚本文案，复数保留 PO 的形式与规则。
        var client = new ClientTranslations(catalogs, translator, options);
        var json = client.ToJson();
        Assert.Contains("\"locale\":\"en-US\"", json, StringComparison.Ordinal);
        Assert.Contains("\"客户端文案\":\"Client text\"", json, StringComparison.Ordinal);
        Assert.Contains("\"插件标签\":\"Plugin label\"", json, StringComparison.Ordinal);
        Assert.Contains("\"插件面板\":\"Plugin panel\"", json, StringComparison.Ordinal);
        using var data = System.Text.Json.JsonDocument.Parse(json);
        var plural = data.RootElement.GetProperty("plurals").GetProperty("{0} 条评论");
        Assert.Equal("(n != 1)", plural.GetProperty("rule").GetString());
        Assert.Equal(new[] { "{0} comment", "{0} comments" }, plural.GetProperty("forms").EnumerateArray().Select(static value => value.GetString()));
        // 覆盖文件可以省略源码出处，仍覆盖程序集里已标记为客户端的词。
        Assert.Equal("Save!", data.RootElement.GetProperty("messages").GetProperty("保存").GetString());
        Assert.DoesNotContain("Only in en", json, StringComparison.Ordinal);
        Assert.Same(json, client.ToJson());
        File.WriteAllText(core, File.ReadAllText(core).Replace("msgstr \"Save!\"", "msgstr \"Save again\"", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(core, stamp.AddMinutes(2));
        time.Advance(TimeSpan.FromSeconds(6));
        Assert.Contains("Save again", client.ToJson(), StringComparison.Ordinal);
        RequestLocale.Set("zh-CN");
        Assert.Equal("{\"locale\":\"zh-CN\",\"messages\":{}}", client.ToJson());
    }
}
