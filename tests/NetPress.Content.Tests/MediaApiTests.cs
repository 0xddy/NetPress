using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Testing;
using SkiaSharp;

namespace NetPress.Contents.Tests;

/// <summary>媒体 REST 的第 4 周增量：上传带「上传至」、按未附加 / 按月列、月份清单、附件显示设置的缺省，以及编辑图片与还原走资源授权。</summary>
public sealed class MediaApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 上传至月份显示设置与编辑图片还原()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        long postId;
        await using (var scope = site.CreateScope())
        {
            postId = (await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post") { Title = "游记", Slug = "trip", Status = ContentStatus.Published }, Ct)).Content!.Id;
        }

        // —— 步骤：上传至、按月与显示设置缺省 ——
        // 从编辑器里上传：attachedTo 记下那篇；挂到不存在的内容上被拒
        var (body, contentType) = ApiClient.Multipart("file", "a.png", Png(40, 30), "image/png", ("title", "甲"), ("attachedTo", postId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var upload = await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = body, ContentType = contentType, User = users.Author }, Ct);
        Assert.Equal(StatusCodes.Status201Created, upload.StatusCode);
        var uploaded = ApiClient.Json(upload);
        var mediaId = uploaded.GetProperty("id").GetInt64();
        Assert.Equal(postId, uploaded.GetProperty("attachedTo").GetInt64());
        Assert.False(uploaded.GetProperty("canRestore").GetBoolean());
        Assert.True(uploaded.GetProperty("variants").ValueKind == JsonValueKind.Object);
        var (badBody, badType) = ApiClient.Multipart("file", "b.png", Png(40, 30), "image/png", ("attachedTo", "999999"));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = badBody, ContentType = badType, User = users.Author }, Ct)).StatusCode);

        // 列表筛选：未附加的没有它；挂在那篇下的有它；按月（时钟在 2026-01）
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?unattached=1", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media?attachedTo={postId}", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?month=202601", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?month=202512", cancellationToken: Ct)).GetProperty("total").GetInt32());
        var months = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media/months", cancellationToken: Ct));
        Assert.Equal(1, months.GetArrayLength());
        Assert.Equal((2026, 1, 1), (months[0].GetProperty("year").GetInt32(), months[0].GetProperty("month").GetInt32(), months[0].GetProperty("count").GetInt32()));

        // 分离（attachedTo = 0）再附加；挂到媒体上 400
        Assert.Equal(JsonValueKind.Null, ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", $"/api/v1/media/{mediaId}", new { attachedTo = 0 }, users.Author, cancellationToken: Ct)).GetProperty("attachedTo").ValueKind);
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?unattached=1", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(postId, ApiClient.Json(await ApiClient.SendAsync(site, "PATCH", $"/api/v1/media/{mediaId}", new { attachedTo = postId }, users.Author, cancellationToken: Ct)).GetProperty("attachedTo").GetInt64());
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PATCH", $"/api/v1/media/{mediaId}", new { attachedTo = mediaId }, users.Author, cancellationToken: Ct)).StatusCode);

        // 附件显示设置的缺省：要登录；缺省 none / none / full，三档按「媒体」设置
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/media/defaults", cancellationToken: Ct)).StatusCode);
        var defaults = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media/defaults", users.Author, cancellationToken: Ct));
        Assert.Equal(("none", "none", "full"), (defaults.GetProperty("align").GetString(), defaults.GetProperty("link").GetString(), defaults.GetProperty("size").GetString()));
        Assert.Equal(["thumbnail", "medium", "large"], defaults.GetProperty("sizes").EnumerateArray().Select(static s => s.GetProperty("name").GetString()));
        Assert.Equal((150, 150, true), (defaults.GetProperty("sizes")[0].GetProperty("width").GetInt32(), defaults.GetProperty("sizes")[0].GetProperty("height").GetInt32(), defaults.GetProperty("sizes")[0].GetProperty("crop").GetBoolean()));
        var saved = ApiClient.Json(await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/media", new { imageDefaultAlign = "left", imageDefaultSize = "medium" }, users.Admin, cancellationToken: Ct));
        Assert.Equal(("left", "medium"), (saved.GetProperty("imageDefaultAlign").GetString(), saved.GetProperty("imageDefaultSize").GetString()));
        // 「链接到」认 none / file / post（附件页）/ custom，别的 400
        Assert.Equal("post", ApiClient.Json(await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/media", new { imageDefaultLink = "post" }, users.Admin, cancellationToken: Ct)).GetProperty("imageDefaultLink").GetString());
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/media", new { imageDefaultLink = "attachment" }, users.Admin, cancellationToken: Ct)).StatusCode);

        // —— 步骤：编辑图片与还原走资源授权 ——
        var (photoBody, photoType) = ApiClient.Multipart("file", "photo.png", Png(400, 200), "image/png");
        var photo = ApiClient.Json(await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = photoBody, ContentType = photoType, User = users.Author }, Ct));
        var photoId = photo.GetProperty("id").GetInt64();
        var originalUrl = photo.GetProperty("url").GetString()!;

        // 别人的媒体不能编辑（投稿者没有 edit_others）；作者自己可以：翻转 + 向右转 90°
        var edit = new { operations = new object[] { new { flip = "horizontal" }, new { rotate = -90 } }, target = "all" };
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{photoId}/edit", edit, users.Contributor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{photoId}/edit", edit, null, cancellationToken: Ct)).StatusCode);
        var edited = ApiClient.Json(await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{photoId}/edit", edit, users.Author, cancellationToken: Ct));
        Assert.True(edited.GetProperty("canRestore").GetBoolean());
        Assert.Matches(@"-e\d{13}\.png$", edited.GetProperty("url").GetString());
        Assert.Equal((200, 400), (edited.GetProperty("width").GetInt32(), edited.GetProperty("height").GetInt32()));
        Assert.Contains("-e", edited.GetProperty("variants").GetProperty("thumbnail").GetProperty("url").GetString(), StringComparison.Ordinal);

        // 不合法：越界裁剪 400、未知 target 400、未知 flip 400、不存在 404
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{photoId}/edit", new { operations = new object[] { new { crop = new { x = 100, y = 100, width = 500, height = 500 } } } }, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{photoId}/edit", new { operations = new object[] { new { rotate = 90 } }, target = "half" }, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{photoId}/edit", new { operations = new object[] { new { flip = "diagonal" } } }, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", "/api/v1/media/999999/edit", edit, users.Author, cancellationToken: Ct)).StatusCode);

        // 还原：回到原件地址与尺寸
        var restored = ApiClient.Json(await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{photoId}/restore", null, users.Author, cancellationToken: Ct));
        Assert.False(restored.GetProperty("canRestore").GetBoolean());
        Assert.Equal(originalUrl, restored.GetProperty("url").GetString());
        Assert.Equal((400, 200), (restored.GetProperty("width").GetInt32(), restored.GetProperty("height").GetInt32()));
    }

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = SKColors.Red })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawRect(0, 0, width / 2f, height, paint);
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
