using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Admin;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Settings;

namespace NetPress.Contents.Tests;

/// <summary>声明式设置页的 REST（35 P23 / 附录 C）：<c>GET / PUT /api/v1/settings/{key}</c>——模块声明的设置页，以及常规 / 阅读 / 讨论 / 媒体 / 隐私五组内置设置的权限、缺省、往返与校验。</summary>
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
    public async Task 声明式设置与五组内置设置的权限缺省往返与校验()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：读声明与缺省值，保存后按类型校验并保留没声明的属性 ——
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

        var savedSeo = await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/netpress.seo", new { twitterSite = "@netpress", openGraph = false, noIndexPaged = true }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, savedSeo.StatusCode);
        var values = ApiClient.Json(savedSeo).GetProperty("values");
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

        // —— 步骤：常规设置的读写与校验 ——
        const string General = "/api/v1/settings/general";

        // 要 settings:site（同 PUT /settings/site）：匿名 401、编辑 403
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, General, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, General, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", General, new { membership = true }, users.Editor, cancellationToken: Ct)).StatusCode);

        // 没存过：六个字段都是缺省
        var generalDefaults = ApiClient.Json(await ApiClient.GetAsync(site, General, users.Admin, cancellationToken: Ct));
        Assert.Equal(JsonValueKind.Null, generalDefaults.GetProperty("adminEmail").ValueKind);
        Assert.False(generalDefaults.GetProperty("membership").GetBoolean());
        Assert.Equal("subscriber", generalDefaults.GetProperty("defaultRole").GetString());
        Assert.Equal("yyyy年M月d日", generalDefaults.GetProperty("dateFormat").GetString());
        Assert.Equal("tth:mm", generalDefaults.GetProperty("timeFormat").GetString());
        Assert.Equal(1, generalDefaults.GetProperty("weekStart").GetInt32());
        const string SiteSettings = "/api/v1/settings/site";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", SiteSettings, new { locale = "en-US" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal("MMMM d, yyyy", ApiClient.Json(await ApiClient.GetAsync(site, General, users.Admin, cancellationToken: Ct)).GetProperty("dateFormat").GetString());

        // 往返
        var savedGeneral = await ApiClient.SendAsync(
            site,
            "PUT",
            General,
            new { adminEmail = "boss@example.com", membership = true, defaultRole = "author", dateFormat = "yyyy-MM-dd", timeFormat = "h:mm tt", weekStart = 0 },
            users.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, savedGeneral.StatusCode);
        var general = ApiClient.Json(savedGeneral);
        Assert.Equal("boss@example.com", general.GetProperty("adminEmail").GetString());
        Assert.True(general.GetProperty("membership").GetBoolean());
        Assert.Equal("author", general.GetProperty("defaultRole").GetString());
        Assert.Equal("yyyy-MM-dd", general.GetProperty("dateFormat").GetString());
        Assert.Equal("h:mm tt", general.GetProperty("timeFormat").GetString());
        Assert.Equal(0, general.GetProperty("weekStart").GetInt32());
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", SiteSettings, new { locale = "zh-CN" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal("yyyy-MM-dd", ApiClient.Json(await ApiClient.GetAsync(site, General, users.Admin, cancellationToken: Ct)).GetProperty("dateFormat").GetString());

        // 只改给了的字段；管理员邮箱给空串就是不单独指定
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", General, new { membership = false }, users.Admin, cancellationToken: Ct)).StatusCode);
        var generalAgain = ApiClient.Json(await ApiClient.GetAsync(site, General, users.Admin, cancellationToken: Ct));
        Assert.False(generalAgain.GetProperty("membership").GetBoolean());
        Assert.Equal("author", generalAgain.GetProperty("defaultRole").GetString());
        Assert.Equal("boss@example.com", generalAgain.GetProperty("adminEmail").GetString());
        Assert.Equal(JsonValueKind.Null, ApiClient.Json(await ApiClient.SendAsync(site, "PUT", General, new { adminEmail = "" }, users.Admin, cancellationToken: Ct)).GetProperty("adminEmail").ValueKind);

        // 校验：角色要存在、格式串要能用、weekStart 是 0–6、邮箱要合法
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", General, new { defaultRole = "nope" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", General, new { dateFormat = "yyyy年%" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", General, new { timeFormat = " " }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", General, new { weekStart = 9 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", General, new { adminEmail = "boss(at)example.com" }, users.Admin, cancellationToken: Ct)).StatusCode);
        // 一处不对就全都不保存
        Assert.Equal("yyyy-MM-dd", ApiClient.Json(await ApiClient.GetAsync(site, General, users.Admin, cancellationToken: Ct)).GetProperty("dateFormat").GetString());

        // —— 步骤：阅读设置的读写与校验 ——
        const string Reading = "/api/v1/settings/reading";
        var home = await PageAsync(site, "首页", ContentStatus.Published);
        var blog = await PageAsync(site, "博客", ContentStatus.Published);
        var draft = await PageAsync(site, "草稿页", ContentStatus.Draft);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Reading, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Reading, users.Editor, cancellationToken: Ct)).StatusCode);

        var readingDefaults = ApiClient.Json(await ApiClient.GetAsync(site, Reading, users.Admin, cancellationToken: Ct));
        Assert.Equal("posts", readingDefaults.GetProperty("frontPage").GetString());
        Assert.Equal(JsonValueKind.Null, readingDefaults.GetProperty("frontPageId").ValueKind);
        Assert.Equal(10, readingDefaults.GetProperty("postsPerPage").GetInt32());
        Assert.True(readingDefaults.GetProperty("searchEngineVisible").GetBoolean());

        var savedReading = ApiClient.Json(await ApiClient.SendAsync(
            site,
            "PUT",
            Reading,
            new { frontPage = "page", frontPageId = home, postsPageId = blog, postsPerPage = 5, searchEngineVisible = false },
            users.Admin,
            cancellationToken: Ct));
        Assert.Equal("page", savedReading.GetProperty("frontPage").GetString());
        Assert.Equal(home, savedReading.GetProperty("frontPageId").GetInt64());
        Assert.Equal(blog, savedReading.GetProperty("postsPageId").GetInt64());
        Assert.Equal(5, savedReading.GetProperty("postsPerPage").GetInt32());
        Assert.False(savedReading.GetProperty("searchEngineVisible").GetBoolean());

        // 只改给了的字段
        Assert.Equal(5, ApiClient.Json(await ApiClient.SendAsync(site, "PUT", Reading, new { searchEngineVisible = true }, users.Admin, cancellationToken: Ct)).GetProperty("postsPerPage").GetInt32());

        // 校验：frontPage 只能是两种、静态主页要给页面、页面要已发布、两个下拉不能同一个、篇数 1–200
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Reading, new { frontPage = "nope" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Reading, new { frontPageId = draft }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Reading, new { postsPageId = home }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Reading, new { postsPerPage = 0 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Reading, new { frontPage = "page", frontPageId = 0 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(5, ApiClient.Json(await ApiClient.GetAsync(site, Reading, users.Admin, cancellationToken: Ct)).GetProperty("postsPerPage").GetInt32());

        // —— 步骤：讨论设置的读写与校验 ——
        const string Discussion = "/api/v1/settings/discussion";

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Discussion, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", Discussion, new { paginate = true }, users.Editor, cancellationToken: Ct)).StatusCode);

        var discussionDefaults = ApiClient.Json(await ApiClient.GetAsync(site, Discussion, users.Admin, cancellationToken: Ct));
        Assert.True(discussionDefaults.GetProperty("allowComments").GetBoolean());
        Assert.True(discussionDefaults.GetProperty("requireNameEmail").GetBoolean());
        Assert.Equal(5, discussionDefaults.GetProperty("threadDepth").GetInt32());
        Assert.Equal(2, discussionDefaults.GetProperty("maxLinks").GetInt32());
        Assert.Empty(discussionDefaults.GetProperty("moderationKeys").EnumerateArray());
        Assert.Equal("G", discussionDefaults.GetProperty("avatarRating").GetString());
        Assert.Equal("mystery", discussionDefaults.GetProperty("avatarDefault").GetString());

        var savedDiscussion = ApiClient.Json(await ApiClient.SendAsync(
            site,
            "PUT",
            Discussion,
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
                avatarRating = "PG",
                avatarDefault = "retro",
                notifyModeration = false,
            },
            users.Admin,
            cancellationToken: Ct));
        Assert.False(savedDiscussion.GetProperty("allowComments").GetBoolean());
        Assert.True(savedDiscussion.GetProperty("requireLogin").GetBoolean());
        Assert.Equal(30, savedDiscussion.GetProperty("autoCloseDays").GetInt32());
        Assert.Equal(3, savedDiscussion.GetProperty("threadDepth").GetInt32());
        Assert.Equal(20, savedDiscussion.GetProperty("commentsPerPage").GetInt32());
        Assert.Equal(0, savedDiscussion.GetProperty("maxLinks").GetInt32());
        // 关键词去空白、去空、去重
        Assert.Equal(["赌场", "贷款"], savedDiscussion.GetProperty("moderationKeys").EnumerateArray().Select(static k => k.GetString()));
        Assert.Equal(["辣鸡"], savedDiscussion.GetProperty("blocklist").EnumerateArray().Select(static k => k.GetString()));
        Assert.Equal("PG", savedDiscussion.GetProperty("avatarRating").GetString());
        Assert.Equal("retro", savedDiscussion.GetProperty("avatarDefault").GetString());
        // 没给的字段不动
        Assert.True(ApiClient.Json(await ApiClient.GetAsync(site, Discussion, users.Admin, cancellationToken: Ct)).GetProperty("approveKnown").GetBoolean());

        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Discussion, new { threadDepth = 0 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Discussion, new { threadDepth = 11 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Discussion, new { commentsPerPage = 0 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Discussion, new { autoCloseDays = -1 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Discussion, new { maxLinks = -1 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Discussion, new { avatarRating = "bad" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Discussion, new { avatarDefault = "https://example.invalid/avatar" }, users.Admin, cancellationToken: Ct)).StatusCode);
        var reopenedDiscussion = ApiClient.Json(await ApiClient.GetAsync(site, Discussion, users.Admin, cancellationToken: Ct));
        Assert.Equal(3, reopenedDiscussion.GetProperty("threadDepth").GetInt32());
        Assert.Equal("PG", reopenedDiscussion.GetProperty("avatarRating").GetString());
        Assert.Equal("retro", reopenedDiscussion.GetProperty("avatarDefault").GetString());

        // —— 步骤：媒体设置的读写与校验 ——
        const string Media = "/api/v1/settings/media";

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Media, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Media, users.Author, cancellationToken: Ct)).StatusCode);

        var mediaDefaults = ApiClient.Json(await ApiClient.GetAsync(site, Media, users.Admin, cancellationToken: Ct));
        Assert.Equal(150, mediaDefaults.GetProperty("thumbnailWidth").GetInt32());
        Assert.True(mediaDefaults.GetProperty("thumbnailCrop").GetBoolean());
        Assert.Equal(1024, mediaDefaults.GetProperty("largeWidth").GetInt32());
        Assert.True(mediaDefaults.GetProperty("organizeByDate").GetBoolean());

        var savedMedia = ApiClient.Json(await ApiClient.SendAsync(
            site,
            "PUT",
            Media,
            new { thumbnailWidth = 160, thumbnailHeight = 160, thumbnailCrop = false, mediumWidth = 640, largeWidth = 1600, organizeByDate = false },
            users.Admin,
            cancellationToken: Ct));
        Assert.Equal(160, savedMedia.GetProperty("thumbnailWidth").GetInt32());
        Assert.False(savedMedia.GetProperty("thumbnailCrop").GetBoolean());
        Assert.Equal(640, savedMedia.GetProperty("mediumWidth").GetInt32());
        // 没给的不动
        Assert.Equal(300, savedMedia.GetProperty("mediumHeight").GetInt32());
        Assert.False(savedMedia.GetProperty("organizeByDate").GetBoolean());

        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Media, new { thumbnailWidth = 20000 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Media, new { largeHeight = -1 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(160, ApiClient.Json(await ApiClient.GetAsync(site, Media, users.Admin, cancellationToken: Ct)).GetProperty("thumbnailWidth").GetInt32());

        // —— 步骤：隐私设置的读写与校验 ——
        const string Privacy = "/api/v1/settings/privacy";
        var policy = await PageAsync(site, "隐私政策", ContentStatus.Draft);
        var post = (await site.Content.SaveAsync(new ContentDraft("post") { Title = "不是页面", Status = ContentStatus.Published }, Ct)).Content!.Id;

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, Privacy, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Privacy, users.Editor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(JsonValueKind.Null, ApiClient.Json(await ApiClient.GetAsync(site, Privacy, users.Admin, cancellationToken: Ct)).GetProperty("policyPageId").ValueKind);

        // 草稿页也能选（同 WordPress）
        Assert.Equal(policy, ApiClient.Json(await ApiClient.SendAsync(site, "PUT", Privacy, new { policyPageId = policy }, users.Admin, cancellationToken: Ct)).GetProperty("policyPageId").GetInt64());
        Assert.Equal(policy, ApiClient.Json(await ApiClient.GetAsync(site, Privacy, users.Admin, cancellationToken: Ct)).GetProperty("policyPageId").GetInt64());

        // 不是页面、不存在都 400；0 表示不设
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Privacy, new { policyPageId = post }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Privacy, new { policyPageId = 987654 }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(JsonValueKind.Null, ApiClient.Json(await ApiClient.SendAsync(site, "PUT", Privacy, new { policyPageId = 0 }, users.Admin, cancellationToken: Ct)).GetProperty("policyPageId").ValueKind);
    }

    private static async Task<long> PageAsync(Testing.TestSite site, string title, string status)
    {
        var result = await site.Content.SaveAsync(new ContentDraft("page") { Title = title, Status = status }, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!.Id;
    }
}
