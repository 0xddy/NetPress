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

/// <summary>媒体库页（照 WordPress upload.php / media-new.php）：网格与列表两种视图、搜索与类型筛选、批量选择、附件详情、改元数据 / 删除 / 批量删除 / 上传的动作端点、按能力的 403。</summary>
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

        // 默认网格：四项都是链向附件详情的方块，文件（非图片）底部写文件名
        Assert.Contains("np-media-grid", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-table", html, StringComparison.Ordinal);
        foreach (var title in new[] { "云海", "路书", "电台", "日出" })
        {
            Assert.Contains(title, html, StringComparison.Ordinal);
        }

        Assert.Contains("class=\"np-media-tile\" href=\"/admin/media?media=", html, StringComparison.Ordinal);
        Assert.Contains(">luoshu.pdf</span>", html, StringComparison.Ordinal);

        // 筛选条：视图切换（列表 / 网格）、「所有多媒体项目」下拉（含「文档」「我的」）、「批量选择」、搜索；筛选是 GET 表单
        Assert.Contains("<form method=\"get\" action=\"/admin/media\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/media?mode=list\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"mime\"", html, StringComparison.Ordinal);
        foreach (var label in new[] { "所有多媒体项目", "图片", "音频", "视频", "文档", "我的" })
        {
            Assert.Contains($">{label}</option>", html, StringComparison.Ordinal);
        }

        Assert.Contains(">批量选择</a>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-filter-q\"", html, StringComparison.Ordinal);
        Assert.Contains(">搜索媒体</label>", html, StringComparison.Ordinal);
        // 「添加媒体文件」打开 ?upload=1 的上传页
        Assert.Contains("href=\"/admin/media?upload=1\"", html, StringComparison.Ordinal);
        Assert.Contains(">添加媒体文件</a>", html, StringComparison.Ordinal);

        // 有脚本时的网格（WordPress 7.1 的媒体网格）：「添加媒体文件」在网格上方开合上传区，拖文件进窗口时的蒙层，
        // 网格记着页码供往下滚动取下一页（一页 80 项，同 WordPress）；「批量选择」旁边藏着就地切换用的「永久删除」
        Assert.Contains("data-np-media-add=\"np-media-uploader\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-media-uploader\" hidden data-np-media-uploader", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"np-sr\">关闭上传器</span>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"np-drop-overlay\" hidden aria-hidden=\"true\" data-np-media-drop", html, StringComparison.Ordinal);
        Assert.Contains("data-np-media-grid=\"\" data-np-media-page=\"1\" data-np-media-pages=\"1\" data-np-media-total=\"4\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-media-delete-selected>永久删除</button>", html, StringComparison.Ordinal);

        // 翻页：页码要留着（以前 Without 把它去掉了，第二页还是第一页）
        var second = await site.GetAsync("/admin/media?pageSize=1&page=2", site.Admin, Ct);
        Assert.Contains("data-np-media-page=\"2\" data-np-media-pages=\"4\"", second.Body, StringComparison.Ordinal);

        // 上传媒体（media-new.php）：multipart 表单 + 拖放区
        var upload = await site.GetAsync("/admin/media?upload=1", site.Admin, Ct);
        Assert.Contains("<title>上传媒体 · ", upload.Body, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"np-h1\">上传媒体</h1>", upload.Body, StringComparison.Ordinal);
        Assert.Contains("enctype=\"multipart/form-data\"", upload.Body, StringComparison.Ordinal);
        Assert.Contains("type=\"file\" name=\"file\" multiple", upload.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"action\" value=\"upload\"", upload.Body, StringComparison.Ordinal);
        Assert.Contains("拖文件至此可上传", upload.Body, StringComparison.Ordinal);
        Assert.Contains(">选择文件</label>", upload.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("np-media-grid", upload.Body, StringComparison.Ordinal);

        // 批量选择：方块变成挂在批量表单上的复选框，筛选条换成「永久删除 / 取消」
        var select = await site.GetAsync("/admin/media?select=1", site.Admin, Ct);
        Assert.Contains("name=\"ids\"", select.Body, StringComparison.Ordinal);
        Assert.Contains("form=\"np-media-bulk\"", select.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"action\" value=\"delete\"", select.Body, StringComparison.Ordinal);
        Assert.Contains(">取消</a>", select.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">批量选择</a>", select.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 列表视图是表格()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await SeedAsync(site);
        var response = await site.GetAsync("/admin/media?mode=list", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("pg-media__table", html, StringComparison.Ordinal);
        Assert.DoesNotContain("np-media-grid", html, StringComparison.Ordinal);
        Assert.Contains("yunhai.png", html, StringComparison.Ordinal);
        Assert.Contains("luoshu.pdf", html, StringComparison.Ordinal);
        Assert.Contains("author显示名", html, StringComparison.Ordinal);
        foreach (var column in new[] { "文件", "作者", "日期" })
        {
            Assert.Contains($">{column}</th>", html, StringComparison.Ordinal);
        }

        // 行内操作与批量操作（都挂在批量表单上）、上下两条分页
        Assert.Contains(">编辑</a>", html, StringComparison.Ordinal);
        Assert.Contains("value=\"delete:", html, StringComparison.Ordinal);
        Assert.Contains(">复制 URL</button>", html, StringComparison.Ordinal);
        Assert.Contains(">下载文件</a>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"delete\" data-np-danger=", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-pager-top-current\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-pager-bottom-current\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"mode\" value=\"list\"", html, StringComparison.Ordinal);

        // 旧地址 ?view=list 也认
        var legacy = await site.GetAsync("/admin/media?view=list", site.Admin, Ct);
        Assert.Contains("pg-media__table", legacy.Body, StringComparison.Ordinal);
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
        Assert.Contains("未找到媒体项目。", none.Body, StringComparison.Ordinal);
        var noneList = await site.GetAsync("/admin/media?mode=list&q=没有这个文件", site.Admin, Ct);
        Assert.Contains("未找到媒体文件。", noneList.Body, StringComparison.Ordinal);

        // 「我的」：只剩管理员自己上传的（云海是作者传的）
        var mine = await site.GetAsync("/admin/media?mime=mine", site.Admin, Ct);
        Assert.Contains("路书", mine.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("云海", mine.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 详情抽屉显示字段与地址()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var response = await site.GetAsync($"/admin/media?media={seeded.Image}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("data-np-media-modal", html, StringComparison.Ordinal);
        Assert.Contains(">附件详情</h1>", html, StringComparison.Ordinal);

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
        Assert.Contains("<strong>分辨率：</strong>1×1 像素", html, StringComparison.Ordinal);
        Assert.Contains("<strong>上传者：</strong>", html, StringComparison.Ordinal);
        Assert.Contains("<strong>上传于：</strong>", html, StringComparison.Ordinal);
        Assert.Contains(">图片说明</label>", html, StringComparison.Ordinal);
        Assert.Contains(">复制网址至剪贴板</button>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-media-url\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-copy=\"/media/", html, StringComparison.Ordinal);

        // 删除：另一张表单 + 危险确认
        Assert.Contains($"name=\"action\" value=\"delete:{seeded.Image}\"", html, StringComparison.Ordinal);
        // 删除前的确认照 WordPress 媒体窗口的原话；有脚本时就地 DELETE（data-np-media-delete）
        Assert.Contains("data-np-confirm=\"您即将从您的站点永久删除这个项目。&#xA;此操作无法撤消。&#xA;按「取消」可取消，按「确定」可确认删除。\" data-np-media-delete>永久删除</button>", html, StringComparison.Ordinal);
        // 字段改了就存时的状态：转圈与「已保存。」；复制后就地「已复制！」
        Assert.Contains("<span class=\"pg-media__saved\" hidden>已保存。</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"np-copy__success\" hidden aria-hidden=\"true\">已复制！</span>", html, StringComparison.Ordinal);
        // 关掉窗口是回到去掉 media 的地址；本页有相邻项时有「上一个 / 下一个」
        Assert.Contains("href=\"/admin/media\" data-np-media-close", html, StringComparison.Ordinal);
        Assert.Contains("data-np-media-nav=", html, StringComparison.Ordinal);

        // 不存在的 id 不开抽屉
        var missing = await site.GetAsync("/admin/media?media=99999", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, missing.StatusCode);
        Assert.DoesNotContain("data-np-media-modal", missing.Body, StringComparison.Ordinal);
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
    public async Task 批量永久删除经动作端点生效()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        // 列表页上批量下拉（空）与行内按钮同名：取最后一个非空的
        var response = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", ""), ("action", "delete"), ("ids", Str(seeded.Doc)), ("ids", Str(seeded.Audio)), ("returnUrl", "/admin/media?select=1"), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        // 做完退出批量选择
        Assert.Equal("/admin/media", response.Headers.Location.ToString());
        Assert.Equal(("success", "已永久删除 2 个媒体文件。"), Flash(response));
        Assert.Null(await GetMediaAsync(site, seeded.Doc));
        Assert.Null(await GetMediaAsync(site, seeded.Audio));
        Assert.NotNull(await GetMediaAsync(site, seeded.Image));

        var nothing = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "delete"), ("returnUrl", "/admin/media"), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("error", "没有选中任何项。"), Flash(nothing));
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
