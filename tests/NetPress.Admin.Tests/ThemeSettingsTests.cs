using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Themes;

namespace NetPress.Admin.Tests;

/// <summary>
/// 主题设置页（35 P17、P17b）：清单声明的选项按 group 折叠、走内容字段同一套编辑器；风格变体（含父主题的）、
/// 全局样式（设计令牌 + 自定义 CSS）、区域（纯文本填入 / 清空）与「重置为默认」各走一张命名表单。
/// </summary>
public sealed partial class ThemeSettingsTests
{
    private const string Path = "/admin/themes/np-demo/settings";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 选项按分组渲染并显示清单里的缺省值()
    {
        using var themes = new DemoThemes();
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: themes.Directory, theme: DemoThemes.Child);
        var page = await site.GetAsync(Path + "?tab=options", site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("演示 设置", page.Body, StringComparison.Ordinal);
        Assert.Contains("当前主题", page.Body, StringComparison.Ordinal);
        Assert.Contains("父主题 基础", page.Body, StringComparison.Ordinal);

        // 分组：清单里的 group 各一个折叠面板，没写 group 的归到「常规」
        Assert.Contains(">首页<", page.Body, StringComparison.Ordinal);
        Assert.Contains(">布局<", page.Body, StringComparison.Ordinal);
        Assert.Contains(">父主题<", page.Body, StringComparison.Ordinal);
        Assert.Contains(">常规<", page.Body, StringComparison.Ordinal);

        // 十种类型里能落到控件的都在：文本 / 数字 / 下拉 / 开关 / 颜色 / HTML / 媒体 / 内容 / 菜单 / 列表
        Assert.Contains("name=\"field.heroText\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.postCount\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.listStyle\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.showAuthor\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.accentColor\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.footerHtml\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.heroImage\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.sticky\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.footerMenu\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.adSlots\"", page.Body, StringComparison.Ordinal);

        // 缺省值：文本与数字直接填进控件，布尔勾上，列表是 JSON 文本
        Assert.Contains("value=\"欢迎\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"10\"", page.Body, StringComparison.Ordinal);
        Assert.Matches("name=\"field.showAuthor\"[^>]*checked", page.Body);
        Assert.Contains("&quot;position&quot;", page.Body, StringComparison.Ordinal);
        Assert.Contains("&quot;sidebar&quot;", page.Body, StringComparison.Ordinal);
        // 还没存过：没有「已自定义」
        Assert.DoesNotContain("已自定义", page.Body, StringComparison.Ordinal);

        // 菜单里的「主题设置」指向 current：当前启用的那个主题
        var current = await site.GetAsync("/admin/themes/current/settings", site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, current.StatusCode);
        Assert.Contains("演示 设置", current.Body, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/themes/nope/settings", site.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(Path, site.Author, cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 保存选项后存进主题设置并标出已自定义()
    {
        using var themes = new DemoThemes();
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: themes.Directory, theme: DemoThemes.Child);
        var saved = await PostAsync(
            site,
            Path + "?tab=options",
            "options",
            ("field.heroText", "把走过的山写下来"),
            ("field.postCount", "12"),
            ("field.listStyle", "list"),
            ("field.showAuthor", "true"),
            ("field.baseFlag", "true"),
            ("field.accentColor", "#123456"),
            ("field.footerHtml", "<p>转载请注明出处</p>"),
            ("field.adSlots", "[{\"position\":\"header\"}]"));
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        Assert.Equal("选项已保存。", Flash(saved).Text);

        await using (var scope = site.Site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().GetAsync(DemoThemes.Child, Ct);
            var options = stored.Options!.Value;
            Assert.Equal("把走过的山写下来", options.GetProperty("heroText").GetString());
            Assert.Equal(12, options.GetProperty("postCount").GetInt32());
            Assert.Equal("list", options.GetProperty("listStyle").GetString());
            Assert.Equal("#123456", options.GetProperty("accentColor").GetString());
            Assert.Contains("转载请注明出处", options.GetProperty("footerHtml").GetString()!, StringComparison.Ordinal);
            Assert.Equal("header", options.GetProperty("adSlots")[0].GetProperty("position").GetString());
            // 和清单默认值一样的不存：「已自定义」才有意义
            Assert.False(options.TryGetProperty("showAuthor", out _));
            Assert.False(options.TryGetProperty("baseFlag", out _));
        }

        var again = await site.GetAsync(Path + "?tab=options", site.Admin, cancellationToken: Ct);
        Assert.Contains("已自定义", again.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"把走过的山写下来\"", again.Body, StringComparison.Ordinal);
        Assert.Contains("默认 欢迎", again.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 选项填错时回到页面并逐字段报错()
    {
        using var themes = new DemoThemes();
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: themes.Directory, theme: DemoThemes.Child);
        var rejected = await PostAsync(
            site,
            Path + "?tab=options",
            "options",
            ("field.heroText", "留着的标语"),
            ("field.postCount", "abc"),
            ("field.adSlots", "不是 JSON"));
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("「首页文章数」要填数字。", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("「广告位」不是合法的 JSON", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"留着的标语\"", rejected.Body, StringComparison.Ordinal);

        await using var scope = site.Site.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().GetAsync(DemoThemes.Child, Ct);
        Assert.True(stored.Options is null || stored.Options.Value.ValueKind != JsonValueKind.Object || !stored.Options.Value.TryGetProperty("heroText", out _));
    }

    [Fact]
    public async Task 风格变体含父主题的且能选中()
    {
        using var themes = new DemoThemes();
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: themes.Directory, theme: DemoThemes.Child);
        var page = await site.GetAsync(Path + "?tab=variation", site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("不用变体", page.Body, StringComparison.Ordinal);
        Assert.Contains("暖纸", page.Body, StringComparison.Ordinal);   // 父主题的变体
        Assert.Contains("夜读", page.Body, StringComparison.Ordinal);

        var saved = await PostAsync(site, Path + "?tab=variation", "variation", ("variation", "night"));
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        Assert.Equal("风格变体已保存。", Flash(saved).Text);

        await using (var scope = site.Site.CreateScope())
        {
            Assert.Equal("night", (await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().GetAsync(DemoThemes.Child, Ct)).Variation);
        }

        var again = await site.GetAsync(Path + "?tab=variation", site.Admin, cancellationToken: Ct);
        Assert.Matches("value=\"night\"[^>]*checked", again.Body);

        // 不存在的变体：存储拒绝，页面带错
        var bad = await PostAsync(site, Path + "?tab=variation", "variation", ("variation", "nope"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("风格变体 nope 不存在", bad.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 全局样式保存设计令牌与自定义CSS()
    {
        using var themes = new DemoThemes();
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: themes.Directory, theme: DemoThemes.Child);
        var page = await site.GetAsync(Path + "?tab=styles", site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("name=\"token.color.primary\"", page.Body, StringComparison.Ordinal);   // 父主题声明的
        Assert.Contains("name=\"token.color.accent\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"token.fontFamily.body\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"token.fontSize.md\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"token.layout.contentSize\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"css\"", page.Body, StringComparison.Ordinal);

        var saved = await PostAsync(
            site,
            Path + "?tab=styles",
            "styles",
            ("token.color.primary", "#2f5fd0"),      // 和主题声明的一样：不算覆盖
            ("token.color.accent", "#ff0000"),
            ("token.layout.contentSize", "800px"),
            ("css", ".site-header { border-bottom: 1px solid red } <script>"));
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        Assert.Equal("全局样式已保存。", Flash(saved).Text);

        await using (var scope = site.Site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().GetAsync(DemoThemes.Child, Ct);
            var styles = stored.Styles!.Value;
            var palette = styles.GetProperty("settings").GetProperty("color").GetProperty("palette");
            Assert.Equal(1, palette.GetArrayLength());
            Assert.Equal("accent", palette[0].GetProperty("slug").GetString());
            Assert.Equal("#ff0000", palette[0].GetProperty("value").GetString());
            Assert.Equal("800px", styles.GetProperty("settings").GetProperty("layout").GetProperty("contentSize").GetString());
            var css = styles.GetProperty("styles").GetProperty("css").GetString()!;
            Assert.Contains("border-bottom", css, StringComparison.Ordinal);
            Assert.DoesNotContain("<", css, StringComparison.Ordinal);
        }

        var again = await site.GetAsync(Path + "?tab=styles", site.Admin, cancellationToken: Ct);
        Assert.Contains("value=\"800px\"", again.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 区域能纯文本填入也能清空()
    {
        using var themes = new DemoThemes();
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: themes.Directory, theme: DemoThemes.Child);
        var page = await site.GetAsync(Path + "?tab=regions", site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("侧栏", page.Body, StringComparison.Ordinal);
        Assert.Contains("页脚区块", page.Body, StringComparison.Ordinal);   // 父主题声明的
        Assert.Contains("没有内容", page.Body, StringComparison.Ordinal);

        var filled = await PostAsync(site, Path + "?tab=regions", "region", ("op", "save:sidebar"), ("text.sidebar", "关于我\n山海笔记记录我们走过的山。"));
        Assert.Equal(StatusCodes.Status302Found, filled.StatusCode);
        Assert.Equal("已填入区域。", Flash(filled).Text);

        var after = await site.GetAsync(Path + "?tab=regions", site.Admin, cancellationToken: Ct);
        Assert.Contains("2 个区块", after.Body, StringComparison.Ordinal);
        Assert.Contains("段落 × 2", after.Body, StringComparison.Ordinal);
        Assert.Contains("关于我", after.Body, StringComparison.Ordinal);

        var cleared = await PostAsync(site, Path + "?tab=regions", "region", ("op", "clear:sidebar"));
        Assert.Equal(StatusCodes.Status302Found, cleared.StatusCode);
        Assert.Equal("区域已清空。", Flash(cleared).Text);

        await using var scope = site.Site.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IRegionStore>().GetAsync(DemoThemes.Child, "sidebar", Ct));

        // 没声明的区域不收
        var bad = await PostAsync(site, Path + "?tab=regions", "region", ("op", "save:nope"), ("text.nope", "x"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("主题没有声明区域 nope。", bad.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 重置清空这个主题存的设置()
    {
        using var themes = new DemoThemes();
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: themes.Directory, theme: DemoThemes.Child);
        Assert.Equal(StatusCodes.Status302Found, (await PostAsync(site, Path + "?tab=options", "options", ("field.heroText", "先存一个"))).StatusCode);
        Assert.Equal(StatusCodes.Status302Found, (await PostAsync(site, Path + "?tab=variation", "variation", ("variation", "night"))).StatusCode);

        // ?reset=1 弹危险确认；没勾「我知道这不可恢复」不动手
        var dialog = await site.GetAsync(Path + "?tab=options&reset=1", site.Admin, cancellationToken: Ct);
        Assert.Contains("我知道这不可恢复", dialog.Body, StringComparison.Ordinal);
        var refused = await PostAsync(site, Path + "?tab=options&reset=1", "reset");
        Assert.Equal(StatusCodes.Status200OK, refused.StatusCode);
        Assert.Contains("要先勾上", refused.Body, StringComparison.Ordinal);

        var reset = await PostAsync(site, Path + "?tab=options&reset=1", "reset", ("confirm", "1"));
        Assert.Equal(StatusCodes.Status302Found, reset.StatusCode);
        Assert.Equal("已重置为默认。", Flash(reset).Text);

        await using (var scope = site.Site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>().GetAsync(DemoThemes.Child, Ct);
            Assert.Null(stored.Variation);
            Assert.Null(stored.Styles);
            Assert.False(stored.Options is { ValueKind: JsonValueKind.Object } options && options.TryGetProperty("heroText", out _));
        }

        var again = await site.GetAsync(Path + "?tab=options", site.Admin, cancellationToken: Ct);
        Assert.DoesNotContain("已自定义", again.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"欢迎\"", again.Body, StringComparison.Ordinal);
    }

    private static async Task<Testing.TestResponse> PostAsync(AdminSite site, string path, string handler, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(path, site.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEqual("", token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var body = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token), new("_handler", handler) };
        body.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return await site.FormAsync(path, body, site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, cancellationToken: Ct);
    }

    private static (string Tone, string Text) Flash(Testing.TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    [Fact]
    public async Task 侧栏里的每个链接都打得开()
    {
        // 「外观」下的主题设置 / 模板 / 区域都指向 current，要有启用的主题才打得开，所以放在这里测
        using var themes = new DemoThemes();
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: themes.Directory, theme: DemoThemes.Child);
        var dashboard = await site.GetAsync("/admin", site.Admin, cancellationToken: Ct);
        var links = NavLinkPattern().Matches(dashboard.Body).Select(static m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToList();
        Assert.Contains("/admin/themes/current/settings?tab=regions", links);
        Assert.Contains("/admin/plugins?filter=updates", links);

        // 仪表盘的「检查插件更新」是提交到插件动作端点的表单，检查完回到「有更新」
        Assert.Contains("form=\"np-dash-check-updates\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/admin/plugins?filter=updates\"", dashboard.Body, StringComparison.Ordinal);
        foreach (var link in links)
        {
            var response = await site.GetAsync(link, site.Admin, cancellationToken: Ct);
            Assert.True(response.StatusCode == StatusCodes.Status200OK, $"{link} → {response.StatusCode}");
        }

        // 主题设置页的标签页沿用地址里的 current：切标签页后侧栏还停在「主题设置」
        var settings = await site.GetAsync("/admin/themes/current/settings", site.Admin, cancellationToken: Ct);
        Assert.Contains("href=\"/admin/themes/current/settings?tab=styles\"", settings.Body, StringComparison.Ordinal);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    // 左侧菜单（NpSidebar）：一级项是 a.np-menu__link，子菜单项是 data-np-nav 的 li 里的 a
    [GeneratedRegex("(?:class=\"np-menu__link\"|data-np-nav=\"[^\"]+\">\\s*<a) href=\"([^\"]+)\"")]
    private static partial Regex NavLinkPattern();

    /// <summary>临时主题目录：一个父主题（令牌、区域、变体、一个选项）与一个子主题（十种类型的选项、区域、变体）。</summary>
    private sealed class DemoThemes : IDisposable
    {
        public const string Parent = "np-base";

        public const string Child = "np-demo";

        public DemoThemes()
        {
            Directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "netpress-tests", $"themes-{Guid.NewGuid():N}");
            Write(Parent, "theme.json", """
                {
                  "id": "np-base", "name": "基础", "version": "1.0.0",
                  "regions": { "footer-widgets": "页脚区块" },
                  "settings": {
                    "color": { "palette": [ { "slug": "primary", "name": "主色", "value": "#2f5fd0" } ] },
                    "typography": { "fontFamilies": [ { "slug": "body", "value": "system-ui" } ], "fontSizes": [ { "slug": "md", "value": "1rem" } ] },
                    "layout": { "contentSize": "720px", "wideSize": "1200px" }
                  },
                  "options": { "baseFlag": { "type": "boolean", "default": true, "label": "父主题开关", "group": "父主题" } }
                }
                """);
            Write(Parent, "styles/warm.json", """{ "title": "暖纸", "settings": { "color": { "palette": [ { "slug": "primary", "value": "#8a5a2b" } ] } } }""");
            Write(Parent, "layouts/base.liquid", "<!doctype html><html><head>{% head %}</head><body><main>{% renderbody %}</main>{% footer %}</body></html>");
            Write(Child, "theme.json", """
                {
                  "id": "np-demo", "name": "演示", "version": "1.0.0", "parent": "np-base",
                  "description": "测试用主题。",
                  "regions": { "sidebar": "侧栏" },
                  "settings": { "color": { "palette": [ { "slug": "accent", "name": "强调色", "value": "#8a5a2b" } ] } },
                  "options": {
                    "heroText": { "type": "text", "default": "欢迎", "label": "首页标语", "group": "首页" },
                    "postCount": { "type": "number", "default": 10, "label": "首页文章数", "group": "首页" },
                    "heroImage": { "type": "media", "label": "首页大图", "group": "首页" },
                    "sticky": { "type": "content", "label": "置顶文章", "group": "首页" },
                    "listStyle": { "type": "select", "options": [ "card", "list" ], "default": "card", "label": "列表样式", "group": "布局" },
                    "showAuthor": { "type": "boolean", "default": true, "label": "文章底部作者卡", "group": "布局" },
                    "accentColor": { "type": "color", "default": "#8a5a2b", "label": "强调色", "group": "颜色" },
                    "footerHtml": { "type": "html", "label": "页脚附加内容", "group": "颜色" },
                    "footerMenu": { "type": "menu", "label": "页脚菜单", "group": "颜色" },
                    "adSlots": {
                      "type": "list", "label": "广告位", "group": "广告",
                      "default": [ { "position": "sidebar" } ],
                      "item": { "position": { "type": "select", "options": [ "header", "sidebar" ], "label": "位置" } }
                    },
                    "noGroup": { "type": "text", "label": "没有分组的项" }
                  }
                }
                """);
            Write(Child, "styles/night.json", """{ "title": "夜读", "settings": { "color": { "palette": [ { "slug": "accent", "value": "#7fb5a3" } ] } } }""");
            Write(Child, "templates/index.liquid", "{% layout 'base' %}<p>首页</p>");
        }

        public string Directory { get; }

        public void Dispose()
        {
            try
            {
                if (System.IO.Directory.Exists(Directory))
                {
                    System.IO.Directory.Delete(Directory, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }

        private void Write(string theme, string relative, string content)
        {
            var file = System.IO.Path.Combine(Directory, theme, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content, System.Text.Encoding.UTF8);
        }
    }
}
