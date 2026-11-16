using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Contents.Tests;

/// <summary>把 <c>acme.test</c> 这组设置的变更记进 <see cref="Recorder"/>。</summary>
public sealed class SettingHookPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.On(SettingsHooks.Changed.For("acme.test"), static (e, ctx) =>
        {
            ctx.Services.GetRequiredService<Recorder>().Add($"changed:{e.Key}:{Raw(e.Before)}>{Raw(e.After)}");
            return ValueTask.CompletedTask;
        }, id: "acme-test");
    }

    private static string Raw(JsonElement? value) => value?.GetRawText() ?? "-";
}

/// <summary>主题样式：纯单元的分层合并、令牌编译与全局样式表三级规则；站点上的主题选项 / 变体管理端点与设置存储变更钩子；运行时变体、样式表端点与主题设置的校验 / 归一化 / 持久化。</summary>
public sealed class ThemeStyleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void 分层合并令牌编译与全局样式表三级规则()
    {
        // —— 步骤：分层合并，对象深度合并、数组按 slug 合并 ——
        var a = Element("""
            { "color": { "palette": [ { "slug": "primary", "value": "#111" }, { "slug": "text", "value": "#222" } ], "custom": true },
              "layout": { "contentSize": "720px" }, "spacing": { "scale": [ "4px", "8px" ] }, "scalar": "a" }
            """);
        var b = Element("""
            { "color": { "palette": [ { "slug": "primary", "value": "#333" }, { "slug": "extra", "value": "#444" } ] },
              "spacing": { "scale": [ "1rem" ] }, "scalar": "b" }
            """);
        var c = Element("""{ "color": { "palette": [ { "slug": "text", "value": "#555" } ] } }""");

        var merged = StyleMerge.Merge([a, b, c]);
        var replacement = StyleMerge.Merge([
            Element("""{"blocks":{"core/quote":{"backgroundImage":{"url":"/first.png","id":11,"title":"旧标题"}}}}"""),
            Element("""{"blocks":{"core/quote":{"backgroundImage":{"url":"/second.png"}}}}"""),
        ]);
        Assert.Equal("""{"url":"/second.png"}""", StyleMerge.Get(replacement, "blocks.core/quote.backgroundImage")!.Value.GetRawText());

        // 同 slug 覆盖且保持原位置，新 slug 追加
        Assert.Equal("primary=#333,text=#555,extra=#444", Slugs(merged, "color.palette"));
        Assert.True(StyleMerge.Get(merged, "color.custom")!.Value.GetBoolean());          // 对象深度合并：没被提到的键留着
        Assert.Equal("720px", StyleMerge.Get(merged, "layout.contentSize")!.Value.GetString());
        Assert.Equal(1, StyleMerge.Get(merged, "spacing.scale")!.Value.GetArrayLength());  // 普通数组整体替换
        Assert.Equal("b", StyleMerge.Get(merged, "scalar")!.Value.GetString());            // 标量覆盖
        Assert.Null(StyleMerge.Get(merged, "color.nope"));
        Assert.Null(StyleMerge.Get(merged, "scalar.deep"));
        var dimensionTheme = Element("""{"dimensions":{"dimensionSizes":[{"slug":"wide","size":"60%"}]},"blocks":{"core/button":{"dimensions":{"dimensionSizes":[{"slug":"wide","size":"180px"}]}}}}""");
        var dimensionStyles = Element("""{"blocks":{"core/button":{"width":"var:preset|dimension|wide"}}}""");
        Assert.Contains(".np-block-button-box{--np-button-width:180px;", StyleCss.Compile(dimensionStyles, dimensionTheme), StringComparison.Ordinal);

        // null 层跳过；非对象的层跳过；全为 null 返回 null
        Assert.Equal(Slugs(StyleMerge.Merge([a, b]), "color.palette"), Slugs(StyleMerge.Merge([a, null, b]), "color.palette"));
        Assert.Null(StyleMerge.Merge([null, null]));
        Assert.Null(StyleMerge.Merge([Element("[1,2]"), null]));

        // —— 步骤：令牌编译与清洗 ——
        var css = TokenCss.Compile(Element("""
            { "color": { "palette": [ { "slug": "primary", "value": "#2f5fd0" }, { "slug": "Bad", "value": "#fff" } ] },
              "typography": { "fontFamilies": [ { "slug": "body", "value": "serif" } ], "fontSizes": [ { "slug": "md", "value": "1rem" } ] },
              "layout": { "contentSize": "720px", "wideSize": "1200px" },
              "spacing": { "scale": [ "4px", "8px" ] } }
            """));

        Assert.Equal(
            ":root{--np-color-primary:#2f5fd0;--np-font-family-body:serif;--np-font-size-md:1rem;--np-layout-content:720px;--np-layout-wide:1200px;--np-spacing-1:4px;--np-spacing-2:8px;}",
            css);
        Assert.Equal(":root{--wp--preset--gradient--sky:linear-gradient(90deg,rgba(6,147,227,0.5) 10%,rgb(155,81,224) 100%);}",
            TokenCss.Compile(Element("""{"color":{"gradients":[{"slug":"sky","gradient":"linear-gradient(90deg,rgba(6,147,227,0.5) 10%,rgb(155,81,224) 100%)"},{"slug":"bad","gradient":"url(/bad)"}]}}""")));
        Assert.Null(TokenCss.Compile((JsonElement?)null));
        var hiddenGradients = Element("""{"color":{"defaultGradients":false,"gradients":[{"slug":"midnight","gradient":"radial-gradient(#abc 0%,#fff 100%)"}]}}""");
        Assert.Contains("--wp--preset--gradient--midnight:radial-gradient(#abc 0%,#fff 100%);", TokenCss.Compile(hiddenGradients), StringComparison.Ordinal);
        Assert.Contains(".has-pale-ocean-gradient-background{", StyleCss.Presets(hiddenGradients), StringComparison.Ordinal);
        var hiddenPresets = Element("""{"color":{"defaultPalette":false,"palette":[{"slug":"white","color":"#fefefe"}]},"typography":{"defaultFontSizes":false}}""");
        Assert.Contains("--np-color-white:#fefefe;", TokenCss.Compile(hiddenPresets), StringComparison.Ordinal);
        Assert.Contains("--np-color-black:#000000;", TokenCss.Compile(hiddenPresets), StringComparison.Ordinal);
        Assert.Contains("--np-font-size-normal:16px;", TokenCss.Compile(hiddenPresets), StringComparison.Ordinal);
        Assert.Contains(".has-white-color{color:var(--np-color-white)}", StyleCss.Presets(hiddenPresets), StringComparison.Ordinal);

        // 多层会先合并再编译
        Assert.Equal(
            ":root{--np-color-primary:#f00;--np-color-text:#222;}",
            TokenCss.Compile([
                Element("""{ "color": { "palette": [ { "slug": "primary", "value": "#111" }, { "slug": "text", "value": "#222" } ] } }"""),
                Element("""{ "color": { "palette": [ { "slug": "primary", "value": "#f00" } ] } }"""),
            ]));
        Assert.Null(TokenCss.Compile([null]));

        Assert.Equal("abcdefg", TokenCss.Sanitize("a<b>c{d}e;f\\g"));
        Assert.Equal("red", TokenCss.Sanitize("re\nd"));
        Assert.True(TokenCss.IsSlug("primary"));
        Assert.True(TokenCss.IsSlug("font-size-2"));
        Assert.False(TokenCss.IsSlug("Primary"));
        Assert.False(TokenCss.IsSlug("a_b"));
        Assert.False(TokenCss.IsSlug(""));

        // —— 步骤：全局样式表编译三级规则 ——
        var settings = Element("""
            { "color": { "palette": [ { "slug": "primary", "value": "#2f5fd0" }, { "slug": "surface", "value": "#ffffff" }, { "slug": "text", "value": "#1f2328" } ] },
              "typography": { "fontSizes": [ { "slug": "md", "value": "1rem" }, { "slug": "xl", "value": "1.75rem" } ] } }
            """);
        var styles = Element("""
            { "color": { "background": "surface", "text": "text" },
              "typography": { "fontSize": "md" },
              "elements": { "link": { "color": "primary" }, "h1": { "fontSize": "xl" }, "shiny": { "color": "primary" } },
              "blocks": { "core/quote": { "borderLeft": "4px solid primary", "shadowy": "x" }, "acme/card": { "padding": "1rem;}</style>" } } }
            """);

        var stylesCss = StyleCss.Compile(styles, settings)!;

        Assert.Equal(
            "body{background-color:var(--np-color-surface);color:var(--np-color-text);font-size:var(--np-font-size-md)}\n"
            + "a{color:var(--np-color-primary)}\n"
            + "h1{font-size:var(--np-font-size-xl)}\n"
            + ".np-block-quote{border-left:4px solid var(--np-color-primary)}\n"
            + ".np-block-acme-card{padding:1rem/style}\n",
            stylesCss);

        var hash = StyleCss.Hash(stylesCss);
        Assert.Equal(16, hash.Length);
        Assert.True(hash.All(static ch => char.IsAsciiDigit(ch) || ch is >= 'a' and <= 'f'));
        Assert.NotEqual(hash, StyleCss.Hash(stylesCss + "p{margin:0}"));

        Assert.Null(StyleCss.Compile(null, settings));
        Assert.Null(StyleCss.Compile(Element("{}"), settings));
        // 后台「全局样式」里写的自定义 CSS：styles.css 原样接在最后
        Assert.Equal(".x{color:red}\n", StyleCss.Compile(Element("""{ "css": "  .x{color:red}  " }"""), settings));
        Assert.EndsWith("p{margin:0}\n", StyleCss.Compile(Element("""{ "elements": { "blockquote": { "color": "primary" } }, "css": "p{margin:0}" }"""), settings)!, StringComparison.Ordinal);
        Assert.Null(StyleCss.Compile(Element("""{ "elements": { "shiny": { "color": "primary" } } }"""), settings));
    }

    [Fact]
    public void 站点背景保留旧版图片优先级并叠加新版渐变()
    {
        var legacy = Element("""
            {
                "color": { "background": "#abcdef", "gradient": "linear-gradient(90deg,#123456,#abcdef)" },
                "backgroundImage": { "id": 42, "url": "/media/site.png", "source": "file" },
                "backgroundSize": "cover",
                "backgroundPosition": "20% 30%",
                "backgroundRepeat": "no-repeat",
                "backgroundAttachment": "fixed"
            }
            """);
        var layered = StyleMerge.Merge([
            legacy,
            Element("""{ "background": { "gradient": "radial-gradient(#abcdef,#123456)" } }"""),
        ]);

        const string image = "url(\"/media/site.png\")";
        const string geometry = "background-size:cover;background-position:20% 30%;background-repeat:no-repeat;background-attachment:fixed";
        var legacyCss = StyleCss.Compile(legacy, null)!;
        Assert.Equal($"body{{background-color:#abcdef;background-image:linear-gradient(90deg,#123456,#abcdef);background-image:{image};{geometry}}}\n", legacyCss);

        var layeredCss = StyleCss.Compile(layered, null)!;
        Assert.StartsWith("body{background-color:#abcdef;", layeredCss, StringComparison.Ordinal);
        Assert.Contains(geometry, layeredCss, StringComparison.Ordinal);
        Assert.EndsWith($";background-image:radial-gradient(#abcdef,#123456), {image}}}\n", layeredCss, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 主题选项变体管理端点与设置存储变更钩子()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SettingHookPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await SeedAsync(site);

        // —— 步骤：主题选项与变体的管理端点 ——
        var options = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/options", users.Admin, cancellationToken: Ct));
        Assert.Equal(7, options.GetProperty("declarations").GetArrayLength());
        Assert.True(options.GetProperty("effective").GetProperty("showAuthorBox").GetBoolean());
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/options", users.Subscriber, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/admin/themes/nope/options", users.Admin, cancellationToken: Ct)).StatusCode);

        var put = await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/aurora/options", new { values = new { showAuthorBox = false, listStyle = "list" } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, put.StatusCode);
        var effective = ApiClient.Json(put).GetProperty("effective");
        Assert.Equal("list", effective.GetProperty("listStyle").GetString());
        Assert.False(effective.GetProperty("showAuthorBox").GetBoolean());

        var rejected = await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/aurora/options", new { values = new { listStyle = "grid" } }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, rejected.StatusCode);
        Assert.NotEqual(0, ApiClient.Json(rejected).GetProperty("errors").GetArrayLength());

        var variations = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/variations", users.Admin, cancellationToken: Ct));
        Assert.Equal(1, variations.GetArrayLength());
        Assert.Equal("dark", variations[0].GetProperty("id").GetString());
        Assert.False(variations[0].GetProperty("active").GetBoolean());

        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/aurora/settings", new { variation = "dark" }, users.Admin, cancellationToken: Ct)).StatusCode);
        var after = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/variations", users.Admin, cancellationToken: Ct));
        Assert.True(after[0].GetProperty("active").GetBoolean());
        Assert.Contains("--np-color-primary:#8ab4f8", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", "/api/v1/admin/themes/aurora/settings", null, users.Admin, cancellationToken: Ct)).StatusCode);
        var cleared = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/settings", users.Admin, cancellationToken: Ct));
        Assert.False(cleared.TryGetProperty("variation", out var variation) && variation.ValueKind is not JsonValueKind.Null);

        // —— 步骤：设置存储的读写与变更钩子 ——
        await using var scope = site.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingStore>();

        await settings.SaveAsync("acme.test", Element("""{"a":1}"""), cancellationToken: Ct);
        Assert.Equal(1, (await settings.GetAsync("acme.test", Ct))!.Value.GetProperty("a").GetInt32());
        Assert.Equal(["changed:acme.test:->{\"a\":1}"], factory.Recorder.Events);

        await settings.SaveAsync("acme.test", Element("""{"a":2}"""), cancellationToken: Ct);
        Assert.Equal("changed:acme.test:{\"a\":1}>{\"a\":2}", factory.Recorder.Events[1]);

        Assert.True(await settings.DeleteAsync("acme.test", Ct));
        Assert.Equal("changed:acme.test:{\"a\":2}>-", factory.Recorder.Events[2]);
        Assert.Null(await settings.GetAsync("acme.test", Ct));
        Assert.False(await settings.DeleteAsync("acme.test", Ct));

        // 半途撤销的设置不通知审计等订阅方；成功时按写入顺序在提交之后通知。
        var batch = scope.ServiceProvider.GetRequiredService<ISettingBatch>();
        var previousEvents = factory.Recorder.Events.Count;
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExecuteAsync(async token =>
        {
            await settings.SaveAsync("acme.test", Element("1"), cancellationToken: token);
            Assert.Equal(previousEvents, factory.Recorder.Events.Count);
            throw new InvalidOperationException("撤销这批写入");
        }, Ct));
        Assert.Null(await settings.GetAsync("acme.test", Ct));
        Assert.Equal(previousEvents, factory.Recorder.Events.Count);
        await batch.ExecuteAsync(async token =>
        {
            await settings.SaveAsync("acme.test", Element("2"), cancellationToken: token);
            Assert.True(await settings.DeleteAsync("acme.test", token));
            Assert.Equal(previousEvents, factory.Recorder.Events.Count);
        }, Ct);
        Assert.Equal(["changed:acme.test:->2", "changed:acme.test:2>-"], factory.Recorder.Events.Skip(previousEvents));

        _ = await Assert.ThrowsAsync<ArgumentException>(() => settings.SaveAsync("Bad Key", Element("""{"a":1}"""), cancellationToken: Ct));

        // 类型化读取：主题设置就存在同一张表里
        var themes = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
        Assert.False((await themes.SaveAsync("aurora", new ThemeSettings { Variation = "dark" }, Ct)).Vetoed);
        var stored = await settings.GetAsync("netpress.theme.aurora", ThemeSettingsJsonContext.Default.ThemeSettings, Ct);
        Assert.Equal("dark", stored!.Variation);
    }

    [Fact]
    public async Task 运行时变体用户全局样式样式表端点与主题设置校验持久化()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await SeedAsync(site);
        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();

        // —— 步骤：运行时的变体与用户全局样式 ——
        var dark = Assert.Single(runtime.Variations);
        Assert.Equal("dark", dark.Id);
        Assert.Equal("深色", dark.Title);

        Assert.Equal(["showAuthorBox", "listStyle", "heroText", "accentColor", "heroImage", "footerHtml", "adSlots"], runtime.Declarations.Select(static d => d.Name));
        var adSlots = runtime.Declarations.Single(static d => d.Name == "adSlots");
        Assert.Equal(ThemeOptionTypes.List, adSlots.Type);
        Assert.Equal(["position", "html"], adSlots.Item.Select(static d => d.Name));

        Assert.Contains("--np-color-muted:#57606a", runtime.TokensCss!, StringComparison.Ordinal);    // 核心默认补上的槽位
        Assert.Contains("--np-color-primary:#2f5fd0", runtime.TokensCss!, StringComparison.Ordinal);  // Aurora 的覆盖
        Assert.Contains(":where(.np-block-quote){", runtime.StylesCss!, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(runtime.StylesHash));
        Assert.Null(runtime.ActiveVariation);
        var plain = runtime.StylesHash;

        runtime.ApplySettings(new ThemeSettings { Variation = "dark" });
        Assert.Equal("dark", runtime.ActiveVariation);
        Assert.Contains("--np-color-primary:#8ab4f8", runtime.TokensCss!, StringComparison.Ordinal);
        Assert.NotEqual(plain, runtime.StylesHash);

        // 用户全局样式叠在变体之上
        runtime.ApplySettings(new ThemeSettings
        {
            Variation = "dark",
            Styles = Element("""{ "settings": { "color": { "palette": [ { "slug": "primary", "value": "#ff0000" } ] } } }"""),
        });
        Assert.Contains("--np-color-primary:#ff0000", runtime.TokensCss!, StringComparison.Ordinal);
        Assert.Contains("--np-color-surface:#0d1117", runtime.TokensCss!, StringComparison.Ordinal);

        // —— 步骤：样式表端点按哈希长期缓存 ——
        var hash = runtime.StylesHash!;

        Assert.Contains($"<link rel=\"stylesheet\" id=\"np-styles\" href=\"/_themes/_styles/{hash}.css\">", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        var css = await site.SendAsync($"/_themes/_styles/{hash}.css", Ct);
        Assert.Equal(StatusCodes.Status200OK, css.StatusCode);
        Assert.StartsWith("text/css", css.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("immutable", css.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        Assert.Contains("body{", css.Body, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/_themes/_styles/0000000000000000.css", Ct)).StatusCode);

        // —— 步骤：主题设置的校验、归一化与持久化 ——
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            Assert.Null((await store.GetAsync("aurora", Ct)).Variation);
            Assert.Equal(["主题 nope 不存在"], (await store.SaveAsync("nope", ThemeSettings.Empty, Ct)).Messages);

            var bad = await store.SaveAsync("aurora", new ThemeSettings
            {
                Variation = "nope",
                Options = Element("""{ "nope": 1, "listStyle": "grid", "accentColor": "red", "heroImage": 0, "adSlots": [ "x" ] }"""),
            }, Ct);
            Assert.True(bad.Vetoed);
            Assert.Equal(
            [
                "风格变体 nope 不存在",
                "选项 nope 没有在主题清单里声明",
                "选项 listStyle 只能是：card / list",
                "选项 accentColor 必须是 #rgb / #rrggbb / #rrggbbaa 颜色",
                "选项 heroImage 必须是正整数 ID",
                "选项 adSlots[0] 必须是对象",
            ], bad.Messages);

            // 合法保存：值归一化（字符串的 true 变布尔、颜色小写、ID 变数字）
            var saved = await store.SaveAsync("aurora", new ThemeSettings
            {
                Options = Element("""{ "showAuthorBox": "true", "listStyle": "list", "accentColor": "#2F5FD0", "heroImage": 7, "adSlots": [ { "position": "sidebar", "html": "<b>广告</b>" } ] }"""),
            }, Ct);
            Assert.False(saved.Vetoed);
            var options = saved.Settings!.Options!.Value;
            Assert.Equal(JsonValueKind.True, options.GetProperty("showAuthorBox").ValueKind);
            Assert.Equal("list", options.GetProperty("listStyle").GetString());
            Assert.Equal("#2f5fd0", options.GetProperty("accentColor").GetString());
            Assert.Equal(7, options.GetProperty("heroImage").GetInt64());
            Assert.Equal("sidebar", options.GetProperty("adSlots")[0].GetProperty("position").GetString());

            var reread = (await store.GetAsync("aurora", Ct)).Options!.Value;
            Assert.Equal(JsonValueKind.True, reread.GetProperty("showAuthorBox").ValueKind);
            Assert.Equal("#2f5fd0", reread.GetProperty("accentColor").GetString());

            // 系统身份（没有 HTTP 上下文）可以提交不经清洗的 HTML
            var unfiltered = await store.SaveAsync("aurora", new ThemeSettings { Options = Element("""{ "footerHtml": "<p>脚</p><script>alert(1)</script>" }""") }, Ct);
            Assert.Contains("<script>", unfiltered.Settings!.Options!.Value.GetProperty("footerHtml").GetString()!, StringComparison.Ordinal);
        }

        // 匿名访客：HTML 被清洗
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext();
        try
        {
            await using var scope = site.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            var filtered = await store.SaveAsync("aurora", new ThemeSettings { Options = Element("""{ "footerHtml": "<p>脚</p><script>alert(1)</script>" }""") }, Ct);
            var html = filtered.Settings!.Options!.Value.GetProperty("footerHtml").GetString()!;
            Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
            Assert.Contains("<p>脚</p>", html, StringComparison.Ordinal);
        }
        finally
        {
            accessor.HttpContext = null;
        }

        // 保存后运行时的选项值与模板变量跟着变
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            Assert.False((await store.SaveAsync("aurora", new ThemeSettings
            {
                Variation = "dark",
                Options = Element("""{ "showAuthorBox": false, "heroText": "首页标语" }"""),
            }, Ct)).Vetoed);

            var templates = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            Assert.False((await templates.SaveAsync("aurora", "templates/index.liquid", "{% layout 'base' %}[{{ theme.options.showAuthorBox }}|{{ theme.options.heroText }}|{{ theme.variation }}]", Ct)).Vetoed);
        }

        var current = site.Shell.Services.GetRequiredService<ThemeRuntime>();
        Assert.False(Assert.IsType<bool>(current.OptionValues["showAuthorBox"]));
        Assert.Equal("dark", current.ActiveVariation);
        Assert.Contains("[false|首页标语|dark]", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        // Shell 重建后设置仍在（从库里装回新运行时）
        Assert.True((await site.ReloadAsync([typeof(PostsPlugin)], Ct)).Succeeded);
        var rebuilt = site.Shell.Services.GetRequiredService<ThemeRuntime>();
        Assert.Equal("dark", rebuilt.ActiveVariation);
        Assert.False(Assert.IsType<bool>(rebuilt.OptionValues["showAuthorBox"]));
        Assert.Contains("[false|首页标语|dark]", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 分隔符默认样式按当前主题合并并校验权限版本和画布作用域()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await SeedAsync(site);
        const string path = "/api/v1/admin/themes/active/separator-styles";

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, path, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, path, users.Editor, cancellationToken: Ct)).StatusCode);
        var initial = ApiClient.Json(await ApiClient.GetAsync(site, path, users.Admin, cancellationToken: Ct));
        Assert.Equal("aurora", initial.GetProperty("theme").GetString());
        Assert.Equal(-1, initial.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Object, initial.GetProperty("values").ValueKind);

        // 已有选项、变体、令牌与兄弟区块必须在局部补丁后保留。
        var seeded = await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/aurora/settings", new
        {
            variation = "dark",
            options = new { heroText = "保留标语", showAuthorBox = false },
            styles = new
            {
                settings = new { color = new { palette = new[] { new { slug = "primary", value = "#abcdef" } } } },
                styles = Element("""{"blocks":{"core/paragraph":{"color":"#123456","padding":"8px 13px","border":"1px solid #123456","borderLeft":"3px dotted #456789","borderRadius":"1px"},"core/separator":{"marginBottom":"8px"},"core/quote":{"elements":{"link":{":hover":{"color":{"text":"#aabbcc80"}}},"h2":{"color":{"background":"#f00"}}}}}}"""),
            },
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, seeded.StatusCode);
        var before = ApiClient.Json(await ApiClient.GetAsync(site, path, users.Admin, cancellationToken: Ct));
        var version = before.GetProperty("version").GetInt32();
        Assert.Equal("8px", before.GetProperty("values").GetProperty("marginBottom").GetString());
        var patch = new { theme = "aurora", version, changes = new { backgroundColor = "#c0ffee", gradient = "linear-gradient(90deg,#abc 0%,#fff 100%)", marginTop = "-2rem" } };
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PATCH", path, patch, users.Editor, cancellationToken: Ct)).StatusCode);
        var applied = await ApiClient.SendAsync(site, "PATCH", path, patch, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, applied.StatusCode);
        var state = ApiClient.Json(applied);
        Assert.True(state.GetProperty("version").GetInt32() > version);
        Assert.Equal("#c0ffee", state.GetProperty("values").GetProperty("backgroundColor").GetString());
        Assert.Equal("8px", state.GetProperty("values").GetProperty("marginBottom").GetString());
        Assert.Equal(state.GetRawText(), ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", path, patch, users.Admin, cancellationToken: Ct)).GetRawText());
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "PATCH", path, new { theme = "aurora", version, changes = new { marginTop = "99px" } }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "PATCH", path, new { theme = "starter", version = state.GetProperty("version").GetInt32(), changes = new { marginTop = "99px" } }, users.Admin, cancellationToken: Ct)).StatusCode);

        foreach (var changes in new[]
        {
            new Dictionary<string, string> { ["position"] = "fixed" },
            new Dictionary<string, string> { ["backgroundColor"] = "#fff;position:fixed" },
            new Dictionary<string, string> { ["gradient"] = "url(javascript:bad)" },
            new Dictionary<string, string> { ["marginTop"] = "expression(bad)" },
            new Dictionary<string, string>(),
        })
        {
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PATCH", path, new { theme = "aurora", version = state.GetProperty("version").GetInt32(), changes }, users.Admin, cancellationToken: Ct)).StatusCode);
        }
        Assert.Equal(state.GetRawText(), ApiClient.Json(await ApiClient.GetAsync(site, path, users.Admin, cancellationToken: Ct)).GetRawText());
        var stored = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/settings", users.Admin, cancellationToken: Ct));
        Assert.Equal("dark", stored.GetProperty("variation").GetString());
        Assert.Equal("保留标语", stored.GetProperty("options").GetProperty("heroText").GetString());
        Assert.False(stored.GetProperty("options").GetProperty("showAuthorBox").GetBoolean());
        Assert.Equal("#123456", stored.GetProperty("styles").GetProperty("styles").GetProperty("blocks").GetProperty("core/paragraph").GetProperty("color").GetString());
        Assert.Equal("#abcdef", stored.GetProperty("styles").GetProperty("settings").GetProperty("color").GetProperty("palette")[0].GetProperty("value").GetString());

        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();
        var css = await site.SendAsync($"/_themes/_styles/{runtime.StylesHash}.css", Ct);
        Assert.Equal(StatusCodes.Status200OK, css.StatusCode);
        Assert.Contains(".np-block-separator{", css.Body, StringComparison.Ordinal);
        Assert.Contains("background-color:#c0ffee", css.Body, StringComparison.Ordinal);
        Assert.Contains("margin-top:-2rem", css.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("hr{background-color:#c0ffee", css.Body, StringComparison.Ordinal);
        var canvas = await site.SendAsync("/_np/editor/styles.css", Ct);
        Assert.Equal(StatusCodes.Status200OK, canvas.StatusCode);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-separator{", canvas.Body, StringComparison.Ordinal);
        Assert.Contains("background-color:#c0ffee", canvas.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\n.np-block-separator{", canvas.Body, StringComparison.Ordinal);

        // 同一站点切到另一主题再切回，默认值与已存补丁互不污染。
        Assert.True((await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Theme = "starter" }, Ct)).Succeeded);
        var other = ApiClient.Json(await ApiClient.GetAsync(site, path, users.Admin, cancellationToken: Ct));
        Assert.Equal("starter", other.GetProperty("theme").GetString());
        Assert.DoesNotContain("#c0ffee", other.GetProperty("values").GetRawText(), StringComparison.Ordinal);
        Assert.True((await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Theme = "aurora" }, Ct)).Succeeded);
        Assert.Equal(state.GetRawText(), ApiClient.Json(await ApiClient.GetAsync(site, path, users.Admin, cancellationToken: Ct)).GetRawText());
        var marginRow = new { theme = "aurora", version = state.GetProperty("version").GetInt32(), changes = new { marginTop = "14px", marginBottom = "" } };
        var replaced = ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", path, marginRow, users.Admin, cancellationToken: Ct));
        Assert.Equal("14px", replaced.GetProperty("values").GetProperty("marginTop").GetString());
        Assert.False(replaced.GetProperty("values").TryGetProperty("marginBottom", out _));
        Assert.Equal(replaced.GetRawText(), ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", path, marginRow, users.Admin, cancellationToken: Ct)).GetRawText());

        // 一篇文章同时应用两种文字区块，一次补丁保存；无效的第二项不应落库第一项。
        const string blocksPath = "/api/v1/admin/themes/active/block-styles";
        var textVersion = replaced.GetProperty("version").GetInt32();
        var changesByType = new Dictionary<string, Dictionary<string, string>>
        {
            ["core/paragraph"] = new()
            {
                ["color"] = "#234567",
                ["backgroundColor"] = "#ffcc00",
                ["marginTop"] = "12px",
                ["marginLeft"] = "",
                ["fontSize"] = "21px",
                ["lineHeight"] = "1.6",
                ["fontFamily"] = "var(--np-font-family-body)",
                ["fontStyle"] = "italic",
                ["fontWeight"] = "700",
                ["textAlign"] = "right",
                ["letterSpacing"] = "1.2px",
                ["borderWidth"] = "2px",
                ["borderStyle"] = "dashed",
                ["borderColor"] = "var(--np-color-primary)",
                ["borderRadius"] = "",
                ["borderTopLeftRadius"] = "5px",
                ["textTransform"] = "uppercase",
                ["textDecoration"] = "underline",
                ["paddingTop"] = "",
                ["paddingRight"] = "",
                ["paddingBottom"] = "",
                ["paddingLeft"] = "6px",
            },
            ["core/heading"] = new() { ["fontSize"] = "var(--np-font-size-md)", ["color"] = "url(/unexpected)" },
            ["core/code"] = new() { ["marginTop"] = "12px", ["borderWidth"] = "2px", ["borderStyle"] = "dashed" },
        };
        var textPatch = new { theme = "aurora", version = textVersion, changes = changesByType };
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PATCH", blocksPath, textPatch, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PATCH", blocksPath, textPatch, users.Admin, cancellationToken: Ct)).StatusCode);
        var unmodified = ApiClient.Json(await ApiClient.GetAsync(site, blocksPath, users.Admin, cancellationToken: Ct));
        Assert.Equal(textVersion, unmodified.GetProperty("version").GetInt32());
        Assert.Equal("#123456", unmodified.GetProperty("values").GetProperty("core/paragraph").GetProperty("color").GetString());
        Assert.Equal("13px", unmodified.GetProperty("values").GetProperty("core/paragraph").GetProperty("paddingRight").GetString());
        Assert.Equal("8px", unmodified.GetProperty("values").GetProperty("core/paragraph").GetProperty("paddingBottom").GetString());
        var beforeBorder = unmodified.GetProperty("values").GetProperty("core/paragraph");
        Assert.Equal("1px", beforeBorder.GetProperty("borderWidth").GetString());
        Assert.Equal("3px", beforeBorder.GetProperty("borderLeftWidth").GetString());
        changesByType["core/heading"]["color"] = "#663399";
        changesByType["core/code"]["marginLeft"] = "9px";
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PATCH", blocksPath, textPatch, users.Admin, cancellationToken: Ct)).StatusCode);
        changesByType["core/code"].Remove("marginLeft");
        const string image = """{"url":"/media/example.png","id":15,"source":"file","title":"山景"}""";
        changesByType["core/quote"] = new() { ["backgroundImage"] = """{"url":"javascript:bad"}""", ["backgroundSize"] = "180px" };
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PATCH", blocksPath, textPatch, users.Admin, cancellationToken: Ct)).StatusCode);
        changesByType["core/quote"]["backgroundImage"] = image;
        changesByType["core/quote"]["linkColor"] = "url(/unexpected)";
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PATCH", blocksPath, textPatch, users.Admin, cancellationToken: Ct)).StatusCode);
        changesByType["core/quote"]["linkColor"] = "var(--wp--preset--color--primary)";
        changesByType["core/quote"]["headingColor"] = "#33669940";
        changesByType["core/buttons"] = new() { ["rowGap"] = "var(--np-spacing-30)", ["columnGap"] = "-2px" };
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PATCH", blocksPath, textPatch, users.Admin, cancellationToken: Ct)).StatusCode);
        changesByType["core/buttons"]["columnGap"] = "12px";
        changesByType["core/button"] = new() { ["fontSize"] = "21px", ["color"] = "#123456", ["marginTop"] = "3px" };
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PATCH", blocksPath, textPatch, users.Admin, cancellationToken: Ct)).StatusCode);
        changesByType["core/button"].Remove("marginTop");
        changesByType["core/button"]["width"] = "var:preset|dimension|75";
        var changed = await ApiClient.SendAsync(site, "PATCH", blocksPath, textPatch, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, changed.StatusCode);
        var textState = ApiClient.Json(changed);
        var quote = textState.GetProperty("values").GetProperty("core/quote");
        Assert.Equal(image, quote.GetProperty("backgroundImage").GetString());
        Assert.Equal("180px", quote.GetProperty("backgroundSize").GetString());
        Assert.Equal("var(--np-color-primary)", quote.GetProperty("linkColor").GetString());
        Assert.Equal("#33669940", quote.GetProperty("headingColor").GetString());
        Assert.Equal(textState.GetRawText(), ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", blocksPath, textPatch, users.Admin, cancellationToken: Ct)).GetRawText());
        Assert.Equal("1.6", textState.GetProperty("values").GetProperty("core/paragraph").GetProperty("lineHeight").GetString());
        Assert.Equal("#663399", textState.GetProperty("values").GetProperty("core/heading").GetProperty("color").GetString());
        var para = textState.GetProperty("values").GetProperty("core/paragraph");
        Assert.Equal("6px", para.GetProperty("paddingLeft").GetString());
        Assert.False(para.TryGetProperty("paddingRight", out _));
        Assert.Equal("italic", para.GetProperty("fontStyle").GetString());
        Assert.Equal("2px", para.GetProperty("borderWidth").GetString());
        Assert.Equal("dotted", para.GetProperty("borderLeftStyle").GetString());
        Assert.Equal("5px", para.GetProperty("borderTopLeftRadius").GetString());
        Assert.False(para.TryGetProperty("borderRadius", out _));
        Assert.Equal(replaced.GetProperty("values").GetRawText(), textState.GetProperty("values").GetProperty("core/separator").GetRawText());
        var rendered = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new
        {
            tree = new
            {
                blocks = new object[] {
            new { type = "core/paragraph", attrs = new { text = "文字" } }, new { type = "core/heading", attrs = new { text = "标题" } },
            new { type = "core/code", attrs = new { text = "<strong>", language = "html" } },
            new { type = "core/html", attrs = new { html = "<p>原生正文</p><h2>原生标题</h2><pre>原生代码</pre>" } },
        }
            }
        }, users.Admin, cancellationToken: Ct);
        var html = ApiClient.Json(rendered).GetProperty("html").GetString()!;
        Assert.Contains("<p class=\"np-block-paragraph\">文字", html, StringComparison.Ordinal);
        Assert.Contains("<h2 class=\"np-block-heading\">标题", html, StringComparison.Ordinal);
        Assert.Contains("<p>原生正文</p><h2>原生标题</h2>", html, StringComparison.Ordinal);
        Assert.Contains("<pre class=\"np-block-code\"><code class=\"language-html\">&lt;strong&gt;</code></pre>", html, StringComparison.Ordinal);
        Assert.Contains("<pre>原生代码</pre>", html, StringComparison.Ordinal);
        var textCanvas = await site.SendAsync("/_np/editor/styles.css", Ct);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-buttons{row-gap:var(--np-spacing-30);column-gap:12px}", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-button{", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-button-box{--np-button-width:calc(75% - ", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains("background-image:url(\"/media/example.png\");background-size:180px auto", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-paragraph{", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-heading{", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-code{", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains("padding-left:6px", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains("font-family:var(--np-font-family-body)", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains("letter-spacing:1.2px", textCanvas.Body, StringComparison.Ordinal);
        const string links = ".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-quote a:where(:not(.np-button,.wp-element-button,.wp-block-button__link))";
        Assert.Contains(links + "{color:var(--np-color-primary)}", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains(links + ":hover{color:#aabbcc80}", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-quote h6{color:#33669940}", textCanvas.Body, StringComparison.Ordinal);
        Assert.Contains(".npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-block-quote h2{background-color:#f00}", textCanvas.Body, StringComparison.Ordinal);
        var reset = new { theme = "aurora", version = textState.GetProperty("version").GetInt32(), changes = new Dictionary<string, object> { ["core/quote"] = new { linkColor = "" } } };
        var resetState = ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", blocksPath, reset, users.Admin, cancellationToken: Ct));
        Assert.Equal(resetState.GetRawText(), ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", blocksPath, reset, users.Admin, cancellationToken: Ct)).GetRawText());
        Assert.False(resetState.GetProperty("values").GetProperty("core/quote").TryGetProperty("linkColor", out _));
        var resetCanvas = await site.SendAsync("/_np/editor/styles.css", Ct);
        Assert.Contains(links + ":hover{color:#aabbcc80}", resetCanvas.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(links + "{color:var(--np-color-primary)}", resetCanvas.Body, StringComparison.Ordinal);
    }

    /// <summary>在同一站点编辑区块样式草稿、保存历史并恢复旧样式，同时保留最新的主题选项。</summary>
    [Fact]
    public async Task 主题样式历史记录草稿和区块更新并保留当前选项()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
        var history = scope.ServiceProvider.GetRequiredService<IThemeStyleHistory>();
        var drafts = scope.ServiceProvider.GetRequiredService<IBlockGlobalStyleDrafts>();
        var blocks = scope.ServiceProvider.GetRequiredService<IBlockGlobalStyles>();
        const string theme = "aurora";
        const string customCss = ".sample{color:purple}";

        var empty = await history.ListAsync(theme, Ct);
        Assert.Equal(-1, empty.Version);
        Assert.Equal(ThemeSettings.Empty, empty.Settings);
        Assert.Empty(empty.Revisions);

        var original = new ThemeSettings
        {
            Variation = "dark",
            Options = Element("""{"heroText":"初始标语"}"""),
            Styles = Element("""{"styles":{"css":".sample{color:purple}","blocks":{"core/code":{"fontSize":"23px"},"core/paragraph":{"color":"#123456"}}}}"""),
        };
        Assert.False((await store.SaveAsync(theme, original, Ct)).Vetoed);
        var first = await history.ListAsync(theme, Ct);
        Assert.Collection(first.Revisions,
            revision =>
            {
                Assert.Equal(first.Version, revision.Version);
                Assert.Equal("dark", revision.Variation);
                Assert.True(JsonElement.DeepEquals(original.Styles!.Value, revision.Styles!.Value));
            },
            baseline =>
            {
                Assert.Equal(-1, baseline.Version);
                Assert.Null(baseline.Variation);
                Assert.Null(baseline.Styles);
            });

        var draft = drafts.Apply(first.Settings with { Variation = null }, new Dictionary<string, Dictionary<string, string>>
        {
            ["core/code"] = new() { ["fontSize"] = "", ["fontWeight"] = "700" },
        });
        Assert.NotNull(draft);
        Assert.Null(StyleMerge.Get(draft.Styles, "styles.blocks.core/code.fontSize"));
        Assert.Equal("700", StyleMerge.Get(draft.Styles, "styles.blocks.core/code.fontWeight")?.GetString());
        Assert.Equal("#123456", StyleMerge.Get(draft.Styles, "styles.blocks.core/paragraph.color")?.GetString());
        Assert.Equal(customCss, StyleMerge.Get(draft.Styles, "styles.css")?.GetString());
        Assert.Null(drafts.Apply(draft, new Dictionary<string, Dictionary<string, string>>
        {
            ["core/code"] = new() { ["fontWeight"] = "400" },
            ["core/paragraph"] = new() { ["color"] = "url(/unexpected)" },
        }));
        var beforeSave = await blocks.GetAsync(Ct);
        Assert.Equal(first.Version, beforeSave.Version);
        Assert.Equal("23px", beforeSave.Values["core/code"]["fontSize"]);
        Assert.Equal("dark", (await store.GetAsync(theme, Ct)).Variation);

        var saved = await history.SaveAsync(theme, draft, first.Version, Ct);
        Assert.NotNull(saved);
        Assert.False(saved.Vetoed);
        var afterDraft = await history.ListAsync(theme, Ct);
        Assert.True(afterDraft.Version > first.Version);
        Assert.Equal([afterDraft.Version, first.Version, -1], afterDraft.Revisions.Select(static revision => revision.Version));
        Assert.Null(afterDraft.Revisions[0].Variation);
        Assert.True(JsonElement.DeepEquals(draft.Styles!.Value, afterDraft.Revisions[0].Styles!.Value));
        Assert.Equal("初始标语", afterDraft.Settings.Options!.Value.GetProperty("heroText").GetString());
        var inherited = await blocks.GetAsync(Ct);
        Assert.Equal("sm", inherited.Inherited["core/code"]["fontSize"]);
        Assert.Equal(inherited.Inherited["core/code"]["fontSize"], inherited.Values["core/code"]["fontSize"]);

        var applied = await blocks.ApplyAsync(theme, afterDraft.Version, new Dictionary<string, Dictionary<string, string>>
        {
            ["core/paragraph"] = new() { ["color"] = "#654321" },
        }, Ct);
        Assert.NotNull(applied);
        var afterBlock = await history.ListAsync(theme, Ct);
        Assert.Equal(applied.Version, afterBlock.Version);
        Assert.True(afterBlock.Version > afterDraft.Version);
        Assert.Equal([afterBlock.Version, afterDraft.Version, first.Version, -1], afterBlock.Revisions.Select(static revision => revision.Version));
        Assert.Equal("#654321", StyleMerge.Get(afterBlock.Revisions[0].Styles, "styles.blocks.core/paragraph.color")?.GetString());
        Assert.Equal(customCss, StyleMerge.Get(afterBlock.Revisions[0].Styles, "styles.css")?.GetString());
        Assert.Null(await history.SaveAsync(theme, draft, afterDraft.Version, Ct));
        Assert.Equal(afterBlock.Version, (await history.ListAsync(theme, Ct)).Version);

        var optionsOnly = afterBlock.Settings with { Options = Element("""{"heroText":"最新标语"}""") };
        Assert.False((await store.SaveAsync(theme, optionsOnly, Ct)).Vetoed);
        var current = await history.ListAsync(theme, Ct);
        Assert.True(current.Version > afterBlock.Version);
        Assert.Equal(afterBlock.Revisions.Select(static revision => revision.Version), current.Revisions.Select(static revision => revision.Version));

        var old = current.Revisions.Single(revision => revision.Version == first.Version);
        var restoredDraft = current.Settings with { Variation = old.Variation, Styles = old.Styles };
        var restored = await history.SaveAsync(theme, restoredDraft, current.Version, Ct);
        Assert.NotNull(restored);
        Assert.False(restored.Vetoed);
        var final = await history.ListAsync(theme, Ct);
        Assert.True(final.Version > current.Version);
        Assert.Equal([final.Version, afterBlock.Version, afterDraft.Version, first.Version, -1], final.Revisions.Select(static revision => revision.Version));
        Assert.Equal("dark", final.Revisions[0].Variation);
        Assert.Equal(final.Revisions[0].Variation, final.Settings.Variation);
        Assert.True(JsonElement.DeepEquals(original.Styles!.Value, final.Revisions[0].Styles!.Value));
        Assert.True(JsonElement.DeepEquals(original.Styles!.Value, final.Settings.Styles!.Value));
        Assert.Equal("最新标语", final.Settings.Options!.Value.GetProperty("heroText").GetString());
    }

    /// <summary>在同一站点验证区块默认、变体和交互状态样式的草稿、保存与局部复位。</summary>
    [Fact]
    public async Task 区块变体与交互状态样式独立保存和复位()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
        var drafts = scope.ServiceProvider.GetRequiredService<IBlockGlobalStyleDrafts>();
        var blocks = scope.ServiceProvider.GetRequiredService<IBlockGlobalStyles>();
        const string theme = "aurora";
        const string button = "core/button";
        const string buttonPath = "styles.blocks." + button;
        const string outlineColor = "variant.outline.color";
        const string hoverColor = "state.hover.color";
        const string outlineFocusBackground = "variant.outline.state.focus-visible.backgroundColor";

        Assert.Contains("minHeight", drafts.Properties["core/pullquote"]);
        Assert.Contains("color", drafts.Properties["core/table"]);
        Assert.Contains("blockGap", drafts.Properties["core/cover"]);
        Assert.Contains("fontSize", drafts.Properties["core/accordion-heading"]);
        Assert.Contains("marginTop", drafts.Properties["core/embed"]);
        Assert.DoesNotContain("backgroundColor", drafts.Properties["core/embed"]);
        Assert.Contains("fontFamily", drafts.Properties["core/comment-author-name"]);
        var changes = new Dictionary<string, Dictionary<string, string>>
        {
            [button] = new() { [outlineColor] = "#123456", [hoverColor] = "#345678", [outlineFocusBackground] = "#abcdef" },
            ["core/latest-posts"] = new() { ["linkColor"] = "#5239a4", ["marginTop"] = "16px" },
            ["core/accordion-heading"] = new() { ["fontSize"] = "28px" },
        };
        Assert.All(changes[button].Keys, key => Assert.Contains(key, drafts.Properties[button]));

        var original = new ThemeSettings { Styles = Element("""{"styles":{"blocks":{"core/button":{"color":"#234567"}}}}""") };
        Assert.False((await store.SaveAsync(theme, original, Ct)).Vetoed);
        var before = await blocks.GetAsync(Ct);
        foreach (var key in new[] { "variant.unregistered.color", "state.visited.color", "variant.outline.state.visited.color" })
        {
            var invalid = new Dictionary<string, Dictionary<string, string>> { [button] = new(changes[button]) { [key] = "#789abc" } };
            Assert.Null(drafts.Apply(original, invalid));
            _ = await Assert.ThrowsAsync<ArgumentException>(() => blocks.ApplyAsync(theme, before.Version, invalid, Ct));
        }

        var draft = drafts.Apply(original, changes);
        Assert.NotNull(draft);
        var expected = Element("""
            {"color":"#234567","variations":{"outline":{"color":"#123456","states":{"focus-visible":{"backgroundColor":"#abcdef"}}}},"states":{"hover":{"color":"#345678"}}}
            """);
        Assert.True(JsonElement.DeepEquals(expected, StyleMerge.Get(draft.Styles, buttonPath)!.Value));
        Assert.True(JsonElement.DeepEquals(original.Styles!.Value, (await store.GetAsync(theme, Ct)).Styles!.Value));
        Assert.Equal(before.Version, (await blocks.GetAsync(Ct)).Version);

        var saved = await blocks.ApplyAsync(theme, before.Version, changes, Ct);
        Assert.NotNull(saved);
        Assert.True(saved.Version > before.Version);
        Assert.Equal("#234567", saved.Values[button]["color"]);
        Assert.Equal("#5239a4", saved.Values["core/latest-posts"]["linkColor"]);
        Assert.Equal("28px", saved.Values["core/accordion-heading"]["fontSize"]);
        foreach (var (key, value) in changes[button])
            Assert.Equal(value, saved.Values[button][key]);
        Assert.True(JsonElement.DeepEquals(expected, StyleMerge.Get((await store.GetAsync(theme, Ct)).Styles, buttonPath)!.Value));

        const string defaultRule = ".np-block-button{color:#234567}";
        const string outlineRule = ".np-block-button:where(.is-style-outline){color:#123456}";
        const string hoverRule = ".np-block-button:where(:hover),:where([data-np-style-book-state=\"hover\"]) .np-block-button{color:#345678}";
        const string outlineFocusRule = ".np-block-button:where(.is-style-outline):where(:focus-visible),:where([data-np-style-book-state=\"focus-visible\"]) .np-block-button:where(.is-style-outline){background-color:#abcdef}";
        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();
        var css = await site.SendAsync($"/_themes/_styles/{runtime.StylesHash}.css", Ct);
        Assert.Equal(StatusCodes.Status200OK, css.StatusCode);
        Assert.All(new[] { defaultRule, outlineRule, hoverRule, outlineFocusRule }, rule => Assert.Contains(rule, css.Body, StringComparison.Ordinal));
        Assert.Contains(".wp-block-accordion-heading,.np-accordion-heading){font-size:28px}", css.Body, StringComparison.Ordinal);
        Assert.Contains(".wp-block-latest-posts,.np-latest-posts)) a:where(:not(.np-button,.wp-element-button,.wp-block-button__link)){color:#5239a4}", css.Body, StringComparison.Ordinal);

        var reset = new Dictionary<string, Dictionary<string, string>> { [button] = new() { [outlineColor] = "", [hoverColor] = "" } };
        var resetDraft = drafts.Apply(draft, reset);
        Assert.NotNull(resetDraft);
        var resetState = await blocks.ApplyAsync(theme, saved.Version, reset, Ct);
        Assert.NotNull(resetState);
        Assert.Equal("#234567", resetState.Values[button]["color"]);
        Assert.Equal("#abcdef", resetState.Values[button][outlineFocusBackground]);
        Assert.DoesNotContain(outlineColor, resetState.Values[button].Keys);
        Assert.DoesNotContain(hoverColor, resetState.Values[button].Keys);
        var resetExpected = Element("""{"color":"#234567","variations":{"outline":{"states":{"focus-visible":{"backgroundColor":"#abcdef"}}}}}""");
        Assert.True(JsonElement.DeepEquals(resetExpected, StyleMerge.Get(resetDraft.Styles, buttonPath)!.Value));
        Assert.True(JsonElement.DeepEquals(resetExpected, StyleMerge.Get((await store.GetAsync(theme, Ct)).Styles, buttonPath)!.Value));
        var resetCss = await site.SendAsync($"/_themes/_styles/{runtime.StylesHash}.css", Ct);
        Assert.Equal(StatusCodes.Status200OK, resetCss.StatusCode);
        Assert.Contains(defaultRule, resetCss.Body, StringComparison.Ordinal);
        Assert.Contains(outlineFocusRule, resetCss.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("#123456", resetCss.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("#345678", resetCss.Body, StringComparison.Ordinal);
    }

    /// <summary>同一份草稿的元素、CSS、背景、排版和图片设置一起保存，局部作者值与变体继续优先。</summary>
    [Fact]
    public async Task 全局高级样式保留作用域及图片覆盖()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
        var styles = scope.ServiceProvider.GetRequiredService<IBlockGlobalStyles>();
        var drafts = scope.ServiceProvider.GetRequiredService<IBlockGlobalStyleDrafts>();
        var settings = new ThemeSettings
        {
            Styles = Element("""
                {"settings":{"color":{"duotone":[{"slug":"audit","name":"Audit","colors":["#102030","#ffe0a0"]}]}},
                 "styles":{"css":".site-note{color:purple}"}}
                """),
        };
        Assert.False((await store.SaveAsync("aurora", settings, Ct)).Vetoed);
        var before = await styles.GetAsync(Ct);
        var changes = new Dictionary<string, Dictionary<string, string>>
        {
            ["core/group"] = new()
            {
                ["css"] = "outline:5px solid red; & > p { text-decoration:underline; content:\"/* literal */\"; }",
                ["minWidth"] = "12rem",
                ["h2Color"] = "#123456",
                ["linkHoverColor"] = "#654321",
                ["buttonBackgroundColor"] = "#ffaabb",
                ["backgroundImage"] = """{"id":42,"url":"/media/audit.png","source":"file","title":"Audit"}""",
                ["backgroundSize"] = "cover",
            },
            ["core/image"] = new()
            {
                ["duotone"] = "audit",
                ["lightboxEnabled"] = "true",
                ["variant.rounded.duotone"] = "unset",
                ["variant.rounded.lightboxEnabled"] = "false",
                ["shadow"] = "2px 3px 4px #000",
            },
            ["core/paragraph"] = new() { ["textIndent"] = "24px", ["textColumns"] = "2", ["writingMode"] = "vertical-rl" },
            ["core/cover"] = new() { ["aspectRatio"] = "16/9" },
            ["core/columns"] = new() { ["shadow"] = "1px 1px 6px #123456" },
        };
        var draft = drafts.Apply(settings, changes);
        Assert.NotNull(draft);
        Assert.Equal(before.Version, (await styles.GetAsync(Ct)).Version);
        Assert.Equal("var:preset|duotone|audit", StyleMerge.Get(draft.Styles, "styles.blocks.core/image.filter.duotone")?.GetString());
        Assert.Equal(JsonValueKind.True, StyleMerge.Get(draft.Styles, "settings.blocks.core/image.lightbox.enabled")?.ValueKind);
        Assert.Equal(JsonValueKind.False, StyleMerge.Get(draft.Styles, "settings.blocks.core/image.variations.rounded.lightbox.enabled")?.ValueKind);
        Assert.Null(drafts.Apply(draft, new Dictionary<string, Dictionary<string, string>>
        {
            ["core/group"] = new() { ["css"] = "}body{display:none" },
        }));
        Assert.Null(drafts.Apply(draft, new Dictionary<string, Dictionary<string, string>>
        {
            ["core/group"] = new() { ["css"] = "color:red</style>" },
        }));

        var saved = await styles.ApplyAsync("aurora", before.Version, changes, Ct);
        Assert.NotNull(saved);
        Assert.Equal("audit", saved.Values["core/image"]["duotone"]);
        Assert.Equal("unset", saved.Values["core/image"]["variant.rounded.duotone"]);
        Assert.Equal("false", saved.Values["core/image"]["variant.rounded.lightboxEnabled"]);
        Assert.Equal(saved.Version, (await styles.ApplyAsync("aurora", before.Version, changes, Ct))?.Version);

        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();
        var css = (await site.SendAsync($"/_themes/_styles/{runtime.StylesHash}.css", Ct)).Body;
        Assert.Contains("@scope (.np-group){:scope{outline:5px solid red; & > p", css, StringComparison.Ordinal);
        Assert.Contains(".np-block-paragraph + .np-block-paragraph{text-indent:24px}", css, StringComparison.Ordinal);
        Assert.Contains(":where(.np-group) h2{color:#123456}", css, StringComparison.Ordinal);
        Assert.Contains(".np-image img{box-shadow:", css, StringComparison.Ordinal);
        Assert.Contains("background-image:url(\"/media/audit.png\");background-size:cover", css, StringComparison.Ordinal);
        Assert.Contains("aspect-ratio:16/9;min-height:0", css, StringComparison.Ordinal);
        Assert.Contains(".site-note{color:purple}", css, StringComparison.Ordinal);
        var canvas = (await site.SendAsync("/_np/editor/styles.css", Ct)).Body;
        Assert.Contains("@scope (.npe-canvas:where(:not([data-np-theme-styles=\"false\"])) .np-group)", canvas, StringComparison.Ordinal);
        Assert.Contains("content:\"/* literal */\"", canvas, StringComparison.Ordinal);

        await using var renderScope = site.CreateScope();
        var renderer = renderScope.ServiceProvider.GetRequiredService<IBlockRenderer>();
        var images = BlockTree.Parse("""
            {"v":1,"blocks":[
                {"id":"default","type":"core/image","attrs":{"src":"/media/audit.png"}},
                {"id":"variant","type":"core/image","attrs":{"src":"/media/audit.png","style":"rounded"}},
                {"id":"local","type":"core/image","attrs":{"src":"/media/audit.png","duotonePreset":"unset","lightbox":{"enabled":false}}},
                {"id":"override","type":"core/image","attrs":{"src":"/media/audit.png","style":"rounded","duotone":["#000","#fff"],"lightbox":{"enabled":true}}}
            ]}
            """);
        var html = (await renderer.RenderAsync(images, cancellationToken: Ct)).Value;
        Assert.Equal(2, html.Split("filter:url(#np-duotone-", StringSplitOptions.None).Length - 1);
        Assert.Equal(2, html.Split("class=\"np-image__enlarge", StringSplitOptions.None).Length - 1);

        var reset = new Dictionary<string, Dictionary<string, string>>
        {
            ["core/image"] = new() { ["variant.rounded.duotone"] = "", ["variant.rounded.lightboxEnabled"] = "" },
            ["core/group"] = new() { ["css"] = "", ["h2Color"] = "" },
        };
        var resetState = await styles.ApplyAsync("aurora", saved.Version, reset, Ct);
        Assert.NotNull(resetState);
        Assert.DoesNotContain("variant.rounded.duotone", resetState.Values["core/image"].Keys);
        Assert.DoesNotContain("variant.rounded.lightboxEnabled", resetState.Values["core/image"].Keys);
        Assert.Equal("audit", resetState.Values["core/image"]["duotone"]);
        Assert.Equal("#654321", resetState.Values["core/group"]["linkHoverColor"]);
    }

    private static JsonElement Element(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>把某条数组里的 <c>slug=value</c> 串起来，用来看合并后的顺序。</summary>
    private static string Slugs(JsonElement? element, string path) =>
        StyleMerge.Get(element, path) is { ValueKind: JsonValueKind.Array } array
            ? string.Join(',', array.EnumerateArray().Select(static item => item.GetProperty("slug").GetString() + "=" + item.GetProperty("value").GetString()))
            : "";

    private static async Task SeedAsync(TestSite site)
    {
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("样式站", "https://example.test/", "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        _ = await contents.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published, Body = BlockTree.FromText("你好，世界") }, Ct);
    }
}
