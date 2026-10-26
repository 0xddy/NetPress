using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Routing;

namespace NetPress.Contents.Tests;

/// <summary>
/// 核心功能补齐第 6 周：日期归档与附件页。一条场景——路由器认 <c>/年</c>、<c>/年/月</c>、<c>/年/月/日</c>（不合法的日期不算），
/// 月份按站点时区（Asia/Shanghai）切；前台归档页标题、body class、分页地址与 404；REST 的 <c>year / month</c> 过滤；
/// 媒体有 <c>/attachment/{slug}</c> 的附件页，模板走 attachment，带文件信息与「上传至」的父内容，REST 媒体响应给 <c>link</c>。
/// </summary>
public sealed class DateArchiveAttachmentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 日期归档按站点时区切附件页按媒体slug出()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：建内容——10 月 26 日一篇、UTC 10 月 31 日 17 点一篇（站点时区已是 11 月 1 日）、9 月一篇、一篇草稿 ——
        long postId;
        long coverId;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            async Task<Content> Post(string title, string slug, DateTimeOffset at, string status = ContentStatus.Published)
            {
                var result = await contents.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, Status = status, PublishedAt = at, Body = BlockTree.FromText(title) }, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
                return result.Content!;
            }

            postId = (await Post("十月二十六", "oct-26", new DateTimeOffset(2025, 10, 26, 2, 0, 0, TimeSpan.Zero))).Id;
            _ = await Post("十一月一日", "nov-1", new DateTimeOffset(2025, 10, 31, 17, 0, 0, TimeSpan.Zero));
            _ = await Post("九月", "sep", new DateTimeOffset(2025, 9, 15, 0, 0, 0, TimeSpan.Zero));
            _ = await Post("草稿", "draft", new DateTimeOffset(2025, 10, 20, 0, 0, 0, TimeSpan.Zero), ContentStatus.Draft);

            var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            var cover = (await media.UploadAsync(new MediaUpload { FileName = "cover.png", Content = new MemoryStream(ApiClient.Pixel), Title = "cover", Alt = "封面图", Caption = "一张封面", AttachedTo = postId }, Ct)).Item!;
            coverId = cover.Id;
            Assert.Equal("cover", cover.Slug);
        }

        // —— 步骤：路由器 ——
        var router = site.Shell.Services.GetRequiredService<IPermalinkRouter>();
        Assert.Equal((RouteKind.DateArchive, 2025, (int?)null, (int?)null, 1), Route("/2025"));
        Assert.Equal((RouteKind.DateArchive, 2025, 10, null, 1), Route("/2025/10"));
        Assert.Equal((RouteKind.DateArchive, 2025, 10, 26, 3), Route("/2025/10/26/page/3"));
        // 不合法的日期不是日期归档（落到别的模式也查不到内容，最终还是 404）
        Assert.NotEqual(RouteKind.DateArchive, router.Match("/2025/13").Kind);
        Assert.NotEqual(RouteKind.DateArchive, router.Match("/2025/02/30").Kind);
        Assert.NotEqual(RouteKind.DateArchive, router.Match("/20255").Kind);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/2025/13", Ct)).StatusCode);
        Assert.Equal("/2025/10/26", router.DateArchiveFor(new DateArchive(2025, 10, 26)));
        Assert.Equal("/2025/10/page/2", router.DateArchiveFor(new DateArchive(2025, 10), 2));
        Assert.Equal("/attachment/cover", router.PermalinkFor(MediaContentType.Name, "cover"));
        var attachmentRoute = router.Match("/attachment/cover");
        Assert.Equal((RouteKind.Singular, MediaContentType.Name, "cover"), (attachmentRoute.Kind, attachmentRoute.Type, attachmentRoute.Slug));

        (RouteKind Kind, int? Year, int? Month, int? Day, int Page) Route(string path)
        {
            var route = router.Match(path);
            return (route.Kind, route.Year, route.Month, route.Day, route.Page);
        }

        // —— 步骤：前台归档页 ——
        var month = await site.SendAsync("/2025/10", Ct);
        Assert.Equal(StatusCodes.Status200OK, month.StatusCode);
        Assert.Contains("<h1 class=\"page-title\">2025年10月</h1>", month.Body, StringComparison.Ordinal);
        Assert.Contains("十月二十六", month.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("十一月一日", month.Body, StringComparison.Ordinal);   // UTC 还是 10 月 31 日，站点时区已经是 11 月
        Assert.DoesNotContain("草稿", month.Body, StringComparison.Ordinal);
        Assert.Contains("class=\"archive date month\"", month.Body, StringComparison.Ordinal);
        Assert.Contains("<title>2025年10月 · ", month.Body, StringComparison.Ordinal);

        var november = await site.SendAsync("/2025/11", Ct);
        Assert.Contains("十一月一日", november.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("十月二十六", november.Body, StringComparison.Ordinal);

        var year = await site.SendAsync("/2025", Ct);
        Assert.Contains("<h1 class=\"page-title\">2025年</h1>", year.Body, StringComparison.Ordinal);
        Assert.All(new[] { "十月二十六", "十一月一日", "九月" }, title => Assert.Contains(title, year.Body, StringComparison.Ordinal));

        var day = await site.SendAsync("/2025/10/26", Ct);
        Assert.Contains("2025年10月26日", day.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("九月", day.Body, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/2024", Ct)).StatusCode);   // 一篇都没有的日期归档是 404（同 WordPress）
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/2025/10/page/9", Ct)).StatusCode);

        // —— 步骤：REST 的年月过滤 ——
        var list = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post?year=2025&month=10", cancellationToken: Ct));
        Assert.Equal(["oct-26"], list.GetProperty("items").EnumerateArray().Select(static i => i.GetProperty("slug").GetString()));
        Assert.Equal(3, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/content/post?year=2025", cancellationToken: Ct)).GetProperty("items").GetArrayLength());

        // —— 步骤：附件页 ——
        var attachment = await site.SendAsync("/attachment/cover", Ct);
        Assert.Equal(StatusCodes.Status200OK, attachment.StatusCode);
        Assert.Contains("class=\"entry entry-attachment\"", attachment.Body, StringComparison.Ordinal);   // 选中了 attachment 模板
        Assert.Contains("class=\"singular singular-media attachment\"", attachment.Body, StringComparison.Ordinal);
        Assert.Contains("alt=\"封面图\" width=\"1\" height=\"1\"", attachment.Body, StringComparison.Ordinal);
        Assert.Contains("<figcaption>一张封面</figcaption>", attachment.Body, StringComparison.Ordinal);
        Assert.Contains("cover.png · image/png · 1 × 1", attachment.Body, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/oct-26\">返回：十月二十六</a>", attachment.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/attachment/nope", Ct)).StatusCode);

        var json = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media/{coverId}", users.Admin, cancellationToken: Ct));
        Assert.Equal("/attachment/cover", json.GetProperty("link").GetString());
        Assert.Equal(JsonValueKind.Number, json.GetProperty("attachedTo").ValueKind);
    }
}
