using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NetPress.Localization;

namespace NetPress.Kernel.Tests.Localization;

/// <summary>单站点验证官方本地化接口、模块隔离、语言包更新和并发请求。</summary>
public sealed class TranslatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "netpress-tests", "i18n-" + Guid.NewGuid().ToString("N"));
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时文件被占用时交给系统清理。
        }
    }

    [Fact]
    public async Task 单站点按模块查显式资源_父文化回退_五秒更新且并发请求语言隔离()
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

            msgid "Common.Save"
            msgstr "Save locally"

            #: client/editor/src/app/demo.ts:1
            msgid "Scenario.Shared"
            msgstr "Core label"

            msgid "Scenario.Deleted"
            msgstr "Deleted {0} items"

            msgctxt "verb"
            msgid "Scenario.Publish"
            msgstr "Publish"

            #: client/npui/src/demo.ts:1
            msgid "Scenario.Comments"
            msgid_plural "Scenario.CommentsPlural"
            msgstr[0] "{0} comment"
            msgstr[1] "{0} comments"

            msgctxt "summary"
            msgid "Scenario.Comments"
            msgid_plural "Scenario.CommentsPlural"
            msgstr[0] "Summary: {0} comment"
            msgstr[1] "Summary: {0} comments"

            #, fuzzy
            msgid "Scenario.Unreviewed"
            msgstr "Fuzzy"

            msgid "Scenario.Empty"
            msgstr ""
            """);
        File.WriteAllText(Path.Combine(languages, "netpress-en.po"), """
            msgid ""
            msgstr ""
            "Content-Type: text/plain; charset=UTF-8\n"

            msgid "Scenario.Shared"
            msgstr "Parent label"

            msgid "Scenario.ParentOnly"
            msgstr "Only in en"

            msgid "Scenario.Empty"
            msgstr "Parent translation"
            """);
        File.WriteAllText(Path.Combine(languages, "netpress-zh-CN.po"), """
            msgid ""
            msgstr ""
            "Content-Type: text/plain; charset=UTF-8\n"
            "Plural-Forms: nplurals=1; plural=0;\n"

            #: client/editor/src/app/demo.ts:1
            msgid "Scenario.Shared"
            msgstr "核心标签"

            #: client/npui/src/demo.ts:1
            msgid "Scenario.Comments"
            msgid_plural "Scenario.CommentsPlural"
            msgstr[0] "{0} 条评论"
            """);
        File.WriteAllText(Path.Combine(plugin, "languages", "demo-en-US.po"), """
            msgid ""
            msgstr ""
            "Content-Type: text/plain; charset=UTF-8\n"

            #: src/editor.ts:1
            msgid "Scenario.Shared"
            msgstr "Plugin label"

            #: components/Panel.tsx:12
            msgid "Scenario.PluginOnly"
            msgstr "Plugin panel"
            """);
        File.WriteAllText(Path.Combine(plugin, "languages", "demo-zh-CN.po"), """
            msgid ""
            msgstr ""
            "Content-Type: text/plain; charset=UTF-8\n"

            #: src/editor.ts:1
            msgid "Scenario.Shared"
            msgstr "插件标签"
            """);

        var time = new FakeTimeProvider();
        var options = new NetPress.Localization.LocalizationOptions { LanguagesDirectory = languages };
        var catalogs = new TranslationCatalogs(options, new Dictionary<string, string>(StringComparer.Ordinal) { ["demo"] = plugin }, NullLogger.Instance, time);
        var factory = new PoLocalizerFactory(catalogs, site: null, options, resourceDomains: new Dictionary<System.Reflection.Assembly, string> { [typeof(TranslatorTests).Assembly] = "demo" });
        IStringLocalizer localizer = factory.Create(TextDomains.Core, string.Empty);
        var demo = factory.Create("demo", string.Empty);

        // 无环境文化时回退显式中文资源，SDK 独立宿主也能解析稳定键。
        RequestLocale.Set(null);
        Assert.Equal("保存", localizer["Common.Save"].Value);
        Assert.Equal("保存", I18n.Source["Common.Save"].Value);
        Assert.False(I18n.Source["Common.Save"].ResourceNotFound);
        Assert.Equal("核心标签", localizer["Scenario.Shared"].Value);
        Assert.Equal("插件标签", demo["Scenario.Shared"].Value);

        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        Assert.Equal("Save locally", localizer["Common.Save"].Value);
        Assert.Equal("Deleted 3 items", localizer["Scenario.Deleted", 3].Value);
        Assert.Equal("Cancel", localizer["Common.Cancel"].Value);
        Assert.Equal("Only in en", localizer["Scenario.ParentOnly"].Value);
        Assert.Equal("Parent translation", localizer["Scenario.Empty"].Value);
        Assert.Equal("Publish", localizer.TranslateContext("verb", "Scenario.Publish"));
        Assert.True(localizer["noun\u0004Scenario.Publish"].ResourceNotFound);
        Assert.Equal("Scenario.Missing", localizer["Scenario.Missing"].Value);
        Assert.True(localizer["Scenario.Missing"].ResourceNotFound);
        Assert.True(localizer["Scenario.Unreviewed"].ResourceNotFound);
        Assert.Equal("{0} comment", localizer.TranslatePlural("Scenario.Comments", "Scenario.CommentsPlural", 1));
        Assert.Equal("{0} comments", localizer.TranslatePlural("Scenario.Comments", "Scenario.CommentsPlural", 0));
        Assert.Equal("{0} comments", localizer.TranslatePlural("Scenario.Comments", "Scenario.CommentsPlural", (long)int.MaxValue + 1));
        Assert.Equal("Summary: {0} comments", localizer.TranslatePluralContext("summary", "Scenario.Comments", "Scenario.CommentsPlural", 2));

        // 同名键只在指定模块查找，核心和插件都不能借用对方的资源。
        Assert.Equal("Core label", localizer["Scenario.Shared"].Value);
        Assert.Equal("Plugin label", demo["Scenario.Shared"].Value);
        Assert.Equal("Plugin label", factory.Create(typeof(TranslatorTests))["Scenario.Shared"].Value);
        Assert.True(localizer["Scenario.PluginOnly"].ResourceNotFound);
        Assert.True(demo["Common.Save"].ResourceNotFound);
        Assert.Equal("Plugin panel", demo["Scenario.PluginOnly"].Value);
        // 插件缺译仍按数量选择回退键，不能把上下文分隔符泄漏到界面。
        Assert.Equal("Scenario.Missing", demo.TranslatePlural("Scenario.Missing", "Scenario.MissingPlural", 1));
        Assert.Equal("Scenario.MissingPlural", demo.TranslatePlural("Scenario.Missing", "Scenario.MissingPlural", 0));
        Assert.Equal("Scenario.MissingPlural", demo.TranslatePlural("Scenario.Missing", "Scenario.MissingPlural", (long)int.MaxValue + 1));
        Assert.Equal("Scenario.Missing", demo.TranslateContext("summary", "Scenario.Missing"));
        Assert.Equal("Scenario.MissingPlural", demo.TranslatePluralContext("summary", "Scenario.Missing", "Scenario.MissingPlural", 2));
        var missing = demo["summary\u0004Scenario.Missing", new PluralTranslation(2, "summary\u0004Scenario.MissingPlural")];
        Assert.True(missing.ResourceNotFound);
        Assert.Equal("summary\u0004Scenario.Missing", missing.Name);
        var all = localizer.GetAllStrings(true).ToDictionary(static value => value.Name, static value => value.Value, StringComparer.Ordinal);
        Assert.Equal("Core label", all["Scenario.Shared"]);
        Assert.Equal("Only in en", all["Scenario.ParentOnly"]);
        Assert.False(all.ContainsKey("Scenario.PluginOnly"));

        var client = new ClientTranslations(catalogs, localizer, options);
        var json = client.ToJson();
        using (var data = JsonDocument.Parse(json))
        {
            Assert.Equal("en-US", data.RootElement.GetProperty("locale").GetString());
            Assert.False(data.RootElement.TryGetProperty("messages", out _));
            var domains = data.RootElement.GetProperty("domains");
            var messages = domains.GetProperty(TextDomains.Core).GetProperty("messages");
            Assert.Equal("Core label", messages.GetProperty("Scenario.Shared").GetString());
            Assert.False(messages.TryGetProperty("Scenario.PluginOnly", out _));
            Assert.False(messages.TryGetProperty("Scenario.ParentOnly", out _));
            // 覆盖文件没有源码标记，也能覆盖内置客户端键。
            Assert.Equal("Save locally", messages.GetProperty("Common.Save").GetString());
            Assert.Equal("Plugin label", domains.GetProperty("demo").GetProperty("messages").GetProperty("Scenario.Shared").GetString());
            var plural = domains.GetProperty(TextDomains.Core).GetProperty("plurals").GetProperty("Scenario.Comments");
            Assert.Equal("(n != 1)", plural.GetProperty("rule").GetString());
            Assert.Equal(new[] { "{0} comment", "{0} comments" }, plural.GetProperty("forms").EnumerateArray().Select(static value => value.GetString()));
        }
        Assert.Same(json, client.ToJson());

        // 共享单例在两个异步请求交错执行时，语言和客户端缓存仍按请求隔离。
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task ReadRequestAsync(string locale, string coreLabel, string pluginLabel, bool first)
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(locale);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
            if (first)
            {
                entered.SetResult();
                await bothEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
            }
            else
            {
                await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
                bothEntered.SetResult();
            }
            await Task.Yield();
            Assert.Equal(coreLabel, localizer["Scenario.Shared"].Value);
            Assert.Equal(pluginLabel, demo["Scenario.Shared"].Value);
            using var data = JsonDocument.Parse(client.ToJson());
            Assert.Equal(locale, data.RootElement.GetProperty("locale").GetString());
            var domains = data.RootElement.GetProperty("domains");
            Assert.Equal(coreLabel, domains.GetProperty(TextDomains.Core).GetProperty("messages").GetProperty("Scenario.Shared").GetString());
            Assert.Equal(pluginLabel, domains.GetProperty("demo").GetProperty("messages").GetProperty("Scenario.Shared").GetString());
        }
        await Task.WhenAll(ReadRequestAsync("en-US", "Core label", "Plugin label", true), ReadRequestAsync("zh-CN", "核心标签", "插件标签", false));
        Assert.Equal("en-US", CultureInfo.CurrentUICulture.Name);

        // 精确验证五秒重查边界，服务端和浏览器资源一起更新。
        var stamp = File.GetLastWriteTimeUtc(core);
        File.WriteAllText(core, File.ReadAllText(core).Replace("Save locally", "Save updated", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(core, stamp.AddMinutes(1));
        time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal("Save locally", localizer["Common.Save"].Value);
        Assert.Same(json, client.ToJson());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("Save updated", localizer["Common.Save"].Value);
        using (var data = JsonDocument.Parse(client.ToJson()))
        {
            Assert.Equal("Save updated", data.RootElement.GetProperty("domains").GetProperty(TextDomains.Core).GetProperty("messages").GetProperty("Common.Save").GetString());
        }

        RequestLocale.Set("zh-CN");
        Assert.Equal("{0} 条评论", localizer.TranslatePlural("Scenario.Comments", "Scenario.CommentsPlural", 2));
        using var chinese = JsonDocument.Parse(client.ToJson());
        var chinesePlural = chinese.RootElement.GetProperty("domains").GetProperty(TextDomains.Core).GetProperty("plurals").GetProperty("Scenario.Comments");
        Assert.Equal("0", chinesePlural.GetProperty("rule").GetString());
        Assert.Equal("{0} 条评论", Assert.Single(chinesePlural.GetProperty("forms").EnumerateArray()).GetString());
        RequestLocale.Set("zh");
        Assert.Equal("保存", localizer["Common.Save"].Value);
    }
}
