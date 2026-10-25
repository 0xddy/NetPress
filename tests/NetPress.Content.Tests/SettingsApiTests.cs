using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Admin;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Settings;

namespace NetPress.Contents.Tests;

/// <summary>声明式设置页的 REST（35 P23 / 附录 C）：<c>GET / PUT /api/v1/settings/{key}</c>。</summary>
public sealed class SettingsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void 设置字段支持JSON属性名_内容字段仍要求小写()
    {
        var page = new AdminSettingsBuilder("acme.settings", "acme")
            .Fields(static fields => fields.Boolean("openGraph", "Open Graph"))
            .Build();
        Assert.Equal("openGraph", Assert.Single(page.Fields).Name);
        Assert.Throws<ArgumentException>(() => new AdminSettingsBuilder("acme.settings", "acme").Fields(static fields => fields.Text("bad.name", "错误")));
        var types = new ContentTypeRegistry(NullLogger<ContentTypeRegistry>.Instance);
        Assert.Throws<ArgumentException>(() => types.Add("post", static type => type.Fields(static fields => fields.Boolean("openGraph", "Open Graph"))));
    }

    [Fact]
    public async Task 读声明与缺省值_保存后按类型校验并保留没声明的属性()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        var described = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/settings/netpress.seo", users.Admin, cancellationToken: Ct));
        Assert.Equal("搜索引擎", described.GetProperty("title").GetString());
        Assert.Contains(described.GetProperty("fields").EnumerateArray(), static f => f.GetProperty("name").GetString() == "twitterSite" && f.GetProperty("type").GetString() == "text");
        Assert.True(described.GetProperty("values").GetProperty("openGraph").GetBoolean());

        // 模块自己存过的属性要保留
        await using (var scope = site.CreateScope())
        {
            using var document = JsonDocument.Parse("{\"extra\":\"keep\"}");
            await scope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync(SeoSettings.Key, document.RootElement.Clone(), null, Ct);
        }

        var saved = await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/netpress.seo", new { twitterSite = "@netpress", openGraph = false, noIndexPaged = true }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        var values = ApiClient.Json(saved).GetProperty("values");
        Assert.Equal("@netpress", values.GetProperty("twitterSite").GetString());
        Assert.False(values.GetProperty("openGraph").GetBoolean());
        Assert.Equal("keep", values.GetProperty("extra").GetString());

        await using (var scope = site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<ISettingStore>().GetAsync(SeoSettings.Key, Ct);
            var settings = stored!.Value.Deserialize<SeoSettings>(JsonSerializerOptions.Web);
            Assert.NotNull(settings);
            Assert.Equal("@netpress", settings.TwitterSite);
            Assert.True(settings.NoIndexPaged);
        }

        // 类型不对 422；没权限 403；匿名 401；不存在 404
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/netpress.seo", new { openGraph = "也许" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/settings/netpress.seo", users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/settings/netpress.seo", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/settings/nope", users.Admin, cancellationToken: Ct)).StatusCode);
    }

    [Fact]
    public async Task 常规设置的读写与校验()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string Path = "/api/v1/settings/general";

        // 要 settings:site（同 PUT /settings/site）：匿名 401、编辑 403
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Path, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Path, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", Path, new { membership = true }, users.Editor, cancellationToken: Ct)).StatusCode);

        // 没存过：六个字段都是缺省
        var defaults = ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct));
        Assert.Equal(JsonValueKind.Null, defaults.GetProperty("adminEmail").ValueKind);
        Assert.False(defaults.GetProperty("membership").GetBoolean());
        Assert.Equal("subscriber", defaults.GetProperty("defaultRole").GetString());
        Assert.Equal("yyyy年M月d日", defaults.GetProperty("dateFormat").GetString());
        Assert.Equal("tth:mm", defaults.GetProperty("timeFormat").GetString());
        Assert.Equal(1, defaults.GetProperty("weekStart").GetInt32());

        // 往返
        var saved = await ApiClient.SendAsync(
            site,
            "PUT",
            Path,
            new { adminEmail = "boss@example.com", membership = true, defaultRole = "author", dateFormat = "yyyy-MM-dd", timeFormat = "h:mm tt", weekStart = 0 },
            users.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        var body = ApiClient.Json(saved);
        Assert.Equal("boss@example.com", body.GetProperty("adminEmail").GetString());
        Assert.True(body.GetProperty("membership").GetBoolean());
        Assert.Equal("author", body.GetProperty("defaultRole").GetString());
        Assert.Equal("yyyy-MM-dd", body.GetProperty("dateFormat").GetString());
        Assert.Equal("h:mm tt", body.GetProperty("timeFormat").GetString());
        Assert.Equal(0, body.GetProperty("weekStart").GetInt32());

        // 只改给了的字段；管理员邮箱给空串就是不单独指定
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Path, new { membership = false }, users.Admin, cancellationToken: Ct)).StatusCode);
        var again = ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct));
        Assert.False(again.GetProperty("membership").GetBoolean());
        Assert.Equal("author", again.GetProperty("defaultRole").GetString());
        Assert.Equal("boss@example.com", again.GetProperty("adminEmail").GetString());
        Assert.Equal(JsonValueKind.Null, ApiClient.Json(await ApiClient.SendAsync(site, "PUT", Path, new { adminEmail = "" }, users.Admin, cancellationToken: Ct)).GetProperty("adminEmail").ValueKind);

        // 校验：角色要存在、格式串要能用、weekStart 是 0–6、邮箱要合法
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { defaultRole = "nope" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { dateFormat = "yyyy年%" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { timeFormat = " " }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { weekStart = 9 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { adminEmail = "boss(at)example.com" }, users.Admin, cancellationToken: Ct)).StatusCode);
        // 一处不对就全都不保存
        Assert.Equal("yyyy-MM-dd", ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct)).GetProperty("dateFormat").GetString());
    }

    [Fact]
    public async Task 阅读设置的读写与校验()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string Path = "/api/v1/settings/reading";
        var home = await PageAsync(site, "首页", ContentStatus.Published);
        var blog = await PageAsync(site, "博客", ContentStatus.Published);
        var draft = await PageAsync(site, "草稿页", ContentStatus.Draft);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Path, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Path, users.Editor, cancellationToken: Ct)).StatusCode);

        var defaults = ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct));
        Assert.Equal("posts", defaults.GetProperty("frontPage").GetString());
        Assert.Equal(JsonValueKind.Null, defaults.GetProperty("frontPageId").ValueKind);
        Assert.Equal(10, defaults.GetProperty("postsPerPage").GetInt32());
        Assert.True(defaults.GetProperty("searchEngineVisible").GetBoolean());

        var saved = ApiClient.Json(await ApiClient.SendAsync(
            site,
            "PUT",
            Path,
            new { frontPage = "page", frontPageId = home, postsPageId = blog, postsPerPage = 5, searchEngineVisible = false },
            users.Admin,
            cancellationToken: Ct));
        Assert.Equal("page", saved.GetProperty("frontPage").GetString());
        Assert.Equal(home, saved.GetProperty("frontPageId").GetInt64());
        Assert.Equal(blog, saved.GetProperty("postsPageId").GetInt64());
        Assert.Equal(5, saved.GetProperty("postsPerPage").GetInt32());
        Assert.False(saved.GetProperty("searchEngineVisible").GetBoolean());

        // 只改给了的字段
        Assert.Equal(5, ApiClient.Json(await ApiClient.SendAsync(site, "PUT", Path, new { searchEngineVisible = true }, users.Admin, cancellationToken: Ct)).GetProperty("postsPerPage").GetInt32());

        // 校验：frontPage 只能是两种、静态主页要给页面、页面要已发布、两个下拉不能同一个、篇数 1–200
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { frontPage = "nope" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { frontPageId = draft }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { postsPageId = home }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { postsPerPage = 0 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { frontPage = "page", frontPageId = 0 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(5, ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct)).GetProperty("postsPerPage").GetInt32());
    }

    [Fact]
    public async Task 讨论设置的读写与校验()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string Path = "/api/v1/settings/discussion";

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Path, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", Path, new { paginate = true }, users.Editor, cancellationToken: Ct)).StatusCode);

        var defaults = ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct));
        Assert.True(defaults.GetProperty("allowComments").GetBoolean());
        Assert.True(defaults.GetProperty("requireNameEmail").GetBoolean());
        Assert.Equal(5, defaults.GetProperty("threadDepth").GetInt32());
        Assert.Equal(2, defaults.GetProperty("maxLinks").GetInt32());
        Assert.Empty(defaults.GetProperty("moderationKeys").EnumerateArray());

        var saved = ApiClient.Json(await ApiClient.SendAsync(
            site,
            "PUT",
            Path,
            new
            {
                allowComments = false,
                requireLogin = true,
                autoCloseDays = 30,
                threadDepth = 3,
                paginate = true,
                commentsPerPage = 20,
                newestFirst = true,
                moderateAll = true,
                maxLinks = 0,
                moderationKeys = new[] { "赌场", " 贷款 ", "", "赌场" },
                blocklist = new[] { "辣鸡" },
                showAvatars = false,
                notifyModeration = false,
            },
            users.Admin,
            cancellationToken: Ct));
        Assert.False(saved.GetProperty("allowComments").GetBoolean());
        Assert.True(saved.GetProperty("requireLogin").GetBoolean());
        Assert.Equal(30, saved.GetProperty("autoCloseDays").GetInt32());
        Assert.Equal(3, saved.GetProperty("threadDepth").GetInt32());
        Assert.Equal(20, saved.GetProperty("commentsPerPage").GetInt32());
        Assert.Equal(0, saved.GetProperty("maxLinks").GetInt32());
        // 关键词去空白、去空、去重
        Assert.Equal(["赌场", "贷款"], saved.GetProperty("moderationKeys").EnumerateArray().Select(static k => k.GetString()));
        Assert.Equal(["辣鸡"], saved.GetProperty("blocklist").EnumerateArray().Select(static k => k.GetString()));
        // 没给的字段不动
        Assert.True(ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct)).GetProperty("approveKnown").GetBoolean());

        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { threadDepth = 0 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { threadDepth = 11 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { commentsPerPage = 0 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { autoCloseDays = -1 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { maxLinks = -1 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(3, ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct)).GetProperty("threadDepth").GetInt32());
    }

    [Fact]
    public async Task 媒体设置的读写与校验()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string Path = "/api/v1/settings/media";

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Path, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Path, users.Author, cancellationToken: Ct)).StatusCode);

        var defaults = ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct));
        Assert.Equal(150, defaults.GetProperty("thumbnailWidth").GetInt32());
        Assert.True(defaults.GetProperty("thumbnailCrop").GetBoolean());
        Assert.Equal(1024, defaults.GetProperty("largeWidth").GetInt32());
        Assert.True(defaults.GetProperty("organizeByDate").GetBoolean());

        var saved = ApiClient.Json(await ApiClient.SendAsync(
            site,
            "PUT",
            Path,
            new { thumbnailWidth = 160, thumbnailHeight = 160, thumbnailCrop = false, mediumWidth = 640, largeWidth = 1600, organizeByDate = false },
            users.Admin,
            cancellationToken: Ct));
        Assert.Equal(160, saved.GetProperty("thumbnailWidth").GetInt32());
        Assert.False(saved.GetProperty("thumbnailCrop").GetBoolean());
        Assert.Equal(640, saved.GetProperty("mediumWidth").GetInt32());
        // 没给的不动
        Assert.Equal(300, saved.GetProperty("mediumHeight").GetInt32());
        Assert.False(saved.GetProperty("organizeByDate").GetBoolean());

        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { thumbnailWidth = 20000 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { largeHeight = -1 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(160, ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct)).GetProperty("thumbnailWidth").GetInt32());
    }

    [Fact]
    public async Task 隐私设置的读写与校验()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string Path = "/api/v1/settings/privacy";
        var policy = await PageAsync(site, "隐私政策", ContentStatus.Draft);
        var post = (await site.Content.SaveAsync(new ContentDraft("post") { Title = "不是页面", Status = ContentStatus.Published }, Ct)).Content!.Id;

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Path, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Path, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(JsonValueKind.Null, ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct)).GetProperty("policyPageId").ValueKind);

        // 草稿页也能选（同 WordPress）
        Assert.Equal(policy, ApiClient.Json(await ApiClient.SendAsync(site, "PUT", Path, new { policyPageId = policy }, users.Admin, cancellationToken: Ct)).GetProperty("policyPageId").GetInt64());
        Assert.Equal(policy, ApiClient.Json(await ApiClient.GetAsync(site, Path, users.Admin, cancellationToken: Ct)).GetProperty("policyPageId").GetInt64());

        // 不是页面、不存在都 400；0 表示不设
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { policyPageId = post }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Path, new { policyPageId = 987654 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(JsonValueKind.Null, ApiClient.Json(await ApiClient.SendAsync(site, "PUT", Path, new { policyPageId = 0 }, users.Admin, cancellationToken: Ct)).GetProperty("policyPageId").ValueKind);
    }

    private static async Task<long> PageAsync(Testing.TestSite site, string title, string status)
    {
        var result = await site.Content.SaveAsync(new ContentDraft("page") { Title = title, Status = status }, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!.Id;
    }
}
