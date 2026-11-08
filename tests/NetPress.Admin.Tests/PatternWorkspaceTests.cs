using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Admin.Tests;

/// <summary>覆盖样板目录、独立预览及用户样板的管理操作。</summary>
public sealed partial class PatternWorkspaceTests
{
    [Fact]
    public async Task 站点样板目录创建草稿并保留安全返回地址()
    {
        const string directory = "/admin/site-editor/patterns";
        const string filter = "?kind=patterns&view=table&q=Example";
        const string action = "/admin/_actions/pattern?workspace=site-editor&view=table&q=Example";
        var ct = TestContext.Current.CancellationToken;
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], AdminSite.ThemesPath, "aurora", ct);
        var page = await site.GetAsync(directory + filter, site.Admin, ct);
        var (token, headers) = Antiforgery(page);
        Assert.Contains("data-pattern-view=\"table\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-site-pattern-create-form", page.Body, StringComparison.Ordinal);
        var parts = await site.GetAsync(directory + "?kind=parts", site.Admin, ct);
        Assert.Equal(StatusCodes.Status200OK, parts.StatusCode);
        Assert.Contains("data-pattern-part=\"sidebar\"", parts.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(directory, site.Subscriber, ct)).StatusCode);

        var created = await site.FormAsync(action, [new("__RequestVerificationToken", token), new("operation", "create"), new("title", "Example")], site.Admin, headers, ct);
        Assert.Equal(StatusCodes.Status302Found, created.StatusCode);
        var destination = created.Headers.Location.ToString();
        Assert.StartsWith("/admin/content/pattern/", destination, StringComparison.Ordinal);
        var target = new Uri("http://localhost" + destination);
        var back = QueryHelpers.ParseQuery(target.Query)["siteEditorBack"].ToString();
        Assert.Equal(directory + "?kind=patterns&q=Example&view=table", back);
        var canvas = await site.GetAsync(destination, site.Admin, ct);
        Assert.Contains("\"siteEditor\":true", canvas.Body, StringComparison.Ordinal);
        var foreign = await site.GetAsync(target.AbsolutePath + "?editor=block&siteEditorBack=https%3A%2F%2Foutside.invalid", site.Admin, ct);
        Assert.DoesNotContain("\"siteEditor\":true", foreign.Body, StringComparison.Ordinal);
        await using var scope = site.Site.CreateScope();
        var id = long.Parse(target.AbsolutePath[(target.AbsolutePath.LastIndexOf('/') + 1)..], CultureInfo.InvariantCulture);
        var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, ct);
        Assert.Equal(ContentStatus.Draft, saved?.Status);
    }

    /// <summary>管理员能浏览主题样板并预览渲染结果，低权限请求无法访问。</summary>
    [Fact]
    public async Task 主题样板目录与独立预览按权限开放()
    {
        const string workspacePath = "/admin/design/patterns";
        const string previewPath = "/_np/pattern-preview?name=";
        const string heroPreview = previewPath + "aurora%2Fhero";
        var ct = TestContext.Current.CancellationToken;
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], AdminSite.ThemesPath, "aurora", ct);

        var workspace = await site.GetAsync(workspacePath, site.Admin, ct);
        Assert.Equal(StatusCodes.Status200OK, workspace.StatusCode);
        Assert.Contains("data-np-pattern-workspace", workspace.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-pattern-item", workspace.Body, StringComparison.Ordinal);
        Assert.Contains("欢迎横幅", workspace.Body, StringComparison.Ordinal);
        Assert.Contains(heroPreview, workspace.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(workspacePath, site.Subscriber, ct)).StatusCode);

        var preview = await site.GetAsync(heroPreview, site.Admin, ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        Assert.Equal("no-store", preview.Headers.CacheControl.ToString());
        Assert.Equal("SAMEORIGIN", preview.Headers.XFrameOptions.ToString());
        Assert.Contains("frame-ancestors 'self'", preview.Headers.ContentSecurityPolicy.ToString(), StringComparison.Ordinal);
        Assert.Contains("data-np-pattern-preview inert", preview.Body, StringComparison.Ordinal);
        Assert.Matches("<h2(?:\\s[^>]*)?>欢迎来到 NetPress</h2>", preview.Body);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.GetAsync(heroPreview, null, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(heroPreview, site.Subscriber, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(previewPath + "aurora%2Fmissing", site.Admin, ct)).StatusCode);
    }

    /// <summary>导入原生样板、下载并重新导入，验证改名与副本各自保存且受权限和版本保护。</summary>
    [Fact]
    public async Task 用户样板可导入下载改名及独立复制()
    {
        const string actionPath = "/admin/_actions/pattern";
        const string downloadPath = "/admin/_actions/pattern-json";
        const string tokenField = "__RequestVerificationToken";
        const string importedTitle = "TT5 P02 reference 1794089596763";
        const string markup = "<!-- wp:paragraph --><p>Pattern JSON reference</p><!-- /wp:paragraph -->";
        // 取自原版 TT5-P02 实测下载文件。
        const string wordPressJson = $$"""
            {"__file":"wp_block","title":"{{importedTitle}}","content":"{{markup}}","syncStatus":""}
            """;

        var ct = TestContext.Current.CancellationToken;
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], ct);
        var (token, headers) = Antiforgery(await site.GetAsync(AdminPaths.PatternWorkspace, site.Admin, ct));

        Assert.Equal(StatusCodes.Status400BadRequest, (await ImportAsync(wordPressJson, "bad-token")).StatusCode);
        var original = RedirectedName(await ImportAsync(wordPressJson, token));
        var originalDownload = await DownloadAsync(original);
        Assert.Equal((importedTitle, markup, ""), ReadPattern(originalDownload));

        var copy = RedirectedName(await site.FormAsync(actionPath,
            [new(tokenField, token), new("operation", "duplicate"), new("name", original), new("title", "Independent copy"), new("sync", "unsynced")],
            site.Admin, headers, ct));
        Assert.NotEqual(original, copy);
        var copyDownload = await DownloadAsync(copy);
        Assert.Equal(("Independent copy", markup, "unsynced"), ReadPattern(copyDownload));

        var reimported = RedirectedName(await ImportAsync(copyDownload.Body, token));
        Assert.NotEqual(copy, reimported);
        Assert.Equal(ReadPattern(copyDownload), ReadPattern(await DownloadAsync(reimported)));

        string version;
        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var current = await store.GetAsync(PatternId(original), ct);
            Assert.NotNull(current);
            version = current.Version.ToString(CultureInfo.InvariantCulture);
        }

        Assert.Equal(original, RedirectedName(await RenameAsync("Renamed original")));
        AssertErrorRedirect(await RenameAsync("Stale name"), AdminPaths.PatternWorkspace + QueryString.Create("name", original));
        Assert.Equal(("Renamed original", markup, ""), ReadPattern(await DownloadAsync(original)));
        Assert.Equal(ReadPattern(copyDownload), ReadPattern(await DownloadAsync(copy)));

        // 修改副本正文，原件和从下载文件导入的另一份样板都保持各自的正文。
        const string copyMarkup = "<!-- wp:paragraph --><p>Edited copy</p><!-- /wp:paragraph -->";
        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var current = await store.GetAsync(PatternId(copy), ct);
            Assert.NotNull(current);
            var reader = scope.ServiceProvider.GetRequiredService<IWordPressBlockReader>();
            var saved = await store.SaveAsync(current.ToDraft() with { Body = reader.Read(copyMarkup) }, ct);
            Assert.NotNull(saved.Content);
        }
        Assert.Equal(("Independent copy", copyMarkup, "unsynced"), ReadPattern(await DownloadAsync(copy)));
        Assert.Equal(("Renamed original", markup, ""), ReadPattern(await DownloadAsync(original)));
        Assert.Equal(ReadPattern(copyDownload), ReadPattern(await DownloadAsync(reimported)));

        AssertErrorRedirect(await ImportAsync(wordPressJson.Replace("wp_block", "post", StringComparison.Ordinal), token), AdminPaths.PatternWorkspace);
        AssertErrorRedirect(await ImportAsync(wordPressJson + new string(' ', 2 * 1024 * 1024), token), AdminPaths.PatternWorkspace);
        var (subscriberToken, subscriberHeaders) = Antiforgery(await site.GetAsync("/admin/account", site.Subscriber, ct));
        var forbidden = await site.FormAsync(actionPath,
            [new(tokenField, subscriberToken), new("operation", "duplicate"), new("name", original), new("title", "Forbidden copy"), new("sync", "synced")],
            site.Subscriber, subscriberHeaders, ct);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        var deniedDownload = await site.GetAsync(downloadPath + QueryString.Create("name", original), site.Subscriber, ct);
        Assert.Equal(StatusCodes.Status403Forbidden, deniedDownload.StatusCode);

        Task<TestResponse> ImportAsync(string json, string formToken) => site.MultipartAsync(actionPath,
            [("file", "pattern.json", Encoding.UTF8.GetBytes(json), "application/json")],
            [new(tokenField, formToken), new("operation", "import")], site.Admin, headers, ct);

        Task<TestResponse> RenameAsync(string title) => site.FormAsync(actionPath,
            [new(tokenField, token), new("operation", "rename"), new("name", original), new("title", title), new("version", version)],
            site.Admin, headers, ct);

        Task<TestResponse> DownloadAsync(string name) => site.GetAsync(downloadPath + QueryString.Create("name", name), site.Admin, ct);
    }

    private static (string Token, Dictionary<string, string> Headers) Antiforgery(TestResponse page)
    {
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    private static string RedirectedName(TestResponse response)
    {
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        var location = response.Headers.Location.ToString();
        Assert.StartsWith(AdminPaths.PatternWorkspace + "?", location, StringComparison.Ordinal);
        var name = QueryHelpers.ParseQuery(location[AdminPaths.PatternWorkspace.Length..])["name"].ToString();
        Assert.StartsWith("user/", name, StringComparison.Ordinal);
        return name;
    }

    private static long PatternId(string name) => long.Parse(name.AsSpan("user/".Length), CultureInfo.InvariantCulture);

    private static (string? Title, string Markup, string? SyncStatus) ReadPattern(TestResponse response)
    {
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal("application/json", response.Headers.ContentType.ToString());
        Assert.StartsWith("attachment;", response.Headers.ContentDisposition.ToString(), StringComparison.Ordinal);
        using var document = JsonDocument.Parse(response.Body);
        var root = document.RootElement;
        Assert.Equal("wp_block", root.GetProperty("__file").GetString());
        var markup = root.GetProperty("content").GetString();
        Assert.NotNull(markup);
        return (root.GetProperty("title").GetString(), markup.ReplaceLineEndings(""), root.GetProperty("syncStatus").GetString());
    }

    private static void AssertErrorRedirect(TestResponse response, string location)
    {
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(location, response.Headers.Location.ToString());
        Assert.Contains(response.Headers.SetCookie, static c => c is not null && c.StartsWith("np_flash=", StringComparison.Ordinal) &&
            Uri.UnescapeDataString(c).Contains("\"tone\":\"error\"", StringComparison.Ordinal));
    }

    [GeneratedRegex("name=\"np-csrf\"[^>]*content=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
