using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>编辑图片页（照 WordPress image-edit.php 的 wp_image_editor()）：工具条、缩放 / 裁剪面板、
/// 「恢复原始图片」按 canRestore 显隐、没有脚本时的「还原图片」表单，以及不是图片 / 不存在 / 没权限的情况。</summary>
public sealed partial class MediaImageEditTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>40 × 30 的红色 PNG（量得出宽高，预览不用缩）。</summary>
    private static byte[] Png { get; } = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAACgAAAAeCAYAAABe3VzdAAAALklEQVR42u3OoQEAAAjAoP3/tF5gNxDoNDWfJSgoKCgoKCgoKCgoKCgoKCgoeFlr8VcoeejlxwAAAABJRU5ErkJggg==");

    private static byte[] Pdf { get; } = Encoding.ASCII.GetBytes("%PDF-1.7\n% 一页路书\ntrailer<<>>\n%%EOF\n");

    [Fact]
    public async Task 工具条与两个面板照WordPress画出来()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var id = await UploadAsync(site, "yunhai.png", Png, "image/png", "云海");
        var response = await site.GetAsync(Path(id), site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;

        // 页头：标题 + 回附件详情的链接
        Assert.Contains("<title>编辑图片 · ", html, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"np-h1\">编辑图片</h1>", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/media?media={id.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);

        // 挂载点：媒体 ID、原件地址、当前宽高、预览最长边
        Assert.Contains($"data-np-image-edit=\"{id.ToString(CultureInfo.InvariantCulture)}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-imgedit-width=\"40\" data-np-imgedit-height=\"30\" data-np-imgedit-max=\"600\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-imgedit-canvas>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-imgedit__sel\" hidden data-np-imgedit-sel>", html, StringComparison.Ordinal);
        // 没有脚本时：大图 + 一句说明，工具条整条不出现（np-hide-if-no-js）
        Assert.Contains("<noscript><img class=\"pg-imgedit__image\"", html, StringComparison.Ordinal);
        Assert.Contains("pg-imgedit__panel--tools np-hide-if-no-js", html, StringComparison.Ordinal);

        // 工具条：裁剪（初始禁用）、缩放、图像旋转弹出菜单、撤销 / 重做（初始禁用）、取消编辑、保存编辑（初始禁用）
        Assert.Contains("data-np-imgedit-crop=\"\" type=\"button\" class=\"np-btn np-btn--sm\" disabled>", html, StringComparison.Ordinal);
        Assert.Contains("data-np-imgedit-undo=\"\" type=\"button\" class=\"np-btn np-btn--sm\" disabled>", html, StringComparison.Ordinal);
        Assert.Contains("data-np-imgedit-redo=\"\" type=\"button\" class=\"np-btn np-btn--sm\" disabled>", html, StringComparison.Ordinal);
        Assert.Contains("data-np-imgedit-save=\"\" type=\"button\" class=\"np-btn np-btn--primary np-btn--sm\" disabled>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-imgedit-rotate-menu\" hidden", html, StringComparison.Ordinal);
        foreach (var label in new[] { "裁剪", "缩放", "图像旋转", "向左旋转 90°", "向右旋转 90°", "旋转 180°", "垂直翻转", "水平翻转", "撤销", "重做", "取消编辑", "保存编辑" })
        {
            Assert.Contains($">{label}</", html, StringComparison.Ordinal);
        }

        // 缩放面板：「拉伸图片」「原始尺寸 40 × 30」「新尺寸：」两个 number 框 +「缩放」+ 警告
        Assert.Contains(">拉伸图片</h2>", html, StringComparison.Ordinal);
        Assert.Contains("原始尺寸 <span class=\"pg-imgedit__dims\" data-np-imgedit-original>40 × 30</span>", html, StringComparison.Ordinal);
        Assert.Contains("<legend>新尺寸：</legend>", html, StringComparison.Ordinal);
        Assert.Contains("max=\"40\"", html, StringComparison.Ordinal);
        Assert.Contains("max=\"30\"", html, StringComparison.Ordinal);
        Assert.Contains("图片无法缩放至大于原始尺寸。", html, StringComparison.Ordinal);

        // 裁剪面板：「裁剪图像」「长宽比：」「选区：」「起始坐标：」+「应用裁剪」「清除裁剪」
        Assert.Contains(">裁剪图像</h2>", html, StringComparison.Ordinal);
        foreach (var legend in new[] { "长宽比：", "选区：", "起始坐标：" })
        {
            Assert.Contains($"<legend>{legend}</legend>", html, StringComparison.Ordinal);
        }

        Assert.Contains(">应用裁剪</button>", html, StringComparison.Ordinal);
        Assert.Contains(">清除裁剪</button>", html, StringComparison.Ordinal);
        Assert.Contains("要裁切此图片，点击并拖动来确认您的选择。", html, StringComparison.Ordinal);

        // 没编辑过：「恢复原始图片」那组藏着
        Assert.Contains("hidden data-np-imgedit-restore-group>", html, StringComparison.Ordinal);

        // WordPress 7.1 缺省不显示「将更改应用于」那组单选（image_edit_thumbnails_separately 缺省 false）
        Assert.DoesNotContain("将更改应用于", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 编辑过才出恢复原始图片()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var id = await UploadAsync(site, "yunhai.png", Png, "image/png", "云海");
        await EditAsync(site, id);

        var html = (await site.GetAsync(Path(id), site.Admin, Ct)).Body;
        Assert.Contains("<div class=\"pg-imgedit__group\" data-np-imgedit-restore-group>", html, StringComparison.Ordinal);
        Assert.Contains(">恢复原始图片</summary>", html, StringComparison.Ordinal);
        Assert.Contains("放弃所有变更，并恢复到原始图片。 先前编辑过的图片副本不会被删除。", html, StringComparison.Ordinal);
        Assert.Contains(">还原图片</button>", html, StringComparison.Ordinal);
        // 编辑过之后原始尺寸跟着当前的图（旋转 180° 不换宽高）
        Assert.Contains(">40 × 30</span>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没有脚本时还原图片表单直接提交到本页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var id = await UploadAsync(site, "yunhai.png", Png, "image/png", "云海");
        await EditAsync(site, id);
        Assert.True((await GetMediaAsync(site, id))!.CanRestore);

        var (fields, headers) = await FormAsync(site, id);
        var response = await site.FormAsync(Path(id), fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(Path(id), LocationOf(response));
        Assert.Equal(("success", "图片还原成功。"), Flash(response));

        var restored = (await GetMediaAsync(site, id))!;
        Assert.False(restored.CanRestore);
        Assert.Null(restored.OriginalPath);
        // 还原完「恢复原始图片」又藏起来
        Assert.Contains("hidden data-np-imgedit-restore-group>", (await site.GetAsync(Path(id), site.Admin, Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 没编辑过时还原什么都不做()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var id = await UploadAsync(site, "yunhai.png", Png, "image/png", "云海");
        var (fields, headers) = await FormAsync(site, id);
        var response = await site.FormAsync(Path(id), fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal(Path(id), LocationOf(response));
        // 没有可还原的原件：不动存储、也不出提示（按钮本来就藏着）
        Assert.DoesNotContain(response.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.Null((await GetMediaAsync(site, id))!.OriginalPath);
    }

    [Fact]
    public async Task 不是图片或不存在都给404()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var pdf = await UploadAsync(site, "luoshu.pdf", Pdf, "application/pdf", "路书");
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(Path(pdf), site.Admin, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync(Path(987654), site.Admin, Ct)).StatusCode);
    }

    [Fact]
    public async Task 管不了这一条的人看到403()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var id = await UploadAsync(site, "yunhai.png", Png, "image/png", "云海");

        // 图片是管理员上传的：作者只能管自己上传的，订阅者连编辑都没有
        foreach (var user in new[] { site.Author, site.Subscriber })
        {
            var denied = await site.GetAsync(Path(id), user, Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
            Assert.DoesNotContain("data-np-image-edit", denied.Body, StringComparison.Ordinal);
        }

        // 编辑能管别人的媒体
        Assert.Equal(StatusCodes.Status200OK, (await site.GetAsync(Path(id), site.Editor, Ct)).StatusCode);
    }

    [Fact]
    public async Task 自己上传的图片作者能编辑()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var id = await UploadAsync(site, "mine.png", Png, "image/png", "我的图", author: true);
        var response = await site.GetAsync(Path(id), site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains("data-np-image-edit", response.Body, StringComparison.Ordinal);
    }

    private static string Path(long id) => AdminPaths.MediaEditImage(id);

    private static async Task<long> UploadAsync(AdminSite site, string fileName, byte[] content, string mime, string title, bool author = false)
    {
        await using var scope = site.Site.CreateScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        using var stream = new MemoryStream(content);
        var result = await media.UploadAsync(
            new MediaUpload
            {
                FileName = fileName,
                Content = stream,
                ContentType = mime,
                Title = title,
                AuthorId = (author ? site.Author : site.Admin).GetUserId()!.Value,
            },
            Ct);
        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        return result.Item!.Id;
    }

    /// <summary>把图片编辑一次（旋转 180°），让它能还原。</summary>
    private static async Task EditAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        await media.EditImageAsync(id, new ImageEdit([new ImageOperation { Rotate = 180 }]), Ct);
    }

    private static async Task<MediaItem?> GetMediaAsync(AdminSite site, long id)
    {
        await using var scope = site.Site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().GetAsync(id, Ct);
    }

    /// <summary>打开本页取防伪令牌与表单名，拼出「还原图片」那张表单要提交的字段。</summary>
    private static async Task<(List<KeyValuePair<string, string>> Fields, Dictionary<string, string> Headers)> FormAsync(AdminSite site, long id)
    {
        var page = await site.GetAsync(Path(id), site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var handler = HandlerPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var fields = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token) };
        if (handler.Length > 0)
        {
            fields.Add(new KeyValuePair<string, string>("_handler", handler));
        }

        return (fields, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    /// <summary>Location 头的路径（Blazor 的跳转给绝对地址）。</summary>
    private static string LocationOf(TestResponse response)
    {
        var location = response.Headers.Location.ToString();
        return Uri.TryCreate(location, UriKind.Absolute, out var uri) ? uri.PathAndQuery : location;
    }

    /// <summary>读闪存 cookie：色调与文字。</summary>
    private static (string Tone, string Text) Flash(TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();
}
