using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Endpoints;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>媒体库页（照 WordPress upload.php / media-new.php）：网格与列表两种视图、搜索与类型筛选（含「孤立」与按月）、批量选择、附件详情、
/// 列表的「上传至」列与查找浮层、改元数据 / 删除 / 批量删除 / 上传 / 附加 / 分离的动作端点、按能力的 403。</summary>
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

    [Fact]
    public async Task 列表的上传至列有挂着不能编辑与尚未附加三种样子()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var post = await SeedPostAsync(site, "秋日登山装备清单");
        await AttachAsync(site, seeded.Image, post);

        var response = await site.GetAsync("/admin/media?mode=list", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains(">上传至</th>", html, StringComparison.Ordinal);

        // 一、挂着且能编辑那条内容：标题粗体链到编辑页，下一行「分离」（挂在批量表单上的按钮）
        Assert.Contains($"<strong><a href=\"/admin/content/post/{Str(post)}\">秋日登山装备清单</a></strong>", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"detach:{Str(seeded.Image)}\" aria-label=\"从「秋日登山装备清单」分离\">分离</button>", html, StringComparison.Ordinal);

        // 二、没挂：「（尚未附加）」+ 打开查找浮层的「现在附加到文章或页面」
        Assert.Contains("（尚未附加）", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/media?attach={Str(seeded.Doc)}&amp;mode=list\" aria-label=\"附加「路书」到已有内容\" data-np-media-attach=\"{Str(seeded.Doc)}\">现在附加到文章或页面</a>", html, StringComparison.Ordinal);
        // 批量操作里也有「附加」
        Assert.Contains("<option value=\"attach\">现在附加到文章或页面</option>", html, StringComparison.Ordinal);

        // 三、挂着但不能编辑那条内容（作者只能管自己上传的那张图，改不了管理员的文章）：只出标题，不链过去
        var author = await site.GetAsync("/admin/media?mode=list", site.Author, Ct);
        Assert.Contains("<strong>秋日登山装备清单</strong>", author.Body, StringComparison.Ordinal);
        Assert.DoesNotContain($"/admin/content/post/{Str(post)}", author.Body, StringComparison.Ordinal);
        // 自己上传的那一条还是能分离
        Assert.Contains($"value=\"detach:{Str(seeded.Image)}\"", author.Body, StringComparison.Ordinal);

        // 详情里「上传至：」（uploaded-to）：没挂的那条不出这一行，详情里也没有附加按钮
        var detail = await site.GetAsync($"/admin/media?media={Str(seeded.Image)}", site.Admin, Ct);
        Assert.Contains("<strong>上传至：</strong>", detail.Body, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"/admin/content/post/{Str(post)}\">秋日登山装备清单</a>", detail.Body, StringComparison.Ordinal);
        var unattached = await site.GetAsync($"/admin/media?media={Str(seeded.Doc)}", site.Admin, Ct);
        Assert.DoesNotContain("上传至：", unattached.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-media-attach", unattached.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 孤立与按月筛选()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var post = await SeedPostAsync(site, "秋日登山装备清单");
        await AttachAsync(site, seeded.Image, post);

        // 「孤立」（WordPress 的 Unattached）：排在「我的」前面，只剩没挂在任何内容下的
        var grid = await site.GetAsync("/admin/media", site.Admin, Ct);
        Assert.Contains(">孤立</option>", grid.Body, StringComparison.Ordinal);
        var detached = await site.GetAsync("/admin/media?mime=detached", site.Admin, Ct);
        Assert.Contains("路书", detached.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("云海", detached.Body, StringComparison.Ordinal);

        // 「全部日期」下拉：两种模式都有，值是 yyyymm
        var months = await MonthsAsync(site);
        var month = Assert.Single(months);
        var key = MediaListService.MonthKey(month.Year, month.Month);
        foreach (var mode in new[] { "/admin/media", "/admin/media?mode=list" })
        {
            var page = await site.GetAsync(mode, site.Admin, Ct);
            Assert.Contains("id=\"np-filter-date\" name=\"m\"", page.Body, StringComparison.Ordinal);
            Assert.Contains(">按日期筛选</label>", page.Body, StringComparison.Ordinal);
            Assert.Contains("<option value=\"0\" selected>全部日期</option>", page.Body, StringComparison.Ordinal);
            Assert.Contains($"<option value=\"{key}\">{MediaListService.MonthLabel(month.Year, month.Month)}</option>", page.Body, StringComparison.Ordinal);
        }

        // 选中的月份留在下拉里；别的月份一项都筛不出来
        var picked = await site.GetAsync("/admin/media?m=" + key, site.Admin, Ct);
        Assert.Contains($"<option value=\"{key}\" selected>", picked.Body, StringComparison.Ordinal);
        Assert.Contains("云海", picked.Body, StringComparison.Ordinal);
        var other = await site.GetAsync("/admin/media?m=190001", site.Admin, Ct);
        Assert.Contains("未找到媒体项目。", other.Body, StringComparison.Ordinal);
        // 不合法的值当「全部日期」
        var bogus = await site.GetAsync("/admin/media?m=0", site.Admin, Ct);
        Assert.Contains("云海", bogus.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 附加与分离经动作端点生效()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var post = await SeedPostAsync(site, "秋日登山装备清单");
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var returnUrl = "/admin/media?mode=list";

        // 还没选内容（批量「附加」直接点应用）：302 回列表把查找浮层打开
        var opening = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "attach"), ("ids", Str(seeded.Doc)), ("ids", Str(seeded.Audio)), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, opening.StatusCode);
        Assert.Equal($"/admin/media?attach={Str(seeded.Doc)}%2C{Str(seeded.Audio)}&mode=list", opening.Headers.Location.ToString());

        // 浮层开着：标题、搜索、候选表（每行一个 radio）、「选择」
        var panel = await site.GetAsync($"/admin/media?mode=list&attach={Str(seeded.Doc)}", site.Admin, Ct);
        Assert.Contains(">附加到已有内容</h2>", panel.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-media-find-input\"", panel.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"found_post_id\" value=\"{Str(post)}\" form=\"np-media-attach\"", panel.Body, StringComparison.Ordinal);
        Assert.Contains("秋日登山装备清单", panel.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-media-find-submit>选择</button>", panel.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"ids\" value=\"{Str(seeded.Doc)}\" data-np-media-affected", panel.Body, StringComparison.Ordinal);

        // 选中一条内容：一个是「已附加媒体文件。」
        var one = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "attach"), ("ids", Str(seeded.Doc)), ("found_post_id", Str(post)), ("returnUrl", $"/admin/media?mode=list&attach={Str(seeded.Doc)}"), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, one.StatusCode);
        // 做完关掉浮层
        Assert.Equal("/admin/media?mode=list", one.Headers.Location.ToString());
        Assert.Equal(("success", "已附加媒体文件。"), Flash(one));
        Assert.Equal(post, (await GetMediaAsync(site, seeded.Doc))!.AttachedTo);

        // 几个一起：「已附加 2 个媒体文件。」（ids 也认逗号分隔，查找浮层里只有一个隐藏字段）
        var many = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "attach"), ("ids", $"{Str(seeded.Audio)},{Str(seeded.Video)}"), ("found_post_id", Str(post)), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("success", "已附加 2 个媒体文件。"), Flash(many));
        Assert.Equal(post, (await GetMediaAsync(site, seeded.Video))!.AttachedTo);

        // 行内「分离」
        var detached = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", ""), ("action", "detach:" + Str(seeded.Doc)), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("success", "已分离媒体文件。"), Flash(detached));
        Assert.Null((await GetMediaAsync(site, seeded.Doc))!.AttachedTo);

        // 批量分离
        var detachedMany = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "detach"), ("ids", Str(seeded.Audio)), ("ids", Str(seeded.Video)), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("success", "已分离 2 个媒体文件。"), Flash(detachedMany));
        Assert.Null((await GetMediaAsync(site, seeded.Video))!.AttachedTo);

        // 一项都没选
        var nothing = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "attach"), ("found_post_id", Str(post)), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("error", "没有选中任何项。"), Flash(nothing));

        // 挂到媒体上不行（核心的 AttachAsync 拒了，原因照搬）
        var toMedia = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "attach"), ("ids", Str(seeded.Doc)), ("found_post_id", Str(seeded.Image)), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal("error", Flash(toMedia).Tone);
        Assert.Null((await GetMediaAsync(site, seeded.Doc))!.AttachedTo);

        // 作者附加别人上传的：拦住
        var (authorToken, authorCookie) = await CsrfAsync(site, site.Author);
        var forbidden = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "attach"), ("ids", Str(seeded.Doc)), ("found_post_id", Str(post)), ("returnUrl", returnUrl), ("__RequestVerificationToken", authorToken)),
            site.Author,
            Cookie(authorCookie),
            Ct);
        Assert.Equal(("error", "没有权限附加这些文件。"), Flash(forbidden));
        Assert.Null((await GetMediaAsync(site, seeded.Doc))!.AttachedTo);
    }

    [Fact]
    public async Task 查找端点只回公开类型不含媒体()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        await SeedAsync(site);
        var post = await SeedPostAsync(site, "秋日登山装备清单");
        var draft = await SeedPostAsync(site, "川西小环线", ContentStatus.Draft);

        var response = await site.GetAsync(MediaActionEndpoints.FindPostsPath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        // 任何状态都列（WordPress 的 post_status=any），类型与状态写显示名；媒体不在候选里（媒体类型不是公开类型）
        var found = Found(response);
        Assert.Equal(2, found.Count);
        Assert.Contains(found, row => row.Id == post && row.Title == "秋日登山装备清单" && row.TypeLabel == "文章" && row.Status == "已发布");
        Assert.Contains(found, row => row.Id == draft && row.Status == "草稿");
        Assert.DoesNotContain(found, static row => row.Title is "云海" or "路书");

        // 带关键词就按标题搜
        var searched = Found(await site.GetAsync(MediaActionEndpoints.FindPostsPath + "?ps=川西", site.Admin, Ct));
        Assert.Equal("川西小环线", Assert.Single(searched).Title);

        // 管不了媒体的人要不到
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(MediaActionEndpoints.FindPostsPath, site.Subscriber, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.GetAsync(MediaActionEndpoints.FindPostsPath, cancellationToken: Ct)).StatusCode);
    }

    private sealed record Seeded(long Image, long Doc, long Audio, long Video);

    /// <summary>管理员发一篇文章（「上传至」的目标）。</summary>
    private static async Task<long> SeedPostAsync(AdminSite site, string title, string status = ContentStatus.Published)
    {
        await using var scope = site.Site.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IContentStore>()
            .SaveAsync(new ContentDraft("post") { Title = title, Status = status, AuthorId = site.Admin.GetUserId() }, Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Content!.Id;
    }

    private static async Task AttachAsync(AdminSite site, long id, long? contentId)
    {
        await using var scope = site.Site.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().AttachAsync(id, contentId, Ct);
    }

    /// <summary>读查找端点回的 JSON（非 ASCII 的标题是转义过的，按形状解出来比对）。</summary>
    private static List<MediaFindRow> Found(TestResponse response)
    {
        using var document = System.Text.Json.JsonDocument.Parse(response.Body);
        return [.. document.RootElement.EnumerateArray().Select(static row => new MediaFindRow(
            row.GetProperty("id").GetInt64(),
            row.GetProperty("title").GetString()!,
            row.GetProperty("typeLabel").GetString()!,
            row.GetProperty("date").GetString()!,
            row.GetProperty("status").GetString()!))];
    }

    private static async Task<IReadOnlyList<MediaMonth>> MonthsAsync(AdminSite site)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().MonthsAsync(Ct);
    }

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
