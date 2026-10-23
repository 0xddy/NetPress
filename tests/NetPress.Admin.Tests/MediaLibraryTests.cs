using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Endpoints;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>媒体库页（35 P10）：网格与列表两种视图、搜索与类型筛选、详情抽屉、改元数据 / 删除 / 上传的动作端点、按能力的 403。</summary>
public sealed partial class MediaLibraryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>1×1 的 PNG。</summary>
    private static byte[] Png { get; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static byte[] Pdf { get; } = Encoding.ASCII.GetBytes("%PDF-1.7\n% 一页路书\ntrailer<<>>\n%%EOF\n");

    private static byte[] Mp3 { get; } = [.. Encoding.ASCII.GetBytes("ID3"), .. new byte[64]];

    private static byte[] Mp4 { get; } = [0, 0, 0, 24, .. Encoding.ASCII.GetBytes("ftypisom"), .. new byte[48]];

    [Fact]
    public async Task 管理员看到网格与筛选()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await SeedAsync(site);
        var response = await site.GetAsync("/admin/media", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">媒体库</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>媒体库 · ", html, StringComparison.Ordinal);

        // 默认网格，四项都在，类型 · 大小
        Assert.Contains("np-media-grid", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-table", html, StringComparison.Ordinal);
        foreach (var title in new[] { "云海", "路书", "电台", "日出" })
        {
            Assert.Contains(title, html, StringComparison.Ordinal);
        }

        Assert.Contains("PNG · ", html, StringComparison.Ordinal);
        Assert.Contains("PDF · ", html, StringComparison.Ordinal);

        // 工具条：类型分段（含「文档」）、上传者下拉、搜索、视图分段；筛选是 GET 表单
        Assert.Contains("<form method=\"get\" action=\"/admin/media\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"mime\"", html, StringComparison.Ordinal);
        foreach (var label in new[] { "全部", "图片", "视频", "音频", "文档" })
        {
            Assert.Contains($"<span class=\"np-seg__item\">{label}</span>", html, StringComparison.Ordinal);
        }

        Assert.Contains("id=\"np-filter-author\" name=\"author\"", html, StringComparison.Ordinal);
        Assert.Contains("admin显示名", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-filter-q\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"view\"", html, StringComparison.Ordinal);
        // 上传入口（页头按钮打开 ?upload=1 的对话框）
        Assert.Contains("href=\"/admin/media?upload=1\"", html, StringComparison.Ordinal);
        Assert.Contains("np-pager", html, StringComparison.Ordinal);

        // 上传对话框：multipart 表单
        var dialog = await site.GetAsync("/admin/media?upload=1", site.Admin, Ct);
        Assert.Contains("enctype=\"multipart/form-data\"", dialog.Body, StringComparison.Ordinal);
        Assert.Contains("type=\"file\" name=\"file\" multiple", dialog.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"action\" value=\"upload\"", dialog.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 列表视图是表格()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await SeedAsync(site);
        var response = await site.GetAsync("/admin/media?view=list", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("pg-media__table", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-media-grid", html, StringComparison.Ordinal);
        Assert.Contains("yunhai.png", html, StringComparison.Ordinal);
        Assert.Contains("image/png", html, StringComparison.Ordinal);
        Assert.Contains("application/pdf", html, StringComparison.Ordinal);
        Assert.Contains("author显示名", html, StringComparison.Ordinal);
        foreach (var column in new[] { "标题", "类型", "大小", "上传者", "上传时间" })
        {
            Assert.Contains($">{column}</th>", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task 搜索与类型筛选各自只留下匹配的文件()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await SeedAsync(site);

        var search = await site.GetAsync("/admin/media?q=云海", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, search.StatusCode);
        Assert.Contains("云海", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("路书", search.Body, StringComparison.Ordinal);
        Assert.Contains("清除全部", search.Body, StringComparison.Ordinal);

        var images = await site.GetAsync("/admin/media?mime=image", site.Admin, Ct);
        Assert.Contains("云海", images.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("电台", images.Body, StringComparison.Ordinal);

        var docs = await site.GetAsync("/admin/media?mime=doc", site.Admin, Ct);
        Assert.Contains("路书", docs.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("云海", docs.Body, StringComparison.Ordinal);

        var audio = await site.GetAsync("/admin/media?mime=audio", site.Admin, Ct);
        Assert.Contains("电台", audio.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("日出", audio.Body, StringComparison.Ordinal);

        var none = await site.GetAsync("/admin/media?q=没有这个文件", site.Admin, Ct);
        Assert.Contains("没有匹配的文件", none.Body, StringComparison.Ordinal);
        Assert.Contains("清除筛选", none.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 详情抽屉显示字段与地址()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var response = await site.GetAsync($"/admin/media?media={seeded.Image}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("np-drawer", html, StringComparison.Ordinal);
        Assert.Contains(">文件详情</h2>", html, StringComparison.Ordinal);

        // 可编辑的三个字段挂在隐藏的更新表单上
        Assert.Contains("id=\"np-media-update\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"action\" value=\"update\"", html, StringComparison.Ordinal);
        Assert.Contains($"name=\"id\" value=\"{seeded.Image}\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"title\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"alt\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"caption\"", html, StringComparison.Ordinal);
        Assert.Contains("雨后的黄山", html, StringComparison.Ordinal);

        // 只读信息与文件地址（带复制）
        Assert.Contains("yunhai.png", html, StringComparison.Ordinal);
        Assert.Contains("image/png", html, StringComparison.Ordinal);
        Assert.Contains(">1 × 1</dd>", html, StringComparison.Ordinal);
        Assert.Contains(">上传者</dt>", html, StringComparison.Ordinal);
        Assert.Contains(">上传时间</dt>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-media-url\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-copy=\"/media/", html, StringComparison.Ordinal);

        // 删除：另一张表单 + 危险确认
        Assert.Contains($"name=\"action\" value=\"delete:{seeded.Image}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-confirm=\"可能有内容还在引用它。删除后不可恢复。\"", html, StringComparison.Ordinal);
        // 关掉抽屉是回到去掉 media 的地址
        Assert.Contains("href=\"/admin/media\"", html, StringComparison.Ordinal);

        // 不存在的 id 不开抽屉
        var missing = await site.GetAsync("/admin/media?media=99999", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, missing.StatusCode);
        Assert.DoesNotContain("np-drawer", missing.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 改标题与替代文本经动作端点生效()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var returnUrl = "/admin/media?media=" + Str(seeded.Image);
        var response = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(
                ("action", "update"),
                ("id", Str(seeded.Image)),
                ("title", "黄山雨后云海 01"),
                ("alt", "云海漫过山谷"),
                ("caption", "光明顶"),
                ("returnUrl", returnUrl),
                ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(returnUrl, response.Headers.Location.ToString());
        Assert.Equal(("success", "已保存。"), Flash(response));

        var item = await GetMediaAsync(site, seeded.Image);
        Assert.NotNull(item);
        Assert.Equal("黄山雨后云海 01", item.Title);
        Assert.Equal("云海漫过山谷", item.Alt);
        Assert.Equal("光明顶", item.Caption);

        // 标题不能为空
        var empty = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "update"), ("id", Str(seeded.Image)), ("title", " "), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("error", "标题不能为空。"), Flash(empty));
        Assert.Equal("黄山雨后云海 01", (await GetMediaAsync(site, seeded.Image))!.Title);
    }

    [Fact]
    public async Task 删除经动作端点生效()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var response = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "delete:" + Str(seeded.Doc)), ("returnUrl", "/admin/media?media=" + Str(seeded.Doc)), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        // 做完关掉抽屉
        Assert.Equal("/admin/media", response.Headers.Location.ToString());
        Assert.Equal(("success", "已删除。"), Flash(response));
        Assert.Null(await GetMediaAsync(site, seeded.Doc));
        Assert.DoesNotContain("路书", (await site.GetAsync("/admin/media", site.Admin, Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 上传多个文件进库并报结果()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var response = await site.MultipartAsync(
            MediaActionEndpoints.MediaPath,
            [("file", "cover.png", Png, "image/png"), ("file", "guide.pdf", Pdf, "application/pdf")],
            Fields(("action", "upload"), ("title", "封面"), ("alt", "一张封面"), ("returnUrl", "/admin/media?upload=1"), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        // 做完关掉上传对话框
        Assert.Equal("/admin/media", response.Headers.Location.ToString());
        Assert.Equal(("success", "已上传 2 个文件。"), Flash(response));

        var page = await QueryAsync(site, new MediaQuery());
        Assert.Equal(2, page.Total);
        Assert.Contains(page.Items, static m => m.Title == "封面" && m.MimeType == "image/png" && m.Alt == "一张封面");
        Assert.Contains(page.Items, static m => m.Title == "guide" && m.MimeType == "application/pdf");

        var list = await site.GetAsync("/admin/media", site.Admin, Ct);
        Assert.Contains("封面", list.Body, StringComparison.Ordinal);

        // 一个认不出类型：成功的照样进库，失败的带原因
        var mixed = await site.MultipartAsync(
            MediaActionEndpoints.MediaPath,
            [("file", "ok.png", Png, "image/png"), ("file", "notes.txt", Encoding.UTF8.GetBytes("只是一段文字"), "text/plain")],
            Fields(("action", "upload"), ("returnUrl", "/admin/media"), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, mixed.StatusCode);
        var flash = Flash(mixed);
        Assert.Equal("error", flash.Tone);
        Assert.StartsWith("已上传 1 个，1 个失败：notes.txt：", flash.Text, StringComparison.Ordinal);
        Assert.Equal(3, (await QueryAsync(site, new MediaQuery())).Total);

        // 一个文件都没选
        var nothing = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "upload"), ("returnUrl", "/admin/media"), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("error", "先选要上传的文件。"), Flash(nothing));
    }

    [Fact]
    public async Task 没有能力的人进不来上传也被拦住()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);

        // 订阅者：整页 403，看不到文件名
        var page = await site.GetAsync("/admin/media", site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, page.StatusCode);
        Assert.Contains("没有权限打开这一页", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("yunhai.png", page.Body, StringComparison.Ordinal);

        // 订阅者上传：动作端点自己判能力
        var (token, cookie) = await CsrfAsync(site, site.Subscriber, "/admin");
        var upload = await site.MultipartAsync(
            MediaActionEndpoints.MediaPath,
            [("file", "cover.png", Png, "image/png")],
            Fields(("action", "upload"), ("returnUrl", "/admin/media"), ("__RequestVerificationToken", token)),
            site.Subscriber,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, upload.StatusCode);
        Assert.Equal(("error", "没有权限上传文件。"), Flash(upload));
        Assert.Equal(4, (await QueryAsync(site, new MediaQuery())).Total);

        // 匿名：401
        var anonymous = await site.FormAsync(MediaActionEndpoints.MediaPath, Fields(("action", "upload")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);

        // 作者没有 edit_others：只看得到自己上传的，也没有上传者下拉
        var mine = await site.GetAsync("/admin/media", site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, mine.StatusCode);
        Assert.Contains("云海", mine.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("路书", mine.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-filter-author\"", mine.Body, StringComparison.Ordinal);

        // 作者删别人的：闪存出错，文件还在
        var (authorToken, authorCookie) = await CsrfAsync(site, site.Author);
        var forbidden = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "delete:" + Str(seeded.Doc)), ("returnUrl", "/admin/media"), ("__RequestVerificationToken", authorToken)),
            site.Author,
            Cookie(authorCookie),
            Ct);
        Assert.Equal(("error", "没有权限删除这个文件。"), Flash(forbidden));
        Assert.NotNull(await GetMediaAsync(site, seeded.Doc));
    }

    [Fact]
    public async Task 防伪令牌不对时不改并提示重试()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var response = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "update"), ("id", Str(seeded.Image)), ("title", "改掉了"), ("returnUrl", "/admin/media?media=" + Str(seeded.Image))),
            site.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(("error", "表单已过期，请重试。"), Flash(response));
        Assert.Equal("云海", (await GetMediaAsync(site, seeded.Image))!.Title);
    }

    private sealed record Seeded(long Image, long Doc, long Audio, long Video);

    /// <summary>作者上传图片；管理员上传 PDF、MP3、MP4。</summary>
    private static async Task<Seeded> SeedAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        var author = site.Author.GetUserId()!.Value;
        var admin = site.Admin.GetUserId()!.Value;
        var image = await Upload(media, "yunhai.png", Png, "image/png", "云海", author, "雨后的黄山");
        var doc = await Upload(media, "luoshu.pdf", Pdf, "application/pdf", "路书", admin);
        var audio = await Upload(media, "diantai.mp3", Mp3, "audio/mpeg", "电台", admin);
        var video = await Upload(media, "richu.mp4", Mp4, "video/mp4", "日出", admin);
        return new Seeded(image, doc, audio, video);
    }

    private static async Task<long> Upload(IMediaLibrary media, string fileName, byte[] content, string mime, string title, long authorId, string? alt = null)
    {
        using var stream = new MemoryStream(content);
        var result = await media.UploadAsync(
            new MediaUpload { FileName = fileName, Content = stream, ContentType = mime, Title = title, Alt = alt, AuthorId = authorId },
            Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Item!.Id;
    }

    private static async Task<MediaItem?> GetMediaAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().GetAsync(id, Ct);
    }

    private static async Task<MediaPage> QueryAsync(AdminSite site, MediaQuery query)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().QueryAsync(query, Ct);
    }

    /// <summary>以某个身份 GET 一个后台页取防伪令牌与 cookie（令牌绑身份）。</summary>
    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user, string path = "/admin/media")
    {
        var page = await site.GetAsync(path, user, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    private static Dictionary<string, string> Cookie(string cookie) =>
        new(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

    /// <summary>读闪存 cookie：色调与文字。</summary>
    private static (string Tone, string Text) Flash(TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    private static List<KeyValuePair<string, string>> Fields(params (string Name, string Value)[] fields) =>
        [.. fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value))];

    private static string Str(long value) => value.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
