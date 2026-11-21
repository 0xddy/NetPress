using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>覆盖样板目录、独立预览及用户样板的管理操作。</summary>
public sealed partial class PatternWorkspaceTests
{
    [Fact]
    public async Task 目录视图合并同时保存的字段并保留显式地址优先级()
    {
        const string directory = "/admin/site-editor/patterns?kind=patterns";
        const string parts = "/admin/site-editor/patterns?kind=parts";
        const string endpoint = "/admin/_actions/site-directory-view";
        var ct = TestContext.Current.CancellationToken;
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], AdminSite.ThemesPath, "aurora", ct);
        var (token, headers) = Antiforgery(await site.GetAsync(directory, site.Admin, ct));
        headers["X-CSRF-Token"] = token;

        var saves = await Task.WhenAll(SaveAsync("patterns", "view", "table"), SaveAsync("patterns", "density", "compact"),
            SaveAsync("parts", "view", "table"));
        Assert.All(saves, static response => Assert.Equal(StatusCodes.Status204NoContent, response.StatusCode));
        Assert.Equal(StatusCodes.Status400BadRequest, (await SaveAsync("patterns", "q", "transient")).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.FormAsync(endpoint, [new("directory", "patterns")], cancellationToken: ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.FormAsync(endpoint, [new("directory", "patterns")], site.Subscriber, cancellationToken: ct)).StatusCode);

        var bare = await site.GetAsync(directory, site.Admin, ct);
        Assert.Contains("data-pattern-view=\"table\" data-pattern-density=\"compact\"", bare.Body, StringComparison.Ordinal);
        var linked = await site.GetAsync(directory + "&view=grid&q=Search", site.Admin, ct);
        Assert.Contains("data-pattern-view=\"grid\" data-pattern-density=\"compact\"", linked.Body, StringComparison.Ordinal);
        var reopened = await site.GetAsync(directory, site.Admin, ct);
        Assert.Contains("data-pattern-view=\"table\"", reopened.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"Search\"", reopened.Body, StringComparison.Ordinal);

        var reset = await site.FormAsync(endpoint, [new("directory", "patterns"), new("reset", "1")], site.Admin, headers, ct);
        Assert.Equal(StatusCodes.Status204NoContent, reset.StatusCode);
        Assert.Contains("data-pattern-view=\"grid\" data-pattern-density=\"balanced\"", (await site.GetAsync(directory, site.Admin, ct)).Body, StringComparison.Ordinal);
        Assert.Contains("data-pattern-view=\"table\" data-pattern-density=\"balanced\"", (await site.GetAsync(parts, site.Admin, ct)).Body, StringComparison.Ordinal);

        Task<TestResponse> SaveAsync(string scope, string field, string value) =>
            site.FormAsync(endpoint, [new("directory", scope), new("field", field), new(field, value)], site.Admin, headers, ct);
    }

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

    [Fact]
    public async Task 部件历史恢复按当前实体版本和主题隔离()
    {
        const string parts = "/api/v1/admin/template-workbench/parts/";
        var ct = TestContext.Current.CancellationToken;
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], AdminSite.ThemesPath, "aurora", ct);
        var (token, headers) = Antiforgery(await site.GetAsync("/admin/site-editor/patterns?kind=parts", site.Admin, ct));
        headers["X-CSRF-Token"] = token;
        var creation = await site.FormAsync(parts + "action", [new("__RequestVerificationToken", token), new("operation", "create"),
            new("title", "Revision fixture"), new("area", "header")], site.Admin, headers, ct);
        Assert.Equal(StatusCodes.Status302Found, creation.StatusCode);
        var slug = new Uri("http://localhost" + creation.Headers.Location).Segments[^1];
        var custom = await SaveTwiceAsync(slug);
        var region = await SaveTwiceAsync("sidebar");

        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.GetAsync(parts + slug + "/history", null, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(parts + slug + "/history", site.Subscriber, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(parts + "missing/history", site.Admin, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, (await RestoreAsync(slug, custom.Revision, custom.First)).StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, (await RestoreAsync("sidebar", region.Revision, custom.Current)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await RestoreAsync(slug, long.MaxValue, custom.Current)).StatusCode);

        foreach (var (name, fixture) in new[] { (slug, custom), ("sidebar", region) })
        {
            var restored = await RestoreAsync(name, fixture.Revision, fixture.Current);
            Assert.Equal(StatusCodes.Status200OK, restored.StatusCode);
            var saved = Json(restored);
            Assert.Contains("first snapshot", saved.GetProperty("body").GetRawText(), StringComparison.Ordinal);
            Assert.Equal(fixture.Current.GetProperty("id").GetInt64(), saved.GetProperty("entityVersion").GetProperty("id").GetInt64());
            Assert.True(saved.GetProperty("entityVersion").GetProperty("version").GetInt32() > fixture.Current.GetProperty("version").GetInt32());
            var read = await site.GetAsync(parts + name, site.Admin, ct);
            Assert.Contains("first snapshot", read.Body, StringComparison.Ordinal);
        }

        async Task<(long Revision, JsonElement First, JsonElement Current)> SaveTwiceAsync(string name)
        {
            var initial = Json(await site.GetAsync(parts + name, site.Admin, ct)).GetProperty("entityVersion");
            var first = Json(await WriteAsync(parts + name, "PUT", initial, "first snapshot")).GetProperty("entityVersion");
            var current = Json(await WriteAsync(parts + name, "PUT", first, "second snapshot")).GetProperty("entityVersion");
            var timeline = Json(await site.GetAsync(parts + name + "/history", site.Admin, ct));
            var revision = Assert.Single(timeline.EnumerateArray(), item => item.GetProperty("document").GetProperty("body").GetRawText().Contains("first snapshot", StringComparison.Ordinal));
            Assert.Contains("second snapshot", timeline[0].GetProperty("document").GetProperty("body").GetRawText(), StringComparison.Ordinal);
            return (revision.GetProperty("version").GetInt64(), first, current);
        }

        Task<TestResponse> RestoreAsync(string name, long revision, JsonElement version) =>
            WriteAsync(parts + name + "/history/restore?revision=" + revision.ToString(CultureInfo.InvariantCulture), "POST", version);

        Task<TestResponse> WriteAsync(string url, string method, JsonElement version, string? body = null) =>
            site.Site.SendAsync(new TestRequest(url)
            {
                Method = method,
                User = site.Admin,
                ContentType = "application/json",
                Headers = headers,
                Body = JsonSerializer.Serialize(new { entityVersion = version, body = body is null ? null : BlockTree.FromText(body) }),
            }, ct);

        static JsonElement Json(TestResponse response)
        {
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var json = JsonDocument.Parse(response.Body);
            return json.RootElement.Clone();
        }
    }

    /// <summary>主题部件可按当前版本恢复原稿，重置后旧修订链接无法选中新实体的同号修订。</summary>
    [Fact]
    public async Task 主题部件按当前版本恢复同名原稿并清除历史()
    {
        const string directory = "/admin/site-editor/patterns?kind=parts";
        const string parts = "/api/v1/admin/template-workbench/parts/";
        const string slug = "footer";
        const string historyPath = parts + slug + "/history";
        const string revisionsPage = "/admin/site-editor/revisions?part=" + slug;
        const string revisionMount = "data-np-mount=\"module\" data-np-module=\"@netpress/editor/revisions\"";
        var ct = TestContext.Current.CancellationToken;
        var themes = Path.GetFullPath(Path.Combine(AdminSite.ThemesPath, "..", "..", "..", "themes"));
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, "twentytwentyfive", ct);
        var (token, headers) = Antiforgery(await site.GetAsync(directory, site.Admin, ct));
        headers["Accept"] = "application/json";

        var stock = Json(await site.GetAsync(parts + slug, site.Admin, ct));
        var stockBody = stock.GetProperty("body");
        Assert.NotEmpty(stockBody.GetProperty("blocks").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, stock.GetProperty("entityVersion").ValueKind);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ResetAsync(slug, null, site.Admin)).StatusCode);

        var first = Json(await SaveAsync(stock.GetProperty("entityVersion"), "First footer customization")).GetProperty("entityVersion");
        var latest = Json(await SaveAsync(first, "Current footer customization"));
        var current = latest.GetProperty("entityVersion");
        var history = Json(await site.GetAsync(historyPath, site.Admin, ct));
        var revision = Assert.Single(history.EnumerateArray(), static entry =>
            entry.GetRawText().Contains("First footer customization", StringComparison.Ordinal)).GetProperty("version").GetRawText();
        var snapshot = Json(await site.GetAsync(historyPath + "?snapshot=true", site.Admin, ct));
        Assert.True(snapshot.GetProperty("requiresEntity").GetBoolean());
        Assert.Equal(current.GetRawText(), snapshot.GetProperty("entityVersion").GetRawText());
        Assert.Equal(history.GetRawText(), snapshot.GetProperty("revisions").GetRawText());

        var selection = revisionsPage + "&revision=" + revision;
        var oldId = current.GetProperty("id").GetRawText();
        var oldLink = selection + "&revisionEntity=" + oldId;
        await AssertRevisionMountAsync(oldLink, oldId);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ResetAsync(slug, current, null)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ResetAsync(slug, current, site.Subscriber)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ResetAsync(slug, current, site.Admin, "invalid-token")).StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, (await ResetAsync(slug, null, site.Admin)).StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, (await ResetAsync(slug, first, site.Admin)).StatusCode);
        var wrongId = JsonSerializer.SerializeToElement(new { id = long.MaxValue, version = current.GetProperty("version") });
        Assert.Equal(StatusCodes.Status409Conflict, (await ResetAsync(slug, wrongId, site.Admin)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ResetAsync(slug, current, site.Admin, operation: "delete")).StatusCode);
        Assert.Equal(latest.GetRawText(), Json(await site.GetAsync(parts + slug, site.Admin, ct)).GetRawText());
        Assert.Equal(history.GetRawText(), Json(await site.GetAsync(historyPath, site.Admin, ct)).GetRawText());

        var created = await site.FormAsync(parts + "action",
            [new("__RequestVerificationToken", token), new("operation", "create"), new("title", "Independent footer"), new("area", "footer")],
            site.Admin, headers, ct);
        Assert.Equal(StatusCodes.Status302Found, created.StatusCode);
        var customSlug = new Uri("http://localhost" + created.Headers.Location).Segments[^1];
        var custom = Json(await site.GetAsync(parts + customSlug, site.Admin, ct));
        Assert.Equal(StatusCodes.Status400BadRequest, (await ResetAsync(customSlug, custom.GetProperty("entityVersion"), site.Admin)).StatusCode);

        var reset = await ResetAsync(slug, current, site.Admin);
        Assert.Equal(StatusCodes.Status204NoContent, reset.StatusCode);
        Assert.Empty(reset.Body);
        var restored = Json(await site.GetAsync(parts + slug, site.Admin, ct));
        Assert.Equal(stockBody.GetRawText(), restored.GetProperty("body").GetRawText());
        Assert.Equal(JsonValueKind.Null, restored.GetProperty("entityVersion").ValueKind);
        Assert.Empty(Json(await site.GetAsync(historyPath, site.Admin, ct)).EnumerateArray());
        var resetSnapshot = Json(await site.GetAsync(historyPath + "?snapshot=true", site.Admin, ct));
        Assert.True(resetSnapshot.GetProperty("requiresEntity").GetBoolean());
        Assert.Equal(JsonValueKind.Null, resetSnapshot.GetProperty("entityVersion").ValueKind);
        Assert.Empty(resetSnapshot.GetProperty("revisions").EnumerateArray());
        Assert.Equal(custom.GetRawText(), Json(await site.GetAsync(parts + customSlug, site.Admin, ct)).GetRawText());
        Assert.Equal(StatusCodes.Status409Conflict, (await ResetAsync(slug, current, site.Admin)).StatusCode);
        await AssertRevisionMissingAsync(oldLink);

        var replacementFirst = Json(await SaveAsync(restored.GetProperty("entityVersion"), "Replacement first customization")).GetProperty("entityVersion");
        var replacement = Json(await SaveAsync(replacementFirst, "Replacement current customization")).GetProperty("entityVersion");
        var replacementId = replacement.GetProperty("id").GetRawText();
        Assert.NotEqual(oldId, replacementId);
        var replacementHistory = Json(await site.GetAsync(historyPath + "?snapshot=true", site.Admin, ct));
        Assert.Equal(replacement.GetRawText(), replacementHistory.GetProperty("entityVersion").GetRawText());
        var reused = Assert.Single(replacementHistory.GetProperty("revisions").EnumerateArray(), entry => entry.GetProperty("version").GetRawText() == revision);
        Assert.Contains("Replacement first customization", reused.GetRawText(), StringComparison.Ordinal);
        await AssertRevisionMountAsync(selection + "&revisionEntity=" + replacementId, replacementId);
        await AssertRevisionMissingAsync(oldLink);
        await AssertRevisionMissingAsync(selection);
        await AssertRevisionMissingAsync(revisionsPage + "&revision=" + long.MaxValue.ToString(CultureInfo.InvariantCulture) + "&revisionEntity=" + replacementId);
        var staleRestore = await WriteAsync(historyPath + "/restore?revision=" + revision, "POST", new { entityVersion = current });
        Assert.Equal(StatusCodes.Status409Conflict, staleRestore.StatusCode);

        async Task AssertRevisionMountAsync(string url, string id)
        {
            var page = await site.GetAsync(url, site.Admin, ct);
            Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
            Assert.Contains(revisionMount, page.Body, StringComparison.Ordinal);
            Assert.Contains($"data-np-content-id=\"{id}\"", page.Body, StringComparison.Ordinal);
            Assert.Contains("data-np-revisions", page.Body, StringComparison.Ordinal);
        }

        async Task AssertRevisionMissingAsync(string url)
        {
            var page = await site.GetAsync(url, site.Admin, ct);
            Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
            Assert.Contains("此修订版本不可用。", page.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(revisionMount, page.Body, StringComparison.Ordinal);
        }

        Task<TestResponse> ResetAsync(string name, JsonElement? expected, ClaimsPrincipal? user, string? formToken = null, string operation = "reset") =>
            site.FormAsync(parts + "action", [new("__RequestVerificationToken", formToken ?? token), new("operation", operation), new("slug", name),
                new("expectedId", expected?.GetProperty("id").GetRawText() ?? ""), new("expectedVersion", expected?.GetProperty("version").GetRawText() ?? "")],
                user, headers, ct);

        Task<TestResponse> SaveAsync(JsonElement version, string text) =>
            WriteAsync(parts + slug, "PUT", new { entityVersion = version, body = BlockTree.FromText(text) });

        Task<TestResponse> WriteAsync(string url, string method, object payload) => site.Site.SendAsync(new TestRequest(url)
        {
            Method = method,
            User = site.Admin,
            ContentType = "application/json",
            Headers = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase) { ["X-CSRF-Token"] = token },
            Body = JsonSerializer.Serialize(payload),
        }, ct);

        static JsonElement Json(TestResponse response)
        {
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var json = JsonDocument.Parse(response.Body);
            return json.RootElement.Clone();
        }
    }

    /// <summary>关联保存遇到过期模板版本时回滚已写入的模板和部件，并允许以当前版本重试。</summary>
    [Fact]
    public async Task 跨模板部件移动遇到源版本冲突时回滚所有部件()
    {
        const string workbench = "/api/v1/admin/template-workbench";
        const string linked = workbench + "/linked";
        const string parts = workbench + "/parts/";
        const string firstTemplate = "templates/single-page.liquid";
        const string secondTemplate = "templates/single.liquid";
        const string query = "?path=templates%2Fsingle-page.liquid";
        const string secondPath = workbench + "?path=templates%2Fsingle.liquid";
        var ct = TestContext.Current.CancellationToken;
        var themes = Path.GetFullPath(Path.Combine(AdminSite.ThemesPath, "..", "..", "..", "themes"));
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, "twentytwentyfive", ct);
        var (token, headers) = Antiforgery(await site.GetAsync("/admin/site-editor/patterns?kind=parts", site.Admin, ct));
        headers["X-CSRF-Token"] = token;
        var creation = await site.FormAsync(parts + "action", [new("__RequestVerificationToken", token), new("operation", "create"),
            new("title", "Move fixture"), new("area", "header")], site.Admin, headers, ct);
        Assert.Equal(StatusCodes.Status302Found, creation.StatusCode);
        var slug = new Uri("http://localhost" + creation.Headers.Location).Segments[^1];

        var root = await ReadAsync(workbench + query);
        var footer = await ReadAsync(parts + "footer");
        var custom = await ReadAsync(parts + slug);
        var moves = new[]
        {
            new { slug = "footer", body = BlockTree.FromText("new footer"), entityVersion = footer.GetProperty("entityVersion") },
            new { slug, body = BlockTree.FromText("new custom part"), entityVersion = custom.GetProperty("entityVersion") },
        };
        var conflict = await SaveAsync(JsonSerializer.SerializeToElement(new { id = long.MaxValue, version = 1 }));
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Equal(root.GetRawText(), (await ReadAsync(workbench + query)).GetRawText());
        Assert.Equal(footer.GetRawText(), (await ReadAsync(parts + "footer")).GetRawText());
        Assert.Equal(custom.GetRawText(), (await ReadAsync(parts + slug)).GetRawText());

        var saved = await SaveAsync(root.GetProperty("entityVersion"));
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        var first = await ReadAsync(workbench + query);
        Assert.Contains("new template", first.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("new footer", (await ReadAsync(parts + "footer")).GetRawText(), StringComparison.Ordinal);
        var part = await ReadAsync(parts + slug);
        Assert.Contains("new custom part", part.GetRawText(), StringComparison.Ordinal);

        var second = await ReadAsync(secondPath);
        var previousSecond = Json(await PutAsync(secondPath,
            new { body = BlockTree.FromText("second template initial save"), entityVersion = second.GetProperty("entityVersion") }));
        var staleVersion = previousSecond.GetProperty("entityVersion");
        var currentSecond = Json(await PutAsync(secondPath,
            new { body = BlockTree.FromText("second template concurrent save"), entityVersion = staleVersion }));
        var currentVersion = currentSecond.GetProperty("entityVersion");
        second = await ReadAsync(secondPath);

        // 第二个模板携带真实的过期版本，检查先处理的模板及部件都已回滚。
        Assert.Equal(StatusCodes.Status409Conflict, (await SaveBothAsync(secondTemplate, staleVersion)).StatusCode);
        Assert.Equal(first.GetRawText(), (await ReadAsync(workbench + query)).GetRawText());
        Assert.Equal(second.GetRawText(), (await ReadAsync(secondPath)).GetRawText());
        Assert.Equal(part.GetRawText(), (await ReadAsync(parts + slug)).GetRawText());
        Assert.Equal(StatusCodes.Status400BadRequest,
            (await SaveBothAsync("templates/single-page.json", first.GetProperty("entityVersion"))).StatusCode);

        var retried = Json(await SaveBothAsync(secondTemplate, currentVersion));
        var templates = retried.GetProperty("templates");
        await CheckSavedAsync(templates.GetProperty(firstTemplate), first, workbench + query, "moved out of first template");
        await CheckSavedAsync(templates.GetProperty(secondTemplate), second, secondPath, "moved into second template");
        await CheckSavedAsync(retried.GetProperty("parts").GetProperty(slug), part, parts + slug, "moved custom part");

        Task<TestResponse> SaveAsync(JsonElement version) => PutAsync(linked + query, new
        {
            template = new { body = BlockTree.FromText("new template"), entityVersion = version },
            parts = moves,
        });

        Task<TestResponse> SaveBothAsync(string path, JsonElement version) => PutAsync(linked, new
        {
            templates = new[]
            {
                new { path = firstTemplate, body = BlockTree.FromText("moved out of first template"), entityVersion = first.GetProperty("entityVersion") },
                new { path, body = BlockTree.FromText("moved into second template"), entityVersion = version },
            },
            parts = new[] { new { slug, body = BlockTree.FromText("moved custom part"), entityVersion = part.GetProperty("entityVersion") } },
        });

        Task<TestResponse> PutAsync(string path, object payload) =>
            site.Site.SendAsync(new TestRequest(path)
            {
                Method = "PUT",
                User = site.Admin,
                ContentType = "application/json",
                Headers = headers,
                Body = JsonSerializer.Serialize(payload),
            }, ct);

        async Task<JsonElement> ReadAsync(string path) => Json(await site.GetAsync(path, site.Admin, ct));

        async Task CheckSavedAsync(JsonElement savedCanvas, JsonElement previous, string path, string expectedText)
        {
            var body = savedCanvas.GetProperty("body").GetRawText();
            var version = savedCanvas.GetProperty("entityVersion");
            Assert.Contains(expectedText, body, StringComparison.Ordinal);
            Assert.Equal(previous.GetProperty("version").GetInt64() + 1, version.GetProperty("version").GetInt64());
            var current = await ReadAsync(path);
            Assert.Equal(body, current.GetProperty("body").GetRawText());
            Assert.Equal(version.GetRawText(), current.GetProperty("entityVersion").GetRawText());
        }

        static JsonElement Json(TestResponse response)
        {
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var json = JsonDocument.Parse(response.Body);
            return json.RootElement.Clone();
        }
    }

    [Theory]
    [InlineData("twentytwentyfive", "singular", "index")]
    [InlineData("fallback-fixture", "single", "archive-post")]
    public async Task 缺少指定模板时访客与内容编辑器共用主题的候选顺序(string theme, string pageTemplate, string postsTemplate)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "netpress-tests", $"template-fallback-{Guid.NewGuid():N}");
        try
        {
            var directory = Path.Combine(root, theme);
            var templates = Directory.CreateDirectory(Path.Combine(directory, "templates"));
            await File.WriteAllTextAsync(Path.Combine(directory, "theme.json"),
                JsonSerializer.Serialize(new { id = theme, name = "Fallback fixture", version = "1.0.0" }), ct);
            foreach (var template in new[] { "archive-post", "archive", "single", "singular", "index" })
            {
                await File.WriteAllTextAsync(Path.Combine(templates.FullName, template + ".json"),
                    BlockTree.FromText("Selected layout " + template + ".").ToJson(), ct);
            }

            await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], root, theme, ct);
            var front = await SaveAsync("page", "fallback-front");
            var blog = await SaveAsync("page", "fallback-blog");
            var plain = await SaveAsync("page", "fallback-plain");
            var post = await SaveAsync("post", "fallback-post");
            await using (var scope = site.Site.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveReadingAsync(new ReadingSettings
                {
                    FrontPage = FrontPageMode.Page,
                    FrontPageId = front.Id,
                    PostsPageId = blog.Id,
                }, ct);
            }

            await CheckAsync(front, "/", pageTemplate);
            await CheckAsync(blog, "/fallback-blog", postsTemplate);
            await CheckAsync(plain, "/fallback-plain", pageTemplate);
            await CheckAsync(post, "/fallback-post", "single");

            async Task<Content> SaveAsync(string type, string slug)
            {
                await using var scope = site.Site.CreateScope();
                var content = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft(type)
                {
                    Title = slug,
                    Slug = slug,
                    Status = ContentStatus.Published,
                    AuthorId = site.Admin.GetUserId(),
                }, ct);
                return Assert.IsType<Content>(content.Content);
            }

            async Task CheckAsync(Content item, string url, string template)
            {
                var expected = "Selected layout " + template + ".";
                var visitor = await site.GetAsync(url, cancellationToken: ct);
                Assert.Equal(StatusCodes.Status200OK, visitor.StatusCode);
                Assert.Contains(expected, visitor.Body, StringComparison.Ordinal);

                var path = "/api/v1/admin/template-workbench/content/" + item.Type + "/" + item.Id.ToString(CultureInfo.InvariantCulture);
                var editor = await site.GetAsync(path, site.Admin, ct);
                Assert.Equal(StatusCodes.Status200OK, editor.StatusCode);
                using var json = JsonDocument.Parse(editor.Body);
                Assert.Contains(expected, json.RootElement.GetProperty("body").GetRawText(), StringComparison.Ordinal);
                Assert.EndsWith("%2F" + template + ".json", json.RootElement.GetProperty("editUrl").GetString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>核对站点内容模板的解析、创建、分配和显示偏好，以及独立部件的原子保存和草稿预览。</summary>
    [Fact]
    public async Task 两个模板部件可独立原子保存且不更改模板()
    {
        const string workbench = "/api/v1/admin/template-workbench";
        const string parts = workbench + "/parts/";
        const string templateQuery = "?path=templates%2Fsingle.liquid";
        const string templatePath = workbench + templateQuery;
        const string contentPath = workbench + "/content/";
        const string defaultTemplate = "?template=default";
        const string savedPartText = "Batch custom part";
        var ct = TestContext.Current.CancellationToken;
        var themes = Path.GetFullPath(Path.Combine(AdminSite.ThemesPath, "..", "..", "..", "themes"));
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, "twentytwentyfive", ct);
        var (token, cookieHeaders) = Antiforgery(await site.GetAsync("/admin/site-editor/patterns?kind=parts", site.Admin, ct));
        var headers = new Dictionary<string, string>(cookieHeaders, StringComparer.OrdinalIgnoreCase) { ["X-CSRF-Token"] = token };
        var creation = await site.FormAsync(parts + "action", [new("__RequestVerificationToken", token), new("operation", "create"),
            new("title", "Batch fixture"), new("area", "header")], site.Admin, headers, ct);
        Assert.Equal(StatusCodes.Status302Found, creation.StatusCode);
        var slug = new Uri("http://localhost" + creation.Headers.Location).Segments[^1];

        var template = await ReadAsync(templatePath);
        long postId;
        await using (var scope = site.Site.CreateScope())
        {
            var post = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(
                new ContentDraft("post") { Title = "模板上下文文章", AuthorId = site.Author.GetUserId() }, ct);
            Assert.NotNull(post.Content);
            postId = post.Content.Id;
        }
        var postKey = postId.ToString(CultureInfo.InvariantCulture);
        var postPath = contentPath + "post/" + postKey;
        var postTemplate = postPath + defaultTemplate;
        using var originalTemplate = JsonDocument.Parse(template);
        using var context = JsonDocument.Parse(await ReadAsync(postTemplate));
        Assert.True(JsonElement.DeepEquals(originalTemplate.RootElement.GetProperty("body"), context.RootElement.GetProperty("body")));
        Assert.Contains("\"core/post-content\"", context.RootElement.GetProperty("body").GetRawText(), StringComparison.Ordinal);
        Assert.Equal("单篇文章", context.RootElement.GetProperty("title").GetString());
        Assert.Equal("/admin/site-editor/templates/edit" + templateQuery, context.RootElement.GetProperty("editUrl").GetString());
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(postTemplate, site.Author, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(contentPath + "page/" + postKey + defaultTemplate, site.Admin, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(contentPath + "post/" + long.MaxValue.ToString(CultureInfo.InvariantCulture) + defaultTemplate, site.Admin, ct)).StatusCode);

        var otherAdmin = await CreateSecondAdminAsync();
        await CheckPageTemplatesAsync(otherAdmin);
        await CheckTemplatePreferencesAsync(otherAdmin);

        var footer = await ReadAsync(parts + "footer");
        var stale = ReadVersion(await ReadAsync(parts + slug));
        var update = await SendAsync(Put(parts + slug, new { body = BlockTree.FromText("Current custom part"), entityVersion = stale }));
        Assert.Equal(StatusCodes.Status200OK, update.StatusCode);
        var custom = await ReadAsync(parts + slug);
        var first = new { slug = "footer", body = BlockTree.FromText("Batch footer"), entityVersion = ReadVersion(footer) };
        var second = new { slug, body = BlockTree.FromText(savedPartText), entityVersion = ReadVersion(custom) };
        Assert.NotEqual(stale.GetRawText(), second.entityVersion.GetRawText());

        var valid = Batch(first, second);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await SendAsync(valid with { User = null })).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await SendAsync(valid with { User = site.Subscriber })).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await SendAsync(valid with { Headers = cookieHeaders })).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await SendAsync(Batch(first, first))).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await SendAsync(Batch(first))).StatusCode);

        var conflict = await SendAsync(Batch(first, second with { entityVersion = stale }));
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Equal(template, await ReadAsync(templatePath));
        Assert.Equal(footer, await ReadAsync(parts + "footer"));
        Assert.Equal(custom, await ReadAsync(parts + slug));

        var saved = await SendAsync(valid);
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        using var json = JsonDocument.Parse(saved.Body);
        Assert.False(json.RootElement.TryGetProperty("template", out _));
        var snapshots = json.RootElement.GetProperty("parts");
        Assert.Equal(2, snapshots.GetPropertyCount());
        await CheckSavedPartAsync(first.slug, "Batch footer", first.entityVersion);
        await CheckSavedPartAsync(second.slug, savedPartText, second.entityVersion);
        Assert.Equal(template, await ReadAsync(templatePath));
        await CheckPartPreviewAsync();

        async Task CheckPartPreviewAsync()
        {
            const string draftText = "Unsaved part preview";
            var draft = BlockTree.FromText(draftText);
            var request = Preview(slug, draft);
            var html = ReadHtml(await SendAsync(request));
            var region = $"<div class=\"np-region np-region-{slug}\" data-region=\"{slug}\">";
            Assert.StartsWith("<aside ", html, StringComparison.Ordinal);
            Assert.Contains(region, html, StringComparison.Ordinal);
            Assert.EndsWith("</aside>", html.TrimEnd(), StringComparison.Ordinal);
            Assert.Contains(draftText, html, StringComparison.Ordinal);
            Assert.DoesNotContain(savedPartText, html, StringComparison.Ordinal);

            var savedHtml = ReadHtml(await SendAsync(Preview()));
            Assert.Contains(savedPartText, savedHtml, StringComparison.Ordinal);
            Assert.DoesNotContain(draftText, savedHtml, StringComparison.Ordinal);

            var empty = ReadHtml(await SendAsync(Preview(slug, BlockTree.Empty)));
            Assert.Contains(region + "</div>", empty, StringComparison.Ordinal);
            Assert.DoesNotContain(savedPartText, empty, StringComparison.Ordinal);

            Assert.Equal(savedHtml, ReadHtml(await SendAsync(Preview(first.slug, draft))));
            Assert.Equal(StatusCodes.Status403Forbidden, (await SendAsync(request with { User = site.Subscriber })).StatusCode);
            Assert.Equal(snapshots.GetProperty(slug).GetRawText(), await ReadAsync(parts + slug));

            TestRequest Preview(string? draftSlug = null, BlockTree? body = null)
            {
                var block = new { type = "core/template-part", attrs = new { slug, tagName = "aside" } };
                return new TestRequest("/api/v1/blocks/render")
                {
                    Method = "POST",
                    User = site.Admin,
                    Body = JsonSerializer.Serialize(draftSlug is null
                        ? (object)new { block }
                        : new { block, context = new { templatePartDraft = new { slug = draftSlug, body } } }),
                };
            }

            static string ReadHtml(TestResponse response)
            {
                Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
                using var json = JsonDocument.Parse(response.Body);
                return Assert.IsType<string>(json.RootElement.GetProperty("html").GetString());
            }
        }

        TestRequest Batch(params object[] writes) => Put(workbench + "/linked", new { parts = writes });

        TestRequest Put(string path, object body) => new(path)
        {
            Method = "PUT",
            User = site.Admin,
            Headers = headers,
            Body = JsonSerializer.Serialize(body),
        };

        Task<TestResponse> SendAsync(TestRequest request) => site.Site.SendAsync(request, ct);

        async Task<string> ReadAsync(string path, ClaimsPrincipal? user = null)
        {
            var response = await site.GetAsync(path, user ?? site.Admin, ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return response.Body;
        }

        async Task CheckPageTemplatesAsync(ClaimsPrincipal otherAdmin)
        {
            const string customTemplate = "page-no-title";
            const string choicesQuery = "?choices=true";
            const string customQuery = "&template=" + customTemplate;
            long frontId;
            long blogId;
            await using (var scope = site.Site.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
                frontId = await CreatePageAsync("静态首页", "template-front");
                blogId = await CreatePageAsync("文章页", "template-blog");
                await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveReadingAsync(new ReadingSettings
                {
                    FrontPage = FrontPageMode.Page,
                    FrontPageId = frontId,
                    PostsPageId = blogId,
                }, ct);

                async Task<long> CreatePageAsync(string title, string pageSlug)
                {
                    var savedPage = await store.SaveAsync(new ContentDraft("page")
                    {
                        Title = title,
                        Slug = pageSlug,
                        Status = ContentStatus.Published,
                        AuthorId = site.Admin.GetUserId(),
                    }, ct);
                    return Assert.IsType<Content>(savedPage.Content).Id;
                }
            }

            var frontKey = "page/" + frontId.ToString(CultureInfo.InvariantCulture);
            var frontContent = contentPath + frontKey;
            var frontPath = frontContent + choicesQuery;
            var blogPath = contentPath + "page/" + blogId.ToString(CultureInfo.InvariantCulture);
            var blog = await ReadJsonAsync(blogPath + choicesQuery);
            await CheckCanvasAsync(blog, "home", "博客首页");
            Assert.False(blog.GetProperty("canAssign").GetBoolean());
            Assert.Equal(JsonValueKind.Null, blog.GetProperty("choices").ValueKind);
            Assert.True(JsonElement.DeepEquals(blog, await ReadJsonAsync(blogPath + choicesQuery + customQuery)));

            // TT5 没有 front-page 模板，静态首页可在默认页面设计和自定义模板之间切换。
            var front = await ReadJsonAsync(frontPath);
            await CheckCanvasAsync(front, "single-page", "页面");
            Assert.True(front.GetProperty("canAssign").GetBoolean());
            var choices = front.GetProperty("choices");
            Assert.Equal(JsonValueKind.Array, choices.ValueKind);
            var fallback = Assert.Single(choices.EnumerateArray(), item => item.GetProperty("value").GetString() == "default");
            Assert.Equal("页面", fallback.GetProperty("title").GetString());
            Assert.True(JsonElement.DeepEquals(front.GetProperty("body"), fallback.GetProperty("body")));
            var customChoice = Assert.Single(choices.EnumerateArray(), item => item.GetProperty("value").GetString() == customTemplate);
            var preview = await ReadJsonAsync(frontPath + customQuery);
            await CheckCanvasAsync(preview, customTemplate, "无标题页面");
            Assert.True(preview.GetProperty("canAssign").GetBoolean());
            Assert.Equal("无标题页面", customChoice.GetProperty("title").GetString());
            Assert.True(JsonElement.DeepEquals(preview.GetProperty("body"), customChoice.GetProperty("body")));

            var pagePath = "/api/v1/content/" + frontKey;
            Assert.Equal(JsonValueKind.Null, (await ReadJsonAsync(pagePath)).GetProperty("template").ValueKind);
            await UpdatePageAsync(new { template = customTemplate }, customTemplate);
            Assert.True(JsonElement.DeepEquals(preview, await ReadJsonAsync(frontPath)));
            await UpdatePageAsync(new { title = "省略模板" }, customTemplate);
            await UpdatePageAsync(new { title = "显式保留模板", template = (string?)null }, customTemplate);
            await UpdatePageAsync(new { template = "" }, null);
            Assert.True(JsonElement.DeepEquals(front, await ReadJsonAsync(frontPath)));

            const string title = "Shared design";
            const string firstName = "custom-shared-design";
            var first = await ReadCreatedTemplateAsync(frontContent, title, firstName);
            var second = await ReadCreatedTemplateAsync(postPath, title, firstName + "-2");
            Assert.NotEqual(first.Version.GetProperty("id").GetInt64(), second.Version.GetProperty("id").GetInt64());
            Assert.True(JsonElement.DeepEquals(first.Body, second.Body));
            foreach (var type in new[] { "site-title", "site-tagline", "separator", "post-title", "post-content" })
                Assert.Contains("\"core/" + type + "\"", first.Body.GetRawText(), StringComparison.Ordinal);
            Assert.Equal(JsonValueKind.Null, (await ReadJsonAsync(pagePath)).GetProperty("template").ValueKind);
            Assert.Equal(JsonValueKind.Null, (await ReadJsonAsync("/api/v1/content/post/" + postKey)).GetProperty("template").ValueKind);

            var edited = await SendAsync(Put(first.Path, new { body = BlockTree.FromText("Edited custom design"), description = "Directory description", entityVersion = first.Version }));
            Assert.Equal(StatusCodes.Status200OK, edited.StatusCode);
            Assert.True(JsonElement.DeepEquals(second.Body, (await ReadJsonAsync(second.Path)).GetProperty("body")));
            await UpdatePageAsync(new { template = firstName }, firstName);
            Assert.Contains("Edited custom design", (await ReadJsonAsync(frontPath)).GetProperty("body").GetRawText(), StringComparison.Ordinal);
            await CheckTemplateRenameAsync(first.Path[workbench.Length..], firstName, frontPath, otherAdmin);

            var unnamed = await SendAsync(CreateTemplate(postPath, null));
            Assert.Equal(StatusCodes.Status201Created, unnamed.StatusCode);
            using var unnamedJson = JsonDocument.Parse(unnamed.Body);
            Assert.Equal("自定义模板", unnamedJson.RootElement.GetProperty("title").GetString());
            Assert.Equal(StatusCodes.Status403Forbidden, (await SendAsync(CreateTemplate(postPath, title) with { User = site.Author })).StatusCode);
            Assert.Equal(StatusCodes.Status404NotFound, (await SendAsync(CreateTemplate(contentPath + "attachment/" + postKey, title))).StatusCode);
            Assert.Equal(StatusCodes.Status404NotFound, (await SendAsync(CreateTemplate(contentPath + "post/" + long.MaxValue.ToString(CultureInfo.InvariantCulture), title))).StatusCode);
            Assert.Equal(StatusCodes.Status409Conflict, (await SendAsync(CreateTemplate(blogPath, title))).StatusCode);

            var dedicatedFront = await SendAsync(Put(workbench + "?path=templates%2Ffront-page.json&draftKind=front",
                new { body = BlockTree.FromText("Dedicated front template") }));
            Assert.Equal(StatusCodes.Status200OK, dedicatedFront.StatusCode);
            Assert.Equal(StatusCodes.Status409Conflict, (await SendAsync(CreateTemplate(frontContent, title))).StatusCode);

            TestRequest CreateTemplate(string path, string? name) => Put(path + "/templates", new { title = name }) with { Method = "POST" };

            async Task<(string Path, JsonElement Version, JsonElement Body)> ReadCreatedTemplateAsync(string path, string name, string expectedSlug)
            {
                var response = await SendAsync(CreateTemplate(path, name));
                Assert.Equal(StatusCodes.Status201Created, response.StatusCode);
                using var created = JsonDocument.Parse(response.Body);
                var query = "?path=templates%2F" + expectedSlug + ".json";
                var editUrl = "/admin/site-editor/templates/edit" + query;
                Assert.Equal(expectedSlug, created.RootElement.GetProperty("slug").GetString());
                Assert.Equal(name, created.RootElement.GetProperty("title").GetString());
                Assert.Equal(editUrl, created.RootElement.GetProperty("editUrl").GetString());
                Assert.Equal(editUrl, response.Headers.Location.ToString());
                var design = await ReadJsonAsync(workbench + query);
                var version = design.GetProperty("entityVersion");
                Assert.Equal(created.RootElement.GetProperty("id").GetInt64(), version.GetProperty("id").GetInt64());
                return (workbench + query, version, design.GetProperty("body"));
            }

            async Task UpdatePageAsync(object patch, string? expectedTemplate)
            {
                var response = await SendAsync(Put(pagePath, patch));
                Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
                Assert.Equal(expectedTemplate, (await ReadJsonAsync(pagePath)).GetProperty("template").GetString());
            }

            async Task CheckCanvasAsync(JsonElement canvas, string name, string title)
            {
                var query = "?path=templates%2F" + name + ".liquid";
                var design = await ReadJsonAsync(workbench + query);
                Assert.Equal(title, canvas.GetProperty("title").GetString());
                Assert.Equal("/admin/site-editor/templates/edit" + query, canvas.GetProperty("editUrl").GetString());
                Assert.True(JsonElement.DeepEquals(design.GetProperty("body"), canvas.GetProperty("body")));
            }
        }

        async Task CheckTemplateRenameAsync(string query, string slug, string assignedPage, ClaimsPrincipal otherAdmin)
        {
            const string renamed = "Directory design";
            const string stockQuery = "?path=templates%2Fsearch.liquid";
            const string stockOverrideQuery = "?path=templates%2Fsearch.json";
            var path = "templates/" + slug + ".json";
            var original = await ReadVisualAsync(path);
            var originalVersion = Assert.IsType<VisualEntityVersion>(original.Version);
            Assert.Equal("Directory description", original.Document.Description);
            Assert.Equal(site.Admin.GetUserId(), original.Document.AuthorId);
            Assert.NotEqual(otherAdmin.GetUserId(), original.Document.AuthorId);

            var (otherToken, otherHeaders) = Antiforgery(await site.GetAsync("/admin/site-editor/patterns?kind=parts", otherAdmin, ct));
            var rename = Put(workbench + "/title" + query, new { title = "  " + renamed + "  ", entityVersion = originalVersion }) with { User = otherAdmin };
            Assert.Equal(StatusCodes.Status401Unauthorized, (await SendAsync(rename with { User = null })).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await SendAsync(rename with { User = site.Subscriber })).StatusCode);
            Assert.Equal(StatusCodes.Status400BadRequest, (await SendAsync(rename with { Headers = otherHeaders })).StatusCode);
            otherHeaders["X-CSRF-Token"] = otherToken;
            rename = rename with { Headers = otherHeaders };
            Assert.Equal(StatusCodes.Status204NoContent, (await SendAsync(rename)).StatusCode);
            Assert.Equal(StatusCodes.Status409Conflict, (await SendAsync(rename)).StatusCode);

            // 第二位管理员改名后，原路径的正文、说明、类型和创建者保持一致。
            var current = await ReadVisualAsync(path);
            Assert.Equal(path, current.Path);
            Assert.Equal(originalVersion with { Version = originalVersion.Version + 1 }, current.Version);
            Assert.Equal(renamed, current.Document.Title);
            Assert.Equal(original.Document.Description, current.Document.Description);
            Assert.Equal(original.Document.AuthorId, current.Document.AuthorId);
            Assert.Equal(original.Document.ContentTypes.ToArray(), current.Document.ContentTypes.ToArray());
            Assert.Equal(original.Document.Body.ToJson(), current.Document.Body.ToJson());
            var canvas = await ReadJsonAsync(assignedPage);
            Assert.Equal(renamed, canvas.GetProperty("title").GetString());
            Assert.Equal("/admin/site-editor/templates/edit" + query, canvas.GetProperty("editUrl").GetString());

            var stock = await ReadJsonAsync(workbench + stockQuery);
            Assert.Equal(StatusCodes.Status404NotFound, (await SendAsync(rename with { Path = workbench + "/title" + stockQuery })).StatusCode);
            Assert.Equal(StatusCodes.Status200OK, (await SendAsync(Put(workbench + stockQuery, new { body = stock.GetProperty("body") }))).StatusCode);
            var stockOverride = await ReadJsonAsync(workbench + stockOverrideQuery);
            var renameStock = Put(workbench + "/title" + stockOverrideQuery, new { title = renamed, entityVersion = stockOverride.GetProperty("entityVersion") });
            Assert.Equal(StatusCodes.Status404NotFound, (await SendAsync(renameStock)).StatusCode);
            Assert.True(JsonElement.DeepEquals(stockOverride, await ReadJsonAsync(workbench + stockOverrideQuery)));

            async Task<VisualTemplateSnapshot> ReadVisualAsync(string template)
            {
                await using var scope = site.Site.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<IVisualTemplateStore>();
                return Assert.IsType<VisualTemplateSnapshot>(await store.OpenAsync(template, ct));
            }
        }

        async Task<ClaimsPrincipal> CreateSecondAdminAsync()
        {
            await using var scope = site.Site.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IUserDirectory>().SaveAsync(new UserDraft
            {
                UserName = "template-admin",
                Email = "template-admin@example.com",
                Roles = [CoreRoles.Administrator],
            }, AdminSite.Password, ct);
            return NetPressClaims.ForUser(Assert.IsType<User>(saved.User).Id, "template-admin");
        }

        async Task CheckTemplatePreferencesAsync(ClaimsPrincipal otherAdmin)
        {
            const string preferences = workbench + "/preferences/";
            const string theme = "?theme=twentytwentyfive";
            const string post = preferences + "post" + theme;
            const string page = preferences + "page" + theme;
            Assert.Null(await ReadPreferenceAsync(post, site.Admin));
            Assert.Equal(StatusCodes.Status204NoContent, (await SendAsync(Put(post, new { showTemplate = true }))).StatusCode);
            Assert.True(await ReadPreferenceAsync(post, site.Admin));
            Assert.Null(await ReadPreferenceAsync(page, site.Admin));
            Assert.Null(await ReadPreferenceAsync(post, otherAdmin));
            Assert.Equal(StatusCodes.Status204NoContent, (await SendAsync(Put(page, new { showTemplate = false }))).StatusCode);
            Assert.False(await ReadPreferenceAsync(page, site.Admin));
            Assert.True(await ReadPreferenceAsync(post, site.Admin));
            Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(post, site.Author, ct)).StatusCode);
            Assert.Equal(StatusCodes.Status403Forbidden, (await SendAsync(Put(post, new { showTemplate = false }) with { User = site.Author })).StatusCode);
            Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(preferences + "attachment" + theme, site.Admin, ct)).StatusCode);
            Assert.Equal(StatusCodes.Status404NotFound, (await SendAsync(Put(preferences + "post?theme=aurora", new { showTemplate = false }))).StatusCode);

            async Task<bool?> ReadPreferenceAsync(string path, ClaimsPrincipal user)
            {
                var value = (await ReadJsonAsync(path, user)).GetProperty("showTemplate");
                return value.ValueKind == JsonValueKind.Null ? null : value.GetBoolean();
            }
        }

        async Task<JsonElement> ReadJsonAsync(string path, ClaimsPrincipal? user = null)
        {
            using var json = JsonDocument.Parse(await ReadAsync(path, user));
            return json.RootElement.Clone();
        }

        async Task CheckSavedPartAsync(string name, string expectedText, JsonElement previousVersion)
        {
            var snapshot = snapshots.GetProperty(name);
            Assert.Contains(expectedText, snapshot.GetProperty("body").GetRawText(), StringComparison.Ordinal);
            Assert.NotEqual(previousVersion.GetRawText(), snapshot.GetProperty("entityVersion").GetRawText());
            Assert.Equal(snapshot.GetRawText(), await ReadAsync(parts + name));
        }

        static JsonElement ReadVersion(string snapshot)
        {
            using var json = JsonDocument.Parse(snapshot);
            return json.RootElement.GetProperty("entityVersion").Clone();
        }
    }

    /// <summary>模板部件正文、名称及导航覆盖层共享既有写入管线，并核对版本及主题边界。</summary>
    [Fact]
    public async Task 独立模板部件可编辑复制并按版本删除()
    {
        const string directory = "/admin/site-editor/patterns?kind=parts&category=header&q=Shared";
        const string prefix = "/api/v1/admin/template-workbench/parts/";
        const string tokenField = "__RequestVerificationToken";
        var ct = TestContext.Current.CancellationToken;
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], AdminSite.ThemesPath, "aurora", ct);
        var (token, headers) = Antiforgery(await site.GetAsync(directory, site.Admin, ct));
        headers["X-CSRF-Token"] = token;

        var create = await ActionAsync("create", "Shared header", "header");
        var slug = PartSlug(create);
        Assert.Equal(directory, QueryHelpers.ParseQuery(new Uri("http://localhost" + create.Headers.Location).Query)["siteEditorBack"]);
        var canvas = await site.GetAsync(create.Headers.Location.ToString(), site.Admin, ct);
        Assert.Contains("\"versioned\":true", canvas.Body, StringComparison.Ordinal);
        Assert.Contains("Shared header", canvas.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.GetAsync(prefix + slug, null, ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(prefix + slug + "/preview", site.Subscriber, ct)).StatusCode);

        var original = await ReadAsync(slug);
        Assert.Empty(original.GetProperty("body").GetProperty("blocks").EnumerateArray());
        var version = original.GetProperty("entityVersion");
        var paragraph = BlockTree.FromText("Saved through the shared part canvas");
        var saved = await site.Site.SendAsync(new TestRequest(prefix + slug)
        {
            Method = "PUT",
            User = site.Admin,
            ContentType = "application/json",
            Headers = headers,
            Body = $$"""{"body":{{paragraph.ToJson()}},"entityVersion":{{version.GetRawText()}}}""",
        }, ct);
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, (await ActionAsync("delete", "", "", slug, version)).StatusCode);
        var preview = await site.GetAsync(prefix + slug + "/preview", site.Admin, ct);
        Assert.Contains("Saved through the shared part canvas", preview.Body, StringComparison.Ordinal);
        Assert.Contains("sandbox", preview.Headers.ContentSecurityPolicy.ToString(), StringComparison.Ordinal);

        var source = await ReadAsync(slug);
        var copy = PartSlug(await ActionAsync("duplicate", "Shared copy", "footer", slug, source.GetProperty("entityVersion")));
        Assert.NotEqual(slug, copy);
        var copied = await ReadAsync(copy);
        Assert.Equal(source.GetProperty("body").GetRawText(), copied.GetProperty("body").GetRawText());
        var copyVersion = copied.GetProperty("entityVersion");
        Assert.Equal(directory, (await ActionAsync("rename", "Shared renamed", "", copy, copyVersion)).Headers.Location.ToString());
        Assert.Equal(StatusCodes.Status409Conflict, (await ActionAsync("delete", "", "", copy, copyVersion)).StatusCode);
        Assert.Equal(directory, (await ActionAsync("delete", "", "", copy, (await ReadAsync(copy)).GetProperty("entityVersion"))).Headers.Location.ToString());
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(prefix + copy, site.Admin, ct)).StatusCode);
        Assert.Equal(source.GetProperty("body").GetRawText(), (await ReadAsync(slug)).GetProperty("body").GetRawText());

        var overlay = PartSlug(await ActionAsync("create", "Shared overlay", "navigation-overlay"));
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        Assert.NotNull(await contents.FindAsync(NavigationOverlayTemplate.Type, NavigationOverlayTemplate.StorageSlug("aurora", overlay), ct));
        var foreign = await contents.SaveAsync(new ContentDraft(TemplatePartContent.Type)
        {
            Title = "Foreign part",
            Status = ContentStatus.Published,
            Slug = TemplatePartContent.StorageSlug("other-theme", "foreign"),
            Fields = new Dictionary<string, JsonElement>
            {
                [TemplatePartContent.ThemeField] = JsonSerializer.SerializeToElement("other-theme"),
                [TemplatePartContent.SlugField] = JsonSerializer.SerializeToElement("foreign"),
                [TemplatePartContent.AreaField] = JsonSerializer.SerializeToElement("header"),
            },
        }, ct);
        Assert.NotNull(foreign.Content);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(prefix + "foreign", site.Admin, ct)).StatusCode);

        Task<TestResponse> ActionAsync(string operation, string title, string area, string name = "", JsonElement? expected = null) =>
            site.FormAsync(prefix + "action", [new(tokenField, token), new("operation", operation), new("back", directory),
                new("title", title), new("area", area), new("slug", name), new("expectedId", expected?.GetProperty("id").GetRawText() ?? ""),
                new("expectedVersion", expected?.GetProperty("version").GetRawText() ?? "")], site.Admin, headers, ct);

        async Task<JsonElement> ReadAsync(string name)
        {
            var response = await site.GetAsync(prefix + name, site.Admin, ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var json = JsonDocument.Parse(response.Body);
            return json.RootElement.Clone();
        }

        static string PartSlug(TestResponse response)
        {
            Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
            var url = new Uri("http://localhost" + response.Headers.Location);
            Assert.StartsWith("/admin/site-editor/patterns/parts/", url.AbsolutePath, StringComparison.Ordinal);
            return url.Segments[^1];
        }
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

    [Theory]
    [InlineData("")]
    [InlineData("&thumbnail=true")]
    public async Task 二〇二五样板卡片和内页预览保留绑定提示和特色图占位(string previewMode)
    {
        const string preview = "/_np/pattern-preview?name=twentytwentyfive%2F";
        var ct = TestContext.Current.CancellationToken;
        var themes = Path.GetFullPath(Path.Combine(AdminSite.ThemesPath, "..", "..", "..", "themes"));
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], themes, "twentytwentyfive", ct);
        await using var scope = site.Site.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post")
        {
            Title = "Published post without an image",
            Status = ContentStatus.Published,
        }, ct);

        var binding = await site.GetAsync(preview + "binding-format" + previewMode, site.Admin, ct);
        Assert.Equal(StatusCodes.Status200OK, binding.StatusCode);
        Assert.Matches("<p[^>]*>文章形式名称</p>", binding.Body);

        var photos = await site.GetAsync(preview + "template-query-loop-photo-blog" + previewMode, site.Admin, ct);
        Assert.Equal(StatusCodes.Status200OK, photos.StatusCode);
        Assert.Contains("np-post-featured-image__placeholder", photos.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Sorry, but nothing was found.", photos.Body, StringComparison.Ordinal);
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
