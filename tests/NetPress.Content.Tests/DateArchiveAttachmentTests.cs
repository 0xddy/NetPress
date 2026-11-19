using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Routing;
using NetPress.Settings;

namespace NetPress.Contents.Tests;

/// <summary>
/// 核心功能补齐第 6 周：日期归档与附件页。一条场景——路由器认 <c>/年</c>、<c>/年/月</c>、<c>/年/月/日</c>（不合法的日期不算），
/// 月份按站点时区（Asia/Shanghai）切；前台归档页标题、body class、分页地址与 404；REST 的 <c>year / month</c> 过滤；
/// 附件页按 slug 或 ID 路由，关闭时跳到原文件，启用时用 attachment 模板显示文件信息和已发表父内容，私有父内容需授权。
/// REST 媒体响应给 <c>link</c>，已有站点缺少附件页设置时继续显示附件页。
/// </summary>
public sealed class DateArchiveAttachmentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 日期归档按站点时区切附件页按媒体slug出()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], install: false, cancellationToken: Ct);
        var installed = await ApiClient.SendAsync(site, "POST", "/api/v1/setup", new
        {
            name = "日期归档和附件",
            url = "http://localhost",
            locale = "zh-CN",
            timeZone = "Asia/Shanghai",
            userName = "installer",
            email = "installer@example.com",
            password = TestUsers.Password,
        }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, installed.StatusCode);
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：建内容——三篇公开文章、一篇草稿、一篇私密文章，以及分别挂到公开和私密文章的附件 ——
        MediaItem cover;
        MediaItem privateCover;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            async Task<Content> Post(string title, string slug, DateTimeOffset at, string status = ContentStatus.Published)
            {
                var result = await contents.SaveAsync(new ContentDraft("post") { Title = title, Slug = slug, Status = status, PublishedAt = at, Body = BlockTree.FromText(title) }, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
                return result.Content!;
            }

            var post = await Post("十月二十六", "oct-26", new DateTimeOffset(2025, 10, 26, 2, 0, 0, TimeSpan.Zero));
            _ = await Post("十一月一日", "nov-1", new DateTimeOffset(2025, 10, 31, 17, 0, 0, TimeSpan.Zero));
            _ = await Post("九月", "sep", new DateTimeOffset(2025, 9, 15, 0, 0, 0, TimeSpan.Zero));
            _ = await Post("草稿", "draft", new DateTimeOffset(2025, 10, 20, 0, 0, 0, TimeSpan.Zero), ContentStatus.Draft);
            var privatePost = await Post("私密文章", "private-post", new DateTimeOffset(2025, 10, 22, 0, 0, 0, TimeSpan.Zero), ContentStatus.Private);

            var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            cover = (await media.UploadAsync(new MediaUpload { FileName = "cover.png", Content = new MemoryStream(ApiClient.Pixel), Title = "cover", Alt = "封面图", Caption = "一张封面", AttachedTo = post.Id }, Ct)).Item!;
            privateCover = (await media.UploadAsync(new MediaUpload { FileName = "private-cover.png", Content = new MemoryStream(ApiClient.Pixel), AttachedTo = privatePost.Id }, Ct)).Item!;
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

        // —— 步骤：新装站关闭附件页，公开附件的两种地址都跳到原文件 ——
        const string MediaSettingsPath = "/api/v1/settings/media";
        var defaults = await ApiClient.GetAsync(site, MediaSettingsPath, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, defaults.StatusCode);
        Assert.False(ApiClient.Json(defaults).GetProperty("attachmentPagesEnabled").GetBoolean());

        (string Public, string Private)[] attachmentPaths =
        [
            ("/attachment/cover", $"/attachment/{privateCover.Slug}"),
            ($"/?attachment_id={cover.Id}", $"/?attachment_id={privateCover.Id}"),
        ];
        foreach (var (publicPath, privatePath) in attachmentPaths)
        {
            var redirect = await site.SendAsync(publicPath, Ct);
            Assert.Equal(StatusCodes.Status301MovedPermanently, redirect.StatusCode);
            Assert.Equal(cover.Url, redirect.Headers.Location.ToString());

            await AssertPrivateAttachmentHiddenAsync(privatePath);
            var authorized = await site.SendAsync(privatePath, users.Admin, Ct);
            Assert.Equal(StatusCodes.Status301MovedPermanently, authorized.StatusCode);
            Assert.Equal(privateCover.Url, authorized.Headers.Location.ToString());
        }

        // 内存站点只运行 Shell 请求管线，从媒体存储验证跳转目标及原件内容。
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
            Assert.Equal(cover.Url, store.PublicUrl(cover.Path));
            Assert.Equal("image/png", cover.MimeType);
            await using var original = await store.OpenReadAsync(cover.Path, Ct);
            Assert.NotNull(original);
            using var buffer = new MemoryStream();
            await original.CopyToAsync(buffer, Ct);
            Assert.Equal(ApiClient.Pixel, buffer.ToArray());
        }

        // —— 步骤：通过媒体设置启用附件页，按 slug 和 ID 渲染同一附件模板 ——
        var enabled = await ApiClient.SendAsync(site, "PUT", MediaSettingsPath, new { attachmentPagesEnabled = true }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, enabled.StatusCode);
        Assert.True(ApiClient.Json(enabled).GetProperty("attachmentPagesEnabled").GetBoolean());
        foreach (var (publicPath, privatePath) in attachmentPaths)
        {
            var attachment = await site.SendAsync(publicPath, Ct);
            Assert.Equal(StatusCodes.Status200OK, attachment.StatusCode);
            Assert.StartsWith("text/html", attachment.Headers.ContentType.ToString(), StringComparison.Ordinal);
            Assert.Contains("class=\"entry entry-attachment\"", attachment.Body, StringComparison.Ordinal);   // 选中了 attachment 模板
            Assert.Contains("class=\"singular singular-media attachment\"", attachment.Body, StringComparison.Ordinal);
            Assert.Contains("alt=\"封面图\" width=\"1\" height=\"1\"", attachment.Body, StringComparison.Ordinal);
            Assert.Contains("<figcaption>一张封面</figcaption>", attachment.Body, StringComparison.Ordinal);
            Assert.Contains("cover.png · image/png · 1 × 1", attachment.Body, StringComparison.Ordinal);
            Assert.Contains("<a href=\"/oct-26\">返回：十月二十六</a>", attachment.Body, StringComparison.Ordinal);

            await AssertPrivateAttachmentHiddenAsync(privatePath);
            var authorized = await site.SendAsync(privatePath, users.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, authorized.StatusCode);
            Assert.Contains("class=\"entry entry-attachment\"", authorized.Body, StringComparison.Ordinal);
        }
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/attachment/nope", Ct)).StatusCode);

        var json = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media/{cover.Id}", users.Admin, cancellationToken: Ct));
        Assert.Equal("/attachment/cover", json.GetProperty("link").GetString());
        Assert.Equal(JsonValueKind.Number, json.GetProperty("attachedTo").ValueKind);

        // —— 步骤：已有站点的旧媒体设置没有附件页字段时，附件页继续可访问 ——
        await using (var scope = site.CreateScope())
        {
            using var legacy = JsonDocument.Parse("""{"thumbnailWidth":120}""");
            await scope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync(MediaSettings.Key, legacy.RootElement, cancellationToken: Ct);
        }

        var legacyMedia = ApiClient.Json(await ApiClient.GetAsync(site, MediaSettingsPath, users.Admin, cancellationToken: Ct));
        Assert.Equal(120, legacyMedia.GetProperty("thumbnailWidth").GetInt32());
        Assert.True(legacyMedia.GetProperty("attachmentPagesEnabled").GetBoolean());
        var legacyAttachment = await site.SendAsync("/attachment/cover", Ct);
        Assert.Equal(StatusCodes.Status200OK, legacyAttachment.StatusCode);
        Assert.Contains("class=\"entry entry-attachment\"", legacyAttachment.Body, StringComparison.Ordinal);

        async Task AssertPrivateAttachmentHiddenAsync(string path)
        {
            var anonymous = await site.SendAsync(path, Ct);
            Assert.Equal(StatusCodes.Status404NotFound, anonymous.StatusCode);
            Assert.Empty(anonymous.Headers.Location.ToString());
        }
    }
}
