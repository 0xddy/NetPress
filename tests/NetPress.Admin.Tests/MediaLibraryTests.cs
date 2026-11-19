using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Endpoints;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>媒体库页（照 WordPress upload.php / media-new.php），三条场景：网格与列表两种视图 → 搜索与类型筛选 → 附件详情 → 防伪 → 按能力的 403 → 改元数据 → 删除 → 批量删除；
/// 上传多个文件进库并报结果；列表的「上传至」列与查找浮层 → 「孤立」与按月筛选 → 查找端点 → 附加 / 分离的动作端点。</summary>
public sealed partial class MediaLibraryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>1×1 的 PNG。</summary>
    private static byte[] Png { get; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static byte[] Pdf { get; } = Encoding.ASCII.GetBytes("%PDF-1.7\n% 一页路书\ntrailer<<>>\n%%EOF\n");

    private static byte[] Mp3 { get; } = [.. Encoding.ASCII.GetBytes("ID3"), .. new byte[64]];

    private static byte[] Mp4 { get; } = [0, 0, 0, 24, .. Encoding.ASCII.GetBytes("ftypisom"), .. new byte[48]];

    [Fact]
    public async Task 网格列表筛选详情能力与删改()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(MediaUsageProbePlugin)], Ct);
        var seeded = await SeedAsync(site);
        // 音频资料与图片共用详情框，但艺术家/专辑只对音频出现，普通表单也能保存。
        var audioDetails = await site.GetAsync($"/admin/media?media={seeded.Audio}", site.Admin, Ct);
        Assert.Contains("data-np-media-field=\"artist\"", audioDetails.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-media-field=\"album\"", audioDetails.Body, StringComparison.Ordinal);
        Assert.Contains("<audio controls class=\"wp-audio-shortcode\" preload=\"none\" data-np-media-player", audioDetails.Body, StringComparison.Ordinal);
        Assert.Contains("<source type=\"audio/mpeg\"", audioDetails.Body, StringComparison.Ordinal);
        var videoDetails = await site.GetAsync($"/admin/media?media={seeded.Video}", site.Admin, Ct);
        Assert.Contains("<video controls class=\"wp-video-shortcode\" preload=\"metadata\" data-np-media-player", videoDetails.Body, StringComparison.Ordinal);
        Assert.Contains("<source type=\"video/mp4\"", videoDetails.Body, StringComparison.Ordinal);
        var (audioToken, audioCookie) = await CsrfAsync(site, site.Admin);
        var audioSaved = await site.FormAsync(MediaActionEndpoints.MediaPath,
            Fields(("action", "update"), ("id", Str(seeded.Audio)), ("title", "电台"), ("artist", " 表单艺术家 "), ("album", "表单专辑"),
                ("returnUrl", "/admin/media"), ("__RequestVerificationToken", audioToken)), site.Admin, Cookie(audioCookie), Ct);
        Assert.Equal(("success", "已保存。"), Flash(audioSaved));
        var editedAudio = (await GetMediaAsync(site, seeded.Audio))!;
        Assert.Equal("表单艺术家", editedAudio.Artist);
        Assert.Equal("表单专辑", editedAudio.Album);
        var imageDetails = await site.GetAsync($"/admin/media?media={seeded.Image}", site.Admin, Ct);
        Assert.DoesNotContain("data-np-media-field=\"artist\"", imageDetails.Body, StringComparison.Ordinal);
        var invalidAudioTags = await site.FormAsync(MediaActionEndpoints.MediaPath,
            Fields(("action", "update"), ("id", Str(seeded.Image)), ("title", "不应覆盖图片"), ("artist", "无效艺术家"),
                ("returnUrl", "/admin/media"), ("__RequestVerificationToken", audioToken)), site.Admin, Cookie(audioCookie), Ct);
        Assert.Equal("error", Flash(invalidAudioTags).Tone);
        Assert.Equal("云海", (await GetMediaAsync(site, seeded.Image))!.Title);
        const string warnDelete = "您即将从您的站点永久删除这个项目。&#xA;可能有内容引用此文件。&#xA;此操作无法撤消。&#xA;按「取消」可取消，按「确定」可确认删除。";
        const string warnBulkDelete = "您即将从您的站点永久删除这些项目。&#xA;可能有内容引用这些文件。&#xA;此操作无法撤消。&#xA;按「取消」可取消，按「确定」可确认删除。";

        // —— 步骤：管理员看到网格与筛选 ——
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
        Assert.Contains($"data-np-confirm=\"{warnBulkDelete}\" data-np-media-delete-selected>永久删除</button>", html, StringComparison.Ordinal);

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
        Assert.Contains($"name=\"action\" value=\"delete\" data-np-confirm=\"{warnBulkDelete}\"", select.Body, StringComparison.Ordinal);
        Assert.Contains(">取消</a>", select.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">批量选择</a>", select.Body, StringComparison.Ordinal);

        // —— 步骤：列表视图是表格 ——
        var list = await site.GetAsync("/admin/media?mode=list", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, list.StatusCode);
        var table = list.Body;
        Assert.Contains("pg-media__table", table, StringComparison.Ordinal);
        Assert.DoesNotContain("np-media-grid", table, StringComparison.Ordinal);
        Assert.Contains("yunhai.png", table, StringComparison.Ordinal);
        Assert.Contains("luoshu.pdf", table, StringComparison.Ordinal);
        Assert.Contains("author显示名", table, StringComparison.Ordinal);
        foreach (var column in new[] { "文件", "作者", "日期" })
        {
            Assert.Contains($">{column}</th>", table, StringComparison.Ordinal);
        }

        // 行内操作与批量操作（都挂在批量表单上）、上下两条分页
        Assert.Contains(">编辑</a>", table, StringComparison.Ordinal);
        Assert.Contains("value=\"delete:", table, StringComparison.Ordinal);
        Assert.Contains(">复制 URL</button>", table, StringComparison.Ordinal);
        Assert.Contains(">下载文件</a>", table, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"delete\" data-np-danger=\"{warnBulkDelete}\"", table, StringComparison.Ordinal);
        Assert.Contains($"value=\"delete:{seeded.Image}\" class=\"is-danger\" data-np-confirm=\"{warnBulkDelete}\"", table, StringComparison.Ordinal);
        Assert.Contains("id=\"np-pager-top-current\"", table, StringComparison.Ordinal);
        Assert.Contains("id=\"np-pager-bottom-current\"", table, StringComparison.Ordinal);
        Assert.Contains("name=\"mode\" value=\"list\"", table, StringComparison.Ordinal);

        // 旧地址 ?view=list 也认
        var legacy = await site.GetAsync("/admin/media?view=list", site.Admin, Ct);
        Assert.Contains("pg-media__table", legacy.Body, StringComparison.Ordinal);

        // —— 步骤：搜索与类型筛选各自只留下匹配的文件 ——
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

        // —— 步骤：详情抽屉显示字段与地址 ——
        var detail = await site.GetAsync($"/admin/media?media={seeded.Image}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, detail.StatusCode);
        var modal = detail.Body;
        Assert.Contains("data-np-media-modal", modal, StringComparison.Ordinal);
        Assert.Contains(">附件详情</h1>", modal, StringComparison.Ordinal);

        // 可编辑的三个字段挂在隐藏的更新表单上
        Assert.Contains("id=\"np-media-update\"", modal, StringComparison.Ordinal);
        Assert.Contains("name=\"action\" value=\"update\"", modal, StringComparison.Ordinal);
        Assert.Contains($"name=\"id\" value=\"{seeded.Image}\"", modal, StringComparison.Ordinal);
        Assert.Contains("name=\"title\"", modal, StringComparison.Ordinal);
        Assert.Contains("name=\"alt\"", modal, StringComparison.Ordinal);
        Assert.Contains("name=\"caption\"", modal, StringComparison.Ordinal);
        Assert.Contains("name=\"description\"", modal, StringComparison.Ordinal);
        Assert.Contains("雨后的黄山", modal, StringComparison.Ordinal);

        // 只读信息与文件地址（带复制）
        Assert.Contains("yunhai.png", modal, StringComparison.Ordinal);
        Assert.Contains("image/png", modal, StringComparison.Ordinal);
        Assert.Contains("<strong>分辨率：</strong>1×1 像素", modal, StringComparison.Ordinal);
        Assert.Contains("<strong>上传者：</strong>", modal, StringComparison.Ordinal);
        Assert.Contains("<strong>上传于：</strong>", modal, StringComparison.Ordinal);
        Assert.Contains(">图片说明</label>", modal, StringComparison.Ordinal);
        Assert.Contains(">复制网址至剪贴板</button>", modal, StringComparison.Ordinal);
        Assert.Contains("id=\"np-media-url\"", modal, StringComparison.Ordinal);
        Assert.Contains("data-np-copy=\"/media/", modal, StringComparison.Ordinal);

        // 删除：另一张表单 + 危险确认
        Assert.Contains($"name=\"action\" value=\"delete:{seeded.Image}\"", modal, StringComparison.Ordinal);
        // 保留 WordPress 的不可撤消与取消/确认提示，并说明可能被内容引用；不代表查到了实际引用。
        Assert.Contains($"data-np-confirm=\"{warnDelete}\" data-np-media-delete>永久删除</button>", modal, StringComparison.Ordinal);
        // 字段改了就存时的状态：转圈与「已保存。」；复制后就地「已复制！」
        Assert.Contains("<span class=\"pg-media__saved\" hidden>已保存。</span>", modal, StringComparison.Ordinal);
        Assert.Contains("<span class=\"np-copy__success\" hidden aria-hidden=\"true\">已复制！</span>", modal, StringComparison.Ordinal);
        // 关掉窗口是回到去掉 media 的地址；本页有相邻项时有「上一个 / 下一个」
        Assert.Contains("href=\"/admin/media\" data-np-media-close", modal, StringComparison.Ordinal);
        Assert.Contains("data-np-media-nav=", modal, StringComparison.Ordinal);

        // 引用查询是详情里的从属 GET 链接，普通打开不显示结果；分页保留媒体与原筛选。
        Assert.Contains("usage=1", modal, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"pg-media__usage\"", modal, StringComparison.Ordinal);
        var usageIds = new List<long>();
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var media = (await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().GetAsync(seeded.Image, Ct))!;
            for (var index = 0; index < 21; index++)
            {
                var saved = await contents.SaveAsync(new ContentDraft("usage-entry")
                {
                    Title = "引用测试 " + index.ToString("D2", CultureInfo.InvariantCulture),
                    AuthorId = site.Admin.GetUserId(),
                    FeaturedMediaId = seeded.Image,
                    Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["cover"] = JsonSerializer.SerializeToElement(seeded.Image) },
                    Body = new BlockTree { Blocks = [BlockTree.Paragraph($"<a href=\"{media.Url}\">媒体</a>")] },
                }, Ct);
                Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
                usageIds.Add(saved.Content!.Id);
            }
        }

        var usageUrl = $"/admin/media?mode=list&q=云海&page=2&media={seeded.Image}&usage=1";
        var usages = await site.GetAsync(usageUrl, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, usages.StatusCode);
        Assert.Contains("class=\"pg-media__usage\"", usages.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/content/usage-entry/{usageIds[0]}\"", usages.Body, StringComparison.Ordinal);
        Assert.DoesNotContain($"href=\"/admin/content/usage-entry/{usageIds[20]}\"", usages.Body, StringComparison.Ordinal);
        Assert.Contains("字段：cover", usages.Body, StringComparison.Ordinal);
        // 文案由词条提供；位置与特色图标记也必须有各自的显示行。
        Assert.Contains("<div>特色图片</div>", usages.Body, StringComparison.Ordinal);
        Assert.Contains("区块位置：1", usages.Body, StringComparison.Ordinal);
        Assert.Contains($"data-np-confirm=\"{warnDelete}\" data-np-media-delete>永久删除</button>", usages.Body, StringComparison.Ordinal);
        var nextUsage = UsageNextPattern().Match(usages.Body);
        Assert.True(nextUsage.Success);
        var nextUsageUrl = WebUtility.HtmlDecode(nextUsage.Groups[1].Value);
        Assert.Contains("page=2", nextUsageUrl, StringComparison.Ordinal);
        Assert.Contains("mode=list", nextUsageUrl, StringComparison.Ordinal);
        Assert.Contains("q=", nextUsageUrl, StringComparison.Ordinal);
        Assert.Contains($"media={seeded.Image}", nextUsageUrl, StringComparison.Ordinal);
        var lastUsage = await site.GetAsync(nextUsageUrl, site.Admin, Ct);
        Assert.Contains($"href=\"/admin/content/usage-entry/{usageIds[20]}\"", lastUsage.Body, StringComparison.Ordinal);
        Assert.DoesNotMatch(UsageNextPattern(), lastUsage.Body);
        var unused = await site.GetAsync($"/admin/media?media={seeded.Doc}&usage=1", site.Admin, Ct);
        Assert.Contains("class=\"pg-media__usage\"", unused.Body, StringComparison.Ordinal);
        Assert.Contains("未找到匹配的引用。", unused.Body, StringComparison.Ordinal);
        Assert.DoesNotContain($"href=\"/admin/content/usage-entry/{usageIds[0]}\"", unused.Body, StringComparison.Ordinal);
        var forbiddenUsage = await site.GetAsync($"/admin/media?media={seeded.Doc}&usage=1", site.Author, Ct);
        Assert.DoesNotContain("class=\"pg-media__usage\"", forbiddenUsage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("usage=1", forbiddenUsage.Body, StringComparison.Ordinal);

        // 不存在的 id 不开抽屉
        var missing = await site.GetAsync("/admin/media?media=99999", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, missing.StatusCode);
        Assert.DoesNotContain("data-np-media-modal", missing.Body, StringComparison.Ordinal);

        // —— 步骤：防伪令牌不对时不改并提示重试 ——
        var forged = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "update"), ("id", Str(seeded.Image)), ("title", "改掉了"), ("returnUrl", "/admin/media?media=" + Str(seeded.Image))),
            site.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, forged.StatusCode);
        Assert.Equal(("error", "表单已过期，请重试。"), Flash(forged));
        Assert.Equal("云海", (await GetMediaAsync(site, seeded.Image))!.Title);

        // —— 步骤：没有能力的人进不来，上传也被拦住 ——
        // 订阅者：整页 403，看不到文件名
        var denied = await site.GetAsync("/admin/media", site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
        Assert.Contains("没有权限打开这一页", denied.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("yunhai.png", denied.Body, StringComparison.Ordinal);

        // 订阅者上传：动作端点自己判能力
        var (subscriberToken, subscriberCookie) = await CsrfAsync(site, site.Subscriber, "/admin");
        var subscriberUpload = await site.MultipartAsync(
            MediaActionEndpoints.MediaPath,
            [("file", "cover.png", Png, "image/png")],
            Fields(("action", "upload"), ("returnUrl", "/admin/media"), ("__RequestVerificationToken", subscriberToken)),
            site.Subscriber,
            Cookie(subscriberCookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, subscriberUpload.StatusCode);
        Assert.Equal(("error", "没有权限上传文件。"), Flash(subscriberUpload));
        Assert.Equal(4, (await QueryAsync(site, new MediaQuery())).Total);

        // 匿名：401
        var anonymous = await site.FormAsync(MediaActionEndpoints.MediaPath, Fields(("action", "upload")), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status401Unauthorized, anonymous.StatusCode);

        // 作者没有 edit_others：只看得到自己上传的，也没有上传者下拉
        var authorList = await site.GetAsync("/admin/media", site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, authorList.StatusCode);
        Assert.Contains("云海", authorList.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("路书", authorList.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"np-filter-author\"", authorList.Body, StringComparison.Ordinal);

        // 作者删别人的：闪存出错，文件还在
        var (authorToken, authorCookie) = await CsrfAsync(site, site.Author);
        var authorDelete = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "delete:" + Str(seeded.Doc)), ("returnUrl", "/admin/media"), ("__RequestVerificationToken", authorToken)),
            site.Author,
            Cookie(authorCookie),
            Ct);
        Assert.Equal(("error", "没有权限删除这个文件。"), Flash(authorDelete));
        Assert.NotNull(await GetMediaAsync(site, seeded.Doc));

        // —— 步骤：改标题与替代文本经动作端点生效 ——
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var returnUrl = "/admin/media?media=" + Str(seeded.Image);
        var updated = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(
                ("action", "update"),
                ("id", Str(seeded.Image)),
                ("title", "黄山雨后云海 01"),
                ("alt", "云海漫过山谷"),
                ("caption", "光明顶"),
                ("description", "附件原文\n第二行 & <字面>"),
                ("returnUrl", returnUrl),
                ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, updated.StatusCode);
        Assert.Equal(returnUrl, updated.Headers.Location.ToString());
        Assert.Equal(("success", "已保存。"), Flash(updated));

        var item = await GetMediaAsync(site, seeded.Image);
        Assert.NotNull(item);
        Assert.Equal("黄山雨后云海 01", item.Title);
        Assert.Equal("云海漫过山谷", item.Alt);
        Assert.Equal("光明顶", item.Caption);
        Assert.Equal("附件原文\n第二行 & <字面>", item.Description);

        // 标题不能为空
        var empty = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "update"), ("id", Str(seeded.Image)), ("title", " "), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("error", "标题不能为空。"), Flash(empty));
        Assert.Equal("黄山雨后云海 01", (await GetMediaAsync(site, seeded.Image))!.Title);

        // —— 步骤：删除经动作端点生效 ——
        var deleted = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "delete:" + Str(seeded.Doc)), ("returnUrl", "/admin/media?media=" + Str(seeded.Doc)), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, deleted.StatusCode);
        // 做完关掉抽屉
        Assert.Equal("/admin/media", deleted.Headers.Location.ToString());
        Assert.Equal(("success", "已删除。"), Flash(deleted));
        Assert.Null(await GetMediaAsync(site, seeded.Doc));
        Assert.DoesNotContain("路书", (await site.GetAsync("/admin/media", site.Admin, Ct)).Body, StringComparison.Ordinal);

        // —— 步骤：批量永久删除经动作端点生效 ——
        // 列表页上批量下拉（空）与行内按钮同名：取最后一个非空的
        var bulk = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", ""), ("action", "delete"), ("ids", Str(seeded.Audio)), ("ids", Str(seeded.Video)), ("returnUrl", "/admin/media?select=1"), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, bulk.StatusCode);
        // 做完退出批量选择
        Assert.Equal("/admin/media", bulk.Headers.Location.ToString());
        Assert.Equal(("success", "已永久删除 2 个媒体文件。"), Flash(bulk));
        Assert.Null(await GetMediaAsync(site, seeded.Audio));
        Assert.Null(await GetMediaAsync(site, seeded.Video));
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

        // 文本已是受支持文件；用未登记扩展名验证部分失败仍带原因。
        var mixed = await site.MultipartAsync(
            MediaActionEndpoints.MediaPath,
            [("file", "ok.png", Png, "image/png"), ("file", "notes.np-unrecognized", Encoding.UTF8.GetBytes("只是一段文字"), "text/plain")],
            Fields(("action", "upload"), ("returnUrl", "/admin/media"), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(StatusCodes.Status302Found, mixed.StatusCode);
        var flash = Flash(mixed);
        Assert.Equal("error", flash.Tone);
        Assert.StartsWith("已上传 1 个，1 个失败：notes.np-unrecognized：", flash.Text, StringComparison.Ordinal);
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
    public async Task 上传至孤立按月与附加分离()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var seeded = await SeedAsync(site);
        var post = await SeedPostAsync(site, "秋日登山装备清单");
        await AttachAsync(site, seeded.Image, post);

        // —— 步骤：列表的「上传至」列有挂着、不能编辑与尚未附加三种样子 ——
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
        // 作者不能编辑父文章，列表不提供分离操作，直接提交单项或批量动作也不改变关联。
        Assert.DoesNotContain($"value=\"detach:{Str(seeded.Image)}\"", author.Body, StringComparison.Ordinal);
        var (authorToken, authorCookie) = await CsrfAsync(site, site.Author);
        foreach (var action in new[] { "detach", "attach" })
        {
            var denied = await site.FormAsync(MediaActionEndpoints.MediaPath,
                Fields(("action", action), ("ids", Str(seeded.Image)), ("found_post_id", Str(post)),
                    ("__RequestVerificationToken", authorToken)), site.Author, Cookie(authorCookie), Ct);
            Assert.Equal("error", Flash(denied).Tone);
            Assert.Equal(post, (await GetMediaAsync(site, seeded.Image))!.AttachedTo);
        }

        // 详情里「上传至：」（uploaded-to）：没挂的那条不出这一行，详情里也没有附加按钮
        var detail = await site.GetAsync($"/admin/media?media={Str(seeded.Image)}", site.Admin, Ct);
        Assert.Contains("<strong>上传至：</strong>", detail.Body, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"/admin/content/post/{Str(post)}\">秋日登山装备清单</a>", detail.Body, StringComparison.Ordinal);
        var unattached = await site.GetAsync($"/admin/media?media={Str(seeded.Doc)}", site.Admin, Ct);
        Assert.DoesNotContain("上传至：", unattached.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-media-attach", unattached.Body, StringComparison.Ordinal);

        // —— 步骤：孤立与按月筛选 ——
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
            Assert.Contains($"<option value=\"{key}\">{MediaListService.MonthLabel(I18n.Source, month.Year, month.Month)}</option>", page.Body, StringComparison.Ordinal);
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

        // —— 步骤：查找端点只回公开类型，不含媒体 ——
        var draft = await SeedPostAsync(site, "川西小环线", ContentStatus.Draft);
        var find = await site.GetAsync(MediaActionEndpoints.FindPostsPath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, find.StatusCode);
        // 任何状态都列（WordPress 的 post_status=any），类型与状态写显示名；媒体不在候选里（媒体类型不是公开类型）
        var found = Found(find);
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

        // —— 步骤：附加与分离经动作端点生效 ——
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
        var detachOne = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", ""), ("action", "detach:" + Str(seeded.Doc)), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("success", "已分离媒体文件。"), Flash(detachOne));
        Assert.Null((await GetMediaAsync(site, seeded.Doc))!.AttachedTo);

        // 批量分离
        var detachMany = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "detach"), ("ids", Str(seeded.Audio)), ("ids", Str(seeded.Video)), ("returnUrl", returnUrl), ("__RequestVerificationToken", token)),
            site.Admin,
            Cookie(cookie),
            Ct);
        Assert.Equal(("success", "已分离 2 个媒体文件。"), Flash(detachMany));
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
        var forbidden = await site.FormAsync(
            MediaActionEndpoints.MediaPath,
            Fields(("action", "attach"), ("ids", Str(seeded.Doc)), ("found_post_id", Str(post)), ("returnUrl", returnUrl), ("__RequestVerificationToken", authorToken)),
            site.Author,
            Cookie(authorCookie),
            Ct);
        Assert.Equal(("error", "没有权限附加这些文件。"), Flash(forbidden));
        Assert.Null((await GetMediaAsync(site, seeded.Doc))!.AttachedTo);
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

    [GeneratedRegex("href=\"([^\"]*usageAfter=[^\"]*)\"")]
    private static partial Regex UsageNextPattern();
}

/// <summary>媒体库既有场景中的真实引用类型，涵盖特色图片、媒体字段与区块正文。</summary>
public sealed class MediaUsageProbePlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.ContentTypes.Add("usage-entry", type => type.Label("引用测试")
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.FeaturedImage | ContentFeature.Author)
            .Admin(icon: "posts")
            .Fields(fields => fields.Media("cover", "封面")));
    }
}
