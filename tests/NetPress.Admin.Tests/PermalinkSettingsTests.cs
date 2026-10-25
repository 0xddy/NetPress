using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Routing;

namespace NetPress.Admin.Tests;

/// <summary>设置 → 固定链接（照 WordPress options-permalink.php）：常用结构与样例、可用标签、保存后路由器立刻用新结构与新前缀、自定义结构的校验、按能力的 403。</summary>
public sealed partial class PermalinkSettingsTests
{
    private const string Path = "/admin/settings/permalinks";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员看到常用结构可用标签与可选前缀()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">固定链接设置</h1>", html, StringComparison.Ordinal);
        foreach (var label in new[] { "朴素", "日期和名称型", "月份和名称型", "数字型", "文章名", "自定义结构" })
        {
            Assert.Contains(">" + label + "<", html, StringComparison.Ordinal);
        }

        // 没设置过：结构从文章类型声明的 /{slug} 推出来，选中「文章名」
        Assert.Matches("id=\"permalink-input-post-name\"[^>]*value=\"/%postname%/\"[^>]*checked", html);
        Assert.Contains("/?p=123</code>", html, StringComparison.Ordinal);
        Assert.Contains("/archives/123</code>", html, StringComparison.Ordinal);
        Assert.Contains("data-np-permalink-tag>%category%</button>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"category_base\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"tag_base\"", html, StringComparison.Ordinal);
        // 菜单「设置」下有「固定链接」
        Assert.Contains($"href=\"{Path}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 保存后文章链接与分类前缀立刻生效()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var posted = await PostAsync(site, ("selection", "custom"), ("permalink_structure", "archives/%post_id%"), ("category_base", "topics"), ("tag_base", ""));
        Assert.Equal(StatusCodes.Status302Found, posted.StatusCode);
        Assert.Equal(("success", "固定链接结构已更新。"), Flash(posted));

        var settings = site.Site.Services.GetRequiredService<PermalinkSettingsProvider>().Current;
        Assert.Equal("/archives/%post_id%", settings.Structure);
        Assert.Equal("/topics", settings.CategoryBase);
        Assert.Equal("", settings.TagBase);

        var router = site.Site.Services.GetRequiredService<IPermalinkRouter>();
        Assert.Equal("/topics/tech", router.TermArchiveFor("category", "tech"));
        Assert.Equal("/tag/dotnet", router.TermArchiveFor("tag", "dotnet"));
        var route = router.Match("/archives/7");
        Assert.Equal(RouteKind.Singular, route.Kind);
        Assert.Equal(7, route.ContentId);

        // 回到页面：自定义结构选中、值与前缀都在
        var again = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Matches("id=\"permalink-input-numeric\"[^>]*checked", again.Body);
        Assert.Contains("name=\"category_base\" id=\"category_base\" type=\"text\" value=\"/topics\"", again.Body, StringComparison.Ordinal);

        // 选回常用的「文章名」
        var reset = await PostAsync(site, ("selection", "/%postname%/"), ("permalink_structure", "/archives/%post_id%"), ("category_base", ""), ("tag_base", ""));
        Assert.Equal(StatusCodes.Status302Found, reset.StatusCode);
        Assert.Equal("/%postname%/", site.Site.Services.GetRequiredService<PermalinkSettingsProvider>().Current.Structure);
        Assert.Equal("/category/tech", router.TermArchiveFor("category", "tech"));
    }

    [Theory]
    [InlineData("/blog/", "使用自定义固定链接时需要一个结构标签。")]
    [InlineData("/%year%/%monthnum%/", "结构里要有 %postname% 或 %post_id%。")]
    public async Task 自定义结构不合法回到页面带错误(string structure, string message)
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var posted = await PostAsync(site, ("selection", "custom"), ("permalink_structure", structure), ("category_base", ""), ("tag_base", ""));
        Assert.Equal(StatusCodes.Status200OK, posted.StatusCode);
        Assert.Contains(message, posted.Body, StringComparison.Ordinal);
        Assert.Matches("id=\"custom_selection\"[^>]*checked", posted.Body);
        Assert.Null(site.Site.Services.GetRequiredService<PermalinkSettingsProvider>().Current.Structure);
    }

    [Fact]
    public async Task 作者打不开()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync(Path, site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
    }

    private static async Task<Testing.TestResponse> PostAsync(AdminSite site, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var handler = HandlerPattern().Match(page.Body).Groups[1].Value;
        Assert.Equal("permalinks", handler);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var form = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("_handler", handler),
        };
        form.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        return await site.FormAsync(Path, form, site.Admin, headers, Ct);
    }

    private static (string Tone, string Text) Flash(Testing.TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();
}
