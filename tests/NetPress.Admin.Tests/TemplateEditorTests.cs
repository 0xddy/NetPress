using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Themes;

namespace NetPress.Admin.Tests;

/// <summary>模板覆盖编辑器（35 P18）：左栏的覆盖列表与主题文件清单、新建覆盖并保存后前台立即用它、校验错误带行号回页面、还原、主题不存在与能力。</summary>
public sealed partial class TemplateEditorTests
{
    private const string Path = "/admin/themes/aurora/templates";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>仓库里的 themes/ 目录（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static string ThemesPath { get; } =
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(TemplateEditorTests).Assembly.Location)!, "..", "..", "..", "..", "themes"));

    [Fact]
    public async Task 左栏列出已有覆盖与主题文件清单()
    {
        await using var site = await CreateAsync();
        var empty = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, empty.StatusCode);
        Assert.Contains("还没有覆盖。", empty.Body, StringComparison.Ordinal);
        Assert.Contains("选一个模板", empty.Body, StringComparison.Ordinal);
        Assert.Contains("写不了程序代码", empty.Body, StringComparison.Ordinal);
        // 候选来自主题目录（aurora 的 templates/ parts/ layouts/）与核心兜底（aurora 没有 search.liquid）
        // 右侧「主题文件」树：每个文件是 ?path= 链接，按层分组（有核心兜底时出「核心」一组）
        Assert.Contains("?path=templates%2Fsingle.liquid\"", empty.Body, StringComparison.Ordinal);
        Assert.Contains("?path=parts%2Fheader.liquid\"", empty.Body, StringComparison.Ordinal);
        Assert.Contains("?path=layouts%2Fbase.liquid\"", empty.Body, StringComparison.Ordinal);
        Assert.Contains("?path=templates%2Fsearch.liquid\"", empty.Body, StringComparison.Ordinal);
        Assert.Contains("<h3 class=\"pg-templates__layer\">核心</h3>", empty.Body, StringComparison.Ordinal);

        await using (var scope = site.Site.CreateScope())
        {
            var files = await scope.ServiceProvider.GetRequiredService<IThemeFileCatalog>().ListAsync("aurora", Ct);
            Assert.Equal(ThemeFileLayer.Theme, files.First(f => f.Path == "templates/single.liquid").Layer);
            Assert.Equal(ThemeFileLayer.Core, files.First(f => f.Path == "templates/search.liquid").Layer);
            Assert.DoesNotContain(files, static f => f.Overridden);
            var source = await scope.ServiceProvider.GetRequiredService<IThemeFileCatalog>().ReadAsync("aurora", "parts/header.liquid", Ct);
            Assert.Contains("site-header", source, StringComparison.Ordinal);
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IThemeFileCatalog>().ReadAsync("aurora", "../secrets.txt", Ct));
        }

        // 选中一个还没覆盖的模板：编辑区预填主题文件的原内容
        var opened = await site.GetAsync(Path + "?path=parts/header.liquid", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, opened.StatusCode);
        Assert.Contains("name=\"content\"", opened.Body, StringComparison.Ordinal);
        Assert.Contains("site-header", opened.Body, StringComparison.Ordinal);
        Assert.Contains("主题文件", opened.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("还原到主题文件", opened.Body, StringComparison.Ordinal);

        // 路径不在允许的范围里：只报错，不去读文件
        var bad = await site.GetAsync(Path + "?path=../secrets.txt", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("路径只能是", bad.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 新建覆盖保存后前台立即用它()
    {
        await using var site = await CreateAsync();
        Assert.DoesNotContain("首页覆盖", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        const string path = "templates/index.liquid";
        const string content = "{% layout 'base' %}<p class=\"home-override\">首页覆盖</p>";
        var saved = await PostAsync(site, Path + "?path=" + path, "template", ("path", path), ("content", content));
        Redirected(saved);
        Assert.StartsWith(Path + "?path=", PathOf(saved.Headers.Location), StringComparison.Ordinal);
        Assert.EndsWith("index.liquid", PathOf(saved.Headers.Location), StringComparison.Ordinal);
        Assert.Equal("已保存。", Flash(saved).Text);

        await using (var scope = site.Site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().GetAsync("aurora", path, Ct);
            Assert.Equal(content, stored!.Content);
            Assert.True((await scope.ServiceProvider.GetRequiredService<IThemeFileCatalog>().ListAsync("aurora", Ct)).First(f => f.Path == path).Overridden);
        }

        // 改动立即生效在前台
        Assert.Contains("首页覆盖", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        // 左栏列出它，选中的那条高亮，编辑区是覆盖的内容
        var page = await site.GetAsync(Path + "?path=" + path, site.Admin, Ct);
        Assert.Contains("aria-current=\"true\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("覆盖中", page.Body, StringComparison.Ordinal);
        Assert.Contains("home-override", page.Body, StringComparison.Ordinal);
        Assert.Contains("还原到主题文件", page.Body, StringComparison.Ordinal);
        Assert.Contains("（已覆盖）", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 语法错误回页面带行号且内容还在()
    {
        await using var site = await CreateAsync();
        const string path = "templates/single.liquid";
        const string content = "{% layout 'base' %}\n<p>第二行</p>\n{% if %}\n";
        var rejected = await PostAsync(site, Path + "?path=" + path, "template", ("path", path), ("content", content));
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("处错误，没有保存。", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("模板无法解析", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("第 3 行", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("第二行", rejected.Body, StringComparison.Ordinal);

        await using var scope = site.Site.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().GetAsync("aurora", path, Ct));
    }

    [Fact]
    public async Task 还原到主题文件后覆盖消失()
    {
        await using var site = await CreateAsync();
        const string path = "templates/index.liquid";
        await using (var scope = site.Site.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>()
                .SaveAsync("aurora", path, "{% layout 'base' %}<p>首页覆盖</p>", Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
        }

        var confirm = await site.GetAsync(Path + "?path=" + path + "&restore=1", site.Admin, Ct);
        Assert.Contains("还原到主题文件？", confirm.Body, StringComparison.Ordinal);

        var restored = await PostAsync(site, Path + "?path=" + path + "&restore=1", "restore", ("path", path));
        Redirected(restored);
        Assert.Equal("已还原到主题文件。", Flash(restored).Text);

        await using (var scope = site.Site.CreateScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().GetAsync("aurora", path, Ct));
        }

        Assert.DoesNotContain("首页覆盖", (await site.Site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 主题不存在时404没有能力时403()
    {
        await using var site = await CreateAsync();
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/themes/nope/templates", site.Admin, Ct)).StatusCode);

        var forbidden = await site.GetAsync(Path, site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.Contains("没有权限", forbidden.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync(Path, null, Ct)).StatusCode);
    }

    private static Task<AdminSite> CreateAsync() =>
        AdminSite.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct, themesPath: ThemesPath, theme: "aurora");

    /// <summary>打开页面拿防伪令牌，按 <paramref name="handler"/> 提交那一张命名表单。</summary>
    private static async Task<Testing.TestResponse> PostAsync(AdminSite site, string path, string handler, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        Assert.Contains($"name=\"_handler\" value=\"{handler}\"", page.Body, StringComparison.Ordinal);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var list = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("_handler", handler),
        };
        list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return await site.FormAsync(path, list, site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, Ct);
    }

    private static string PathOf(Microsoft.Extensions.Primitives.StringValues location) =>
        Uri.TryCreate(location.ToString(), UriKind.Absolute, out var uri) ? uri.PathAndQuery : location.ToString();

    private static void Redirected(Testing.TestResponse response)
    {
        if (response.StatusCode == StatusCodes.Status302Found)
        {
            return;
        }

        var issues = Regex.Matches(response.Body, "<li class=\"pg-templates__issue\">(.*?)</li>", RegexOptions.Singleline).Select(static m => Regex.Replace(m.Groups[1].Value, "<[^>]+>", " "));
        Assert.Fail($"期望 302，实际 {response.StatusCode}：{string.Join(" / ", issues).Trim()}");
    }

    private static (string Tone, string Text) Flash(Testing.TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        using var document = JsonDocument.Parse(Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]));
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
