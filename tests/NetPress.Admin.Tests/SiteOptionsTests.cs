using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Modules.Posts;
using NetPress.Settings;

namespace NetPress.Admin.Tests;

/// <summary>
/// 阅读 / 讨论 / 媒体 / 隐私四张设置页（41 第 3 周，照 WordPress options-reading / discussion / media / privacy.php），两条场景：
/// 设置菜单的顺序 → 没有站点设置能力的人看不到这四页 → 阅读页的当前值、保存与校验 → 讨论页的当前值、保存与校验；
/// 媒体页的当前值、保存与校验 → 隐私页的「使用此页面」与「创建新的隐私政策页面」。
/// </summary>
public sealed partial class SiteOptionsTests
{
    private const string Reading = "/admin/settings/reading";
    private const string Discussion = "/admin/settings/discussion";
    private const string Media = "/admin/settings/media";
    private const string Privacy = "/admin/settings/privacy";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 菜单顺序能力阅读页与讨论页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：设置菜单的顺序照 WordPress ——
        var menu = (await site.GetAsync(Reading, site.Admin, Ct)).Body;
        int At(string path) => menu.IndexOf("href=\"" + path + "\"", StringComparison.Ordinal);
        Assert.True(At("/admin/settings") >= 0);
        // 常规 → 撰写 → 阅读 → 讨论 → 媒体 → 固定链接 → 隐私
        Assert.True(At("/admin/settings") < At("/admin/settings/writing"));
        Assert.True(At("/admin/settings/writing") < At(Reading));
        Assert.True(At(Reading) < At(Discussion));
        Assert.True(At(Discussion) < At(Media));
        Assert.True(At(Media) < At("/admin/settings/permalinks"));
        Assert.True(At("/admin/settings/permalinks") < At(Privacy));

        // —— 步骤：没有站点设置能力的人看不到这四页 ——
        foreach (var path in new[] { Reading, Discussion, Media, Privacy })
        {
            var denied = await site.GetAsync(path, site.Editor, Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
            Assert.Contains("没有权限打开这一页", denied.Body, StringComparison.Ordinal);
        }

        // —— 步骤：阅读页的当前值、保存与校验 ——
        var (home, blog) = await PagesAsync(site);

        var page = await site.GetAsync(Reading, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">阅读设置</h1>", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"frontPage\" value=\"posts\" checked", page.Body, StringComparison.Ordinal);
        Assert.Contains("您的最新文章", page.Body, StringComparison.Ordinal);
        Assert.Matches(@"<a\b[^>]*href=""[^""]+""[^>]*>静态页面</a>", page.Body);
        Assert.Contains("（在下方选择）", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"frontPageId\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"postsPageId\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"postsPerPage\" value=\"10\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"feedItems\" value=\"20\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"feedContent\" value=\"excerpt\" checked", page.Body, StringComparison.Ordinal);
        Assert.Contains("建议搜索引擎不索引本站点", page.Body, StringComparison.Ordinal);
        Assert.Contains("并不是所有搜索引擎都会遵守这类请求。", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"discourageSearch\" checked", page.Body, StringComparison.Ordinal);
        // 下拉里是已发布的页面
        Assert.Contains($"<option value=\"{home}\">首页</option>", page.Body, StringComparison.Ordinal);
        Assert.Contains("— 选择 —", page.Body, StringComparison.Ordinal);

        var saved = await PostAsync(site, Reading, "reading",
            ("frontPage", "page"), ("frontPageId", home.ToString(Culture)), ("postsPageId", blog.ToString(Culture)),
            ("postsPerPage", "5"), ("feedItems", "30"), ("feedContent", "full"), ("discourageSearch", "on"));
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        Assert.EndsWith(Reading + "?settings-updated=true", saved.Headers.Location.ToString(), StringComparison.Ordinal);

        var reading = await ReadingAsync(site);
        Assert.Equal(FrontPageMode.Page, reading.FrontPage);
        Assert.Equal(home, reading.FrontPageId);
        Assert.Equal(blog, reading.PostsPageId);
        Assert.Equal(5, reading.PostsPerPage);
        Assert.False(reading.SearchEngineVisible);
        // Feed 那两行存进 Feeds 模块自己的键
        var feeds = await SettingAsync(site, "netpress.feeds");
        Assert.Equal(30, feeds!.Value.GetProperty("itemCount").GetInt32());
        Assert.True(feeds.Value.GetProperty("fullText").GetBoolean());

        var again = await site.GetAsync(Reading, site.Admin, Ct);
        Assert.Contains("name=\"frontPage\" value=\"page\" checked", again.Body, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{home}\" selected>首页</option>", again.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"feedContent\" value=\"full\" checked", again.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"discourageSearch\" checked", again.Body, StringComparison.Ordinal);
        Assert.Contains("设置已保存。", (await site.GetAsync(Reading + "?settings-updated=true", site.Admin, Ct)).Body, StringComparison.Ordinal);

        // 静态主页没选页面、两个下拉选了同一页、篇数越界：都回到页面，什么都不保存
        var missing = await PostAsync(site, Reading, "reading", ("frontPage", "page"), ("postsPerPage", "5"), ("feedItems", "30"));
        Assert.Equal(StatusCodes.Status200OK, missing.StatusCode);
        Assert.Contains("要选一个页面做主页。", missing.Body, StringComparison.Ordinal);

        var same = await PostAsync(site, Reading, "reading",
            ("frontPage", "page"), ("frontPageId", home.ToString(Culture)), ("postsPageId", home.ToString(Culture)), ("postsPerPage", "5"), ("feedItems", "30"));
        Assert.Contains("主页和文章页不能是同一个页面。", same.Body, StringComparison.Ordinal);

        var tooMany = await PostAsync(site, Reading, "reading",
            ("frontPage", "posts"), ("postsPerPage", "0"), ("feedItems", "999"));
        Assert.Contains("每页篇数要在 1 到 200 之间。", tooMany.Body, StringComparison.Ordinal);
        Assert.Contains("Feed 条数要在 1 到 100 之间。", tooMany.Body, StringComparison.Ordinal);
        Assert.Equal(5, (await ReadingAsync(site)).PostsPerPage);

        // 切回最新文章后，即使下拉未提交，或无脚本时提交了其他选择，原先的两个页面也应保留。
        var latest = await PostAsync(site, Reading, "reading", ("frontPage", "posts"), ("postsPerPage", "5"), ("feedItems", "30"));
        Assert.Equal(StatusCodes.Status302Found, latest.StatusCode);
        reading = await ReadingAsync(site);
        Assert.Equal(FrontPageMode.Posts, reading.FrontPage);
        Assert.Equal(home, reading.FrontPageId);
        Assert.Equal(blog, reading.PostsPageId);

        var withoutScript = await PostAsync(site, Reading, "reading", ("frontPage", "posts"),
            ("frontPageId", blog.ToString(Culture)), ("postsPageId", home.ToString(Culture)), ("postsPerPage", "5"), ("feedItems", "30"));
        Assert.Equal(StatusCodes.Status302Found, withoutScript.StatusCode);
        reading = await ReadingAsync(site);
        Assert.Equal(home, reading.FrontPageId);
        Assert.Equal(blog, reading.PostsPageId);

        // —— 步骤：讨论页的当前值、保存与校验 ——
        var discussionPage = await site.GetAsync(Discussion, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, discussionPage.StatusCode);
        foreach (var label in new[] { "默认文章设置", "其他评论设置", "发送电子邮件通知我", "在评论显示之前", "评论审核", "禁止使用的评论关键字", "头像" })
        {
            Assert.Contains(label, discussionPage.Body, StringComparison.Ordinal);
        }

        // 两份关键词的说明照 WordPress 简体中文：匹配的字段里有浏览器用户代理
        Assert.Contains("这则评论将被设为待审。每行输入一个词或 IP 地址。", discussionPage.Body, StringComparison.Ordinal);
        Assert.Contains("当评论者的内容、名称、网址、电邮、 IP 或浏览器用户代理字串中包含以下关键词，这则评论将被移入回收站。", discussionPage.Body, StringComparison.Ordinal);

        Assert.Contains("name=\"allowComments\" checked", discussionPage.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"requireNameEmail\" checked", discussionPage.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"showCommentsCookiesOptIn\" checked", discussionPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"requireLogin\" checked", discussionPage.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"threaded\" checked", discussionPage.Body, StringComparison.Ordinal);
        Assert.Matches("""<select[^>]*name="threadDepth"[^>]*>[\s\S]*?<option value="5"[^>]*selected""", discussionPage.Body);
        Assert.Matches("""<select[^>]*name="defaultPage"[^>]*>[\s\S]*?<option value="newest"[^>]*selected""", discussionPage.Body);
        Assert.DoesNotContain("name=\"autoClose\" checked", discussionPage.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"maxLinks\" value=\"2\"", discussionPage.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"moderationKeys\"", discussionPage.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"blocklist\"", discussionPage.Body, StringComparison.Ordinal);
        Assert.Contains("在每页顶部显示评论", discussionPage.Body, StringComparison.Ordinal);
        Assert.Matches("<option value=\"oldest\"[^>]*selected[^>]*>旧的</option>", discussionPage.Body);

        var discussionSaved = await PostAsync(site, Discussion, "discussion",
            ("requireLogin", "on"), ("autoClose", "on"), ("autoCloseDays", "30"),
            ("paginate", "on"), ("commentsPerPage", "20"), ("order", "newest"), ("threadDepth", "7"), ("defaultPage", "oldest"),
            ("moderateAll", "on"), ("maxLinks", "5"),
            ("moderationKeys", "赌场\n  \n贷款  \n赌场"), ("blocklist", "辣鸡"),
            ("notifyModeration", "on"), ("showAvatars", "on"));
        Assert.Equal(StatusCodes.Status302Found, discussionSaved.StatusCode);

        var discussion = await DiscussionAsync(site);
        // 没勾的复选框就是关（allowComments / requireNameEmail / approveKnown / notifyAuthor）
        Assert.False(discussion.AllowComments);
        Assert.False(discussion.RequireNameEmail);
        Assert.False(discussion.ShowCommentCookiesOptIn);
        Assert.False(discussion.ApproveKnown);
        Assert.False(discussion.NotifyAuthor);
        Assert.True(discussion.RequireLogin);
        Assert.True(discussion.NotifyModeration);
        Assert.Equal(30, discussion.AutoCloseDays);
        // 关闭嵌套保留层数，下次重新启用无需重设。
        Assert.False(discussion.Threaded);
        Assert.Equal(7, discussion.ThreadDepth);
        Assert.False(discussion.DefaultLastPage);
        Assert.True(discussion.Paginate);
        Assert.Equal(20, discussion.CommentsPerPage);
        Assert.True(discussion.NewestFirst);
        Assert.True(discussion.ModerateAll);
        Assert.Equal(5, discussion.MaxLinks);
        // 关键词按行拆、去空白、去空行、去重
        Assert.Equal(["赌场", "贷款"], discussion.ModerationKeys);
        Assert.Equal(["辣鸡"], discussion.Blocklist);

        var discussionAgain = await site.GetAsync(Discussion, site.Admin, Ct);
        Assert.DoesNotContain("name=\"showCommentsCookiesOptIn\" checked", discussionAgain.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"allowComments\" checked", discussionAgain.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"autoClose\" checked", discussionAgain.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"autoCloseDays\" value=\"30\"", discussionAgain.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"threaded\" checked", discussionAgain.Body, StringComparison.Ordinal);
        Assert.Matches("<option value=\"newest\"[^>]*selected[^>]*>新的</option>", discussionAgain.Body);
        Assert.Contains("赌场\n贷款", System.Net.WebUtility.HtmlDecode(discussionAgain.Body), StringComparison.Ordinal);

        var cookiesEnabled = await PostAsync(site, Discussion, "discussion", ("showCommentsCookiesOptIn", "on"), ("commentsPerPage", "20"), ("maxLinks", "5"), ("order", "newest"));
        Assert.Equal(StatusCodes.Status302Found, cookiesEnabled.StatusCode);
        Assert.True((await DiscussionAsync(site)).ShowCommentCookiesOptIn);
        Assert.Contains("name=\"showCommentsCookiesOptIn\" checked", (await site.GetAsync(Discussion, site.Admin, Ct)).Body, StringComparison.Ordinal);

        // 校验：嵌套层数越界，什么都不保存
        var bad = await PostAsync(site, Discussion, "discussion", ("threaded", "on"), ("threadDepth", "99"), ("commentsPerPage", "20"), ("maxLinks", "5"), ("order", "newest"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("嵌套层数要在 1 到 10 之间。", bad.Body, StringComparison.Ordinal);
        Assert.Equal(7, (await DiscussionAsync(site)).ThreadDepth);
    }

    [Fact]
    public async Task 媒体页与隐私页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：媒体页的当前值、保存与校验 ——
        var page = await site.GetAsync(Media, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("图片大小", page.Body, StringComparison.Ordinal);
        Assert.Contains("缩略图大小", page.Body, StringComparison.Ordinal);
        Assert.Contains("中等大小", page.Body, StringComparison.Ordinal);
        Assert.Contains("大尺寸", page.Body, StringComparison.Ordinal);
        Assert.Contains("文件上传", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"thumbnailWidth\" value=\"150\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"mediumWidth\" value=\"300\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"largeWidth\" value=\"1024\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"thumbnailCrop\" checked", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"organizeByDate\" checked", page.Body, StringComparison.Ordinal);
        Assert.Contains("以年—月目录形式组织上传内容", page.Body, StringComparison.Ordinal);

        var saved = await PostAsync(site, Media, "media",
            ("thumbnailWidth", "160"), ("thumbnailHeight", "160"),
            ("mediumWidth", "640"), ("mediumHeight", "640"),
            ("largeWidth", "1600"), ("largeHeight", "1600"));
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);

        var media = await MediaAsync(site);
        Assert.Equal((160, 160, 640, 640, 1600, 1600), (media.ThumbnailWidth, media.ThumbnailHeight, media.MediumWidth, media.MediumHeight, media.LargeWidth, media.LargeHeight));
        // 两个复选框没勾就是关
        Assert.False(media.ThumbnailCrop);
        Assert.False(media.OrganizeByDate);

        var again = await site.GetAsync(Media, site.Admin, Ct);
        Assert.Contains("name=\"thumbnailWidth\" value=\"160\"", again.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"organizeByDate\" checked", again.Body, StringComparison.Ordinal);

        var bad = await PostAsync(site, Media, "media", ("thumbnailWidth", "20000"), ("largeHeight", "-1"));
        Assert.Equal(StatusCodes.Status200OK, bad.StatusCode);
        Assert.Contains("尺寸要在 0 到 10000 之间。", bad.Body, StringComparison.Ordinal);
        Assert.Equal(160, (await MediaAsync(site)).ThumbnailWidth);

        // —— 步骤：隐私页选页面与新建隐私政策页 ——
        var (home, _) = await PagesAsync(site);

        var privacy = await site.GetAsync(Privacy, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, privacy.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">隐私</h1>", privacy.Body, StringComparison.Ordinal);
        Assert.Contains("<h2 class=\"np-settings__title\">隐私设置</h2>", privacy.Body, StringComparison.Ordinal);
        Assert.Contains("选择隐私政策页面", privacy.Body, StringComparison.Ordinal);
        Assert.Contains("创建新的隐私政策页面", privacy.Body, StringComparison.Ordinal);
        Assert.Contains(">使用此页面<", privacy.Body, StringComparison.Ordinal);
        Assert.Contains(">创建<", privacy.Body, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{home}\">首页</option>", privacy.Body, StringComparison.Ordinal);

        // 使用已有页面
        var used = await PostAsync(site, Privacy, "privacy", ("action", "use"), ("policyPageId", home.ToString(Culture)));
        Assert.Equal(StatusCodes.Status302Found, used.StatusCode);
        Assert.Equal(home, (await PrivacyAsync(site)).PolicyPageId);
        var chosen = await site.GetAsync(Privacy, site.Admin, Ct);
        Assert.Contains($"<option value=\"{home}\" selected>首页</option>", chosen.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/content/page/{home}\">编辑</a>", chosen.Body, StringComparison.Ordinal);

        // 新建：建一个草稿页，选中它，跳到它的编辑页（同 WordPress）
        var created = await PostAsync(site, Privacy, "privacy", ("action", "create"));
        Assert.Equal(StatusCodes.Status302Found, created.StatusCode);
        var policyId = (await PrivacyAsync(site)).PolicyPageId;
        Assert.NotNull(policyId);
        Assert.NotEqual(home, policyId);
        Assert.EndsWith($"/admin/content/page/{policyId}", created.Headers.Location.ToString(), StringComparison.Ordinal);

        await using (var scope = site.Site.CreateScope())
        {
            var policy = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(policyId.Value, Ct);
            Assert.NotNull(policy);
            Assert.Equal("隐私政策", policy.Title);
            Assert.Equal(ContentStatus.Draft, policy.Status);
            Assert.NotEmpty(policy.Body.Blocks);
        }

        // 草稿也列在下拉里（同 WordPress），并标出来
        Assert.Contains("隐私政策（草稿）", (await site.GetAsync(Privacy, site.Admin, Ct)).Body, StringComparison.Ordinal);

        // 选一个不存在的页面：回到页面报错
        var missing = await PostAsync(site, Privacy, "privacy", ("action", "use"), ("policyPageId", "987654"));
        Assert.Equal(StatusCodes.Status200OK, missing.StatusCode);
        Assert.Contains("选的页面不在了。", missing.Body, StringComparison.Ordinal);
        Assert.Equal(policyId, (await PrivacyAsync(site)).PolicyPageId);
    }

    private static System.Globalization.CultureInfo Culture => System.Globalization.CultureInfo.InvariantCulture;

    /// <summary>两个已发布页面：首页与博客。</summary>
    private static async Task<(long Home, long Blog)> PagesAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        return (await SaveAsync(contents, "首页"), await SaveAsync(contents, "博客"));

        static async Task<long> SaveAsync(IContentStore contents, string title)
        {
            var result = await contents.SaveAsync(new ContentDraft("page") { Title = title, Status = ContentStatus.Published }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Content!.Id;
        }
    }

    private static async Task<ReadingSettings> ReadingAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISiteOptions>().ReadingAsync(Ct);
    }

    private static async Task<DiscussionSettings> DiscussionAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISiteOptions>().DiscussionAsync(Ct);
    }

    private static async Task<MediaSettings> MediaAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISiteOptions>().MediaAsync(Ct);
    }

    private static async Task<PrivacySettings> PrivacyAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISiteOptions>().PrivacyAsync(Ct);
    }

    private static async Task<JsonElement?> SettingAsync(AdminSite site, string key)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISettingStore>().GetAsync(key, Ct);
    }

    /// <summary>先 GET 取防伪令牌与表单处理器名，再把字段 POST 回同一个地址。</summary>
    private static async Task<Testing.TestResponse> PostAsync(AdminSite site, string path, string handler, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        Assert.Equal(handler, HandlerPattern().Match(page.Body).Groups[1].Value);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var form = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("_handler", handler),
        };
        form.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        return await site.FormAsync(path, form, site.Admin, headers, Ct);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\" value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();
}
