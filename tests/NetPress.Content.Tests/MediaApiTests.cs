using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Data.PostgreSql;
using NetPress.Kernel.Shells;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Sites;
using NetPress.Testing;
using NetPress.Users;
using SkiaSharp;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>媒体 REST 的第 4 周增量：上传带「上传至」、按未附加 / 按月列、月份清单、附件显示设置的缺省，以及编辑图片与还原走资源授权。</summary>
public sealed class MediaApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 区块裁剪另存附件保留来源并遵守上传资源及父内容权限()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        var parent = (await contents.SaveAsync(new ContentDraft("post") { Title = "裁剪所在文章", AuthorId = users.Author.GetUserId() }, Ct)).Content!;
        var (body, contentType) = ApiClient.Multipart("file", "block.png", Png(400, 200), "image/png",
            ("title", "原图标题"), ("alt", "原图替代文字"), ("caption", "原图说明"), ("description", "原图描述"),
            ("attachedTo", parent.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var uploaded = await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = body, ContentType = contentType, User = users.Author }, Ct);
        Assert.Equal(StatusCodes.Status201Created, uploaded.StatusCode);
        var id = ApiClient.Json(uploaded).GetProperty("id").GetInt64();
        var original = (await library.GetAsync(id, Ct))!;

        // 来源已做过经典翻转：复制应读取当前像素，并保留还原链和全部派生文件。
        var source = await library.EditImageAsync(id, new ImageEdit([new ImageOperation { Flip = ImageFlip.Horizontal }]), Ct);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var path in original.Variants.Values.Select(static v => v.Path).Concat(source.Variants.Values.Select(static v => v.Path)).Append(original.Path).Append(source.Path).Distinct(StringComparer.Ordinal))
        {
            files.Add(path, await ReadFileAsync(store, path));
        }
        var sourceContent = (await contents.GetAsync(id, Ct))!;
        var sourceJson = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media/{id}", cancellationToken: Ct)).GetRawText();
        var publicContext = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media/{id}", users.Author, cancellationToken: Ct));
        Assert.True(!publicContext.TryGetProperty("canCreateEditedCopy", out var publicCapability) || publicCapability.ValueKind == JsonValueKind.Null);

        async Task<bool> CanCopy(long mediaId, ClaimsPrincipal? user)
        {
            var response = await ApiClient.GetAsync(site, $"/api/v1/media/{mediaId}?editContext=1", user, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            Assert.Equal("private, no-store", response.Headers.CacheControl.ToString());
            return ApiClient.Json(response).GetProperty("canCreateEditedCopy").GetBoolean();
        }
        var operations = new object[] { new { rotationDegrees = 90 }, new { crop = new { x = 10, y = 50, width = 180, height = 300 } } };
        object CopyBody(string url) => new { sourceUrl = url, operations };
        var copyUrl = $"/api/v1/media/{id}/edit-copy";
        Assert.True(await CanCopy(id, users.Author));
        Assert.False(await CanCopy(id, null));
        Assert.False(await CanCopy(id, users.Subscriber));
        Assert.False(await CanCopy(id, users.Contributor));
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", copyUrl, CopyBody(source.Url), cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", copyUrl, CopyBody(source.Url), users.Subscriber, cancellationToken: Ct)).StatusCode);

        var copiedResponse = await ApiClient.SendAsync(site, "POST", copyUrl, CopyBody(source.Url), users.Editor, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, copiedResponse.StatusCode);
        var copiedJson = ApiClient.Json(copiedResponse);
        var copiedId = copiedJson.GetProperty("id").GetInt64();
        Assert.Equal($"/api/v1/media/{copiedId}", copiedResponse.Headers.Location.ToString());
        Assert.NotEqual(id, copiedId);
        var copied = (await library.GetAsync(copiedId, Ct))!;
        Assert.NotEqual(source.Uid, copied.Uid);
        Assert.NotEqual(source.Path, copied.Path);
        Assert.NotEqual(source.Sha256, copied.Sha256);
        Assert.Equal((180, 300), (copied.Width, copied.Height));
        Assert.Equal((source.Title, source.Alt, source.Caption, source.Description, source.AttachedTo), (copied.Title, copied.Alt, copied.Caption, copied.Description, copied.AttachedTo));
        Assert.Equal(users.Editor.GetUserId(), copied.AuthorId);
        Assert.False(copied.CanRestore);
        Assert.NotEmpty(copied.Variants);
        using (var pixels = SKBitmap.Decode(await ReadFileAsync(store, copied.Path)))
        {
            // 原图右红左白，顺时针转后上白下红，裁剪坐标作用在旋转后的画布。
            Assert.Equal((180, 300), (pixels.Width, pixels.Height));
            Assert.Equal(SKColors.White, pixels.GetPixel(90, 25));
            Assert.Equal(SKColors.Red, pixels.GetPixel(90, 275));
        }
        foreach (var variant in copied.Variants.Values)
        {
            Assert.DoesNotContain(variant.Path, files.Keys);
            using var pixels = SKBitmap.Decode(await ReadFileAsync(store, variant.Path));
            Assert.Equal((variant.Width, variant.Height), (pixels.Width, pixels.Height));
        }

        // 小角度校正允许另存；显式空字符串覆盖资料，未传资料仍继承。
        var straightenedResponse = await ApiClient.SendAsync(site, "POST", copyUrl, new
        {
            sourceUrl = source.Url,
            operations = new object[] { new { rotationDegrees = 45 } },
            title = "校正副本",
            alt = "",
            caption = "副本说明",
            description = "副本描述",
        }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, straightenedResponse.StatusCode);
        var straightened = (await library.GetAsync(ApiClient.Json(straightenedResponse).GetProperty("id").GetInt64(), Ct))!;
        Assert.Equal((425, 425), (straightened.Width, straightened.Height));
        Assert.Equal(("校正副本", "", "副本说明", "副本描述"), (straightened.Title, straightened.Alt, straightened.Caption, straightened.Description));
        await Assert.ThrowsAsync<ContentException>(() => library.EditImageAsync(id, new ImageEdit([new ImageOperation { Rotate = 45 }]), Ct));

        // 既有上传能力也必须能编辑来源；能编辑来源但缺上传能力也不能另存。
        var other = (await library.UploadAsync(new MediaUpload { FileName = "other.png", Content = new MemoryStream(Png(40, 30)), AuthorId = users.Editor.GetUserId() }, Ct)).Item!;
        var noUpload = (await library.UploadAsync(new MediaUpload { FileName = "contributor.png", Content = new MemoryStream(Png(40, 30)), AuthorId = users.Contributor.GetUserId() }, Ct)).Item!;
        Assert.False(await CanCopy(other.Id, users.Author));
        Assert.False(await CanCopy(noUpload.Id, users.Contributor));
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{other.Id}/edit-copy", CopyBody(other.Url), users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{noUpload.Id}/edit-copy", CopyBody(noUpload.Url), users.Contributor, cancellationToken: Ct)).StatusCode);

        var otherParent = (await contents.SaveAsync(new ContentDraft("post") { Title = "他人私稿", AuthorId = users.Editor.GetUserId() }, Ct)).Content!;
        var attached = (await library.UploadAsync(new MediaUpload { FileName = "attached.png", Content = new MemoryStream(Png(40, 30)), AuthorId = users.Author.GetUserId(), AttachedTo = otherParent.Id }, Ct)).Item!;
        Assert.False(await CanCopy(attached.Id, users.Author));
        Assert.True(await CanCopy(attached.Id, users.Editor));
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{attached.Id}/edit-copy", CopyBody(attached.Url), users.Author, cancellationToken: Ct)).StatusCode);

        site.Shell.Services.GetRequiredService<MediaOptions>().AllowSvg = true;
        var vectorResult = await library.UploadAsync(new MediaUpload { FileName = "vector.svg", Content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"30\"><rect width=\"40\" height=\"30\"/></svg>")), AuthorId = users.Author.GetUserId() }, Ct);
        Assert.False(vectorResult.Vetoed, string.Join("；", vectorResult.Messages));
        var vector = vectorResult.Item!;
        Assert.False(await CanCopy(vector.Id, users.Author));
        var total = (await library.QueryAsync(new MediaQuery(), Ct)).Total;
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", $"/api/v1/media/{vector.Id}/edit-copy", CopyBody(vector.Url), users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", copyUrl, CopyBody(original.Url), users.Author, cancellationToken: Ct)).StatusCode);
        foreach (var crop in new[] { new { x = -1, y = 0, width = 10, height = 10 }, new { x = 0, y = 0, width = 0, height = 10 }, new { x = 390, y = 0, width = 20, height = 10 } })
        {
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "POST", copyUrl, new { sourceUrl = source.Url, operations = new object[] { new { crop } } }, users.Author, cancellationToken: Ct)).StatusCode);
        }
        Assert.Equal(total, (await library.QueryAsync(new MediaQuery(), Ct)).Total);

        // 成功和失败都不改来源文件、资料、还原链与内容版本。
        Assert.Equal(source, await library.GetAsync(id, Ct));
        Assert.Equal(sourceContent.Version, (await contents.GetAsync(id, Ct))!.Version);
        Assert.Equal(sourceJson, ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media/{id}", cancellationToken: Ct)).GetRawText());
        foreach (var (path, bytes) in files)
        {
            Assert.Equal(bytes, await ReadFileAsync(store, path));
        }

        // 仅修改资料沿用原 ID，一次保存四字段，所有像素和派生保持原样。
        var updatedResponse = await ApiClient.SendAsync(site, "PATCH", $"/api/v1/media/{id}", new
        {
            title = "资料标题",
            alt = "资料替代文字",
            caption = "资料说明",
            description = "资料描述",
        }, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, updatedResponse.StatusCode);
        Assert.Equal(id, ApiClient.Json(updatedResponse).GetProperty("id").GetInt64());
        var updated = (await library.GetAsync(id, Ct))!;
        Assert.Equal(("资料标题", "资料替代文字", "资料说明", "资料描述"), (updated.Title, updated.Alt, updated.Caption, updated.Description));
        Assert.Equal(source with { Title = updated.Title, Alt = updated.Alt, Caption = updated.Caption, Description = updated.Description }, updated);
        Assert.Equal(total, (await library.QueryAsync(new MediaQuery(), Ct)).Total);
        foreach (var (path, bytes) in files)
        {
            Assert.Equal(bytes, await ReadFileAsync(store, path));
        }
    }

    private static async Task<byte[]> ReadFileAsync(IFileStore store, string path)
    {
        await using var stream = await store.OpenReadAsync(path, Ct);
        Assert.NotNull(stream);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, Ct);
        return buffer.ToArray();
    }

    [Fact]
    public async Task 上传至月份显示设置与编辑图片还原()
    {
        await using var postgres = Environment.GetEnvironmentVariable("NETPRESS_SITE_LOGO_POSTGRES") == "1"
            ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (postgres is not null)
        {
            await postgres.StartAsync(Ct);
        }
        await using var factory = postgres is null ? new SiteFactory() :
            new SiteFactory(new PostgreSqlDatabaseProvider(), postgres.GetConnectionString());
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], null, null, null, install: true, Ct,
            services => services.AddSingleton<IWebHostEnvironment>(new MediaWebEnvironment()));
        var users = await TestUsers.CreateAsync(site, Ct);
        long postId;
        long privatePostId;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            postId = (await contents.SaveAsync(new ContentDraft("post") { Title = "游记", Slug = "trip", Status = ContentStatus.Published, AuthorId = users.Author.GetUserId() }, Ct)).Content!.Id;
            privatePostId = (await contents.SaveAsync(new ContentDraft("post") { Title = "其他作者的草稿", AuthorId = users.Editor.GetUserId() }, Ct)).Content!.Id;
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
        var (forbiddenBody, forbiddenType) = ApiClient.Multipart("file", "denied.png", Png(40, 30), "image/png", ("attachedTo", privatePostId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = forbiddenBody, ContentType = forbiddenType, User = users.Author }, Ct)).StatusCode);
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media?attachedTo={privatePostId}", cancellationToken: Ct)).GetProperty("total").GetInt32());

        // 列表筛选：未附加的没有它；挂在那篇下的有它；按月（时钟在 2026-01）
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?unattached=1", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media?attachedTo={postId}", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?month=202601", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?mime=video%2F&mime=image%2F", cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/media?mime=video%2F&mime=audio%2F", cancellationToken: Ct)).GetProperty("total").GetInt32());
        const string mine = "/api/v1/media?mime=video%2F&mime=image%2F&mine=1";
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, mine, cancellationToken: Ct)).StatusCode);
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, mine, users.Author, cancellationToken: Ct)).GetProperty("total").GetInt32());
        Assert.Equal(0, ApiClient.Json(await ApiClient.GetAsync(site, mine, users.Editor, cancellationToken: Ct)).GetProperty("total").GetInt32());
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

        // —— 步骤：引用按附件编辑权限进入，再按内容编辑权限过滤，不把「上传至」当作实际引用 ——
        var usagesUrl = $"/api/v1/media/{photoId}/usages";
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, usagesUrl, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, usagesUrl, users.Contributor, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, usagesUrl, users.Subscriber, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/media/999999/usages", users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, $"/api/v1/media/{postId}/usages", users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl, users.Author, cancellationToken: Ct)).GetProperty("items").EnumerateArray());
        var derivativeUrl = restored.GetProperty("variants").GetProperty("thumbnail").GetProperty("url").GetString()!;
        Content multiple;
        Content ownDraft;
        Content otherDraft;
        Content fieldUsage;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var absoluteMediaUrl = new Uri(new Uri(scope.ServiceProvider.GetRequiredService<ISiteInfo>().Current.Url), originalUrl);
            var externalUrl = new Uri(new Uri("https://other.invalid"), absoluteMediaUrl.AbsolutePath).AbsoluteUri;
            async Task<Content> Save(ContentDraft draft)
            {
                var result = await contents.SaveAsync(draft, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
                return result.Content!;
            }
            multiple = await Save(new ContentDraft("post")
            {
                Title = "特色图和嵌套图集",
                AuthorId = users.Author.GetUserId(),
                FeaturedMediaId = photoId,
                Body = new BlockTree
                {
                    Blocks = [new Block { Type = "core/group", Children = [
                    new Block { Type = "core/gallery", Attrs = JsonSerializer.SerializeToElement(new { items = new[] { photoId, photoId } }) },
                    new Block { Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { media = photoId, src = originalUrl }) },
                ] }]
                },
            });
            ownDraft = await Save(new ContentDraft("post")
            {
                Title = "作者私稿经典派生图",
                AuthorId = users.Author.GetUserId(),
                Body = new BlockTree { Blocks = [new Block { Type = "core/freeform", Attrs = JsonSerializer.SerializeToElement(new { html = $"<p><img src=\"{derivativeUrl}\" srcset=\"{derivativeUrl} 150w, {originalUrl} 400w\"></p>" }) }] },
            });
            otherDraft = await Save(new ContentDraft("post")
            {
                Title = "他人私稿",
                AuthorId = users.Contributor.GetUserId(),
                Body = new BlockTree { Blocks = [new Block { Type = "core/html", Attrs = JsonSerializer.SerializeToElement(new { html = $"<img src=\"{originalUrl}\">" }) }] },
            });
            fieldUsage = await Save(new ContentDraft("event")
            {
                Title = "字段引用",
                Fields = new Dictionary<string, JsonElement>
                {
                    ["starts_at"] = JsonSerializer.SerializeToElement("2026-01-10T00:00:00Z"),
                    ["poster"] = JsonSerializer.SerializeToElement(photoId),
                    ["site"] = JsonSerializer.SerializeToElement(absoluteMediaUrl.AbsoluteUri),
                    ["notes"] = JsonSerializer.SerializeToElement($"<img src=\"{derivativeUrl}\">"),
                },
            });
            await Save(new ContentDraft("event")
            {
                Title = "普通数字与外站同路径不算引用",
                Fields = new Dictionary<string, JsonElement>
                {
                    ["starts_at"] = JsonSerializer.SerializeToElement("2026-01-10T00:00:00Z"),
                    ["capacity"] = JsonSerializer.SerializeToElement(photoId),
                    ["plain"] = JsonSerializer.SerializeToElement(originalUrl),
                    ["site"] = JsonSerializer.SerializeToElement(externalUrl),
                },
                Body = new BlockTree
                {
                    Blocks = [
                    new Block { Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(new { text = photoId.ToString(System.Globalization.CultureInfo.InvariantCulture) }) },
                    new Block { Type = "core/html", Attrs = JsonSerializer.SerializeToElement(new { html = $"<img src=\"{externalUrl}\">" }) },
                ]
                },
            });
        }
        var adminUsages = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl, users.Admin, cancellationToken: Ct));
        Assert.Equal(new[] { multiple.Id, ownDraft.Id, otherDraft.Id, fieldUsage.Id }, adminUsages.GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("id").GetInt64()));
        Assert.Equal(JsonValueKind.Null, adminUsages.GetProperty("nextAfter").ValueKind);
        var combinedUsage = adminUsages.GetProperty("items")[0];
        Assert.Equal("post", combinedUsage.GetProperty("type").GetString());
        Assert.Equal("特色图和嵌套图集", combinedUsage.GetProperty("title").GetString());
        Assert.True(combinedUsage.GetProperty("featured").GetBoolean());
        Assert.Empty(combinedUsage.GetProperty("fields").EnumerateArray());
        Assert.Equal(new[] { "1.1", "1.2" }, combinedUsage.GetProperty("blocks").EnumerateArray().Select(static value => value.GetString()));
        Assert.Equal(new[] { "poster", "site", "notes" }, adminUsages.GetProperty("items")[3].GetProperty("fields").EnumerateArray().Select(static value => value.GetString()));
        var authorUsages = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl, users.Author, cancellationToken: Ct));
        Assert.Equal(new[] { multiple.Id, ownDraft.Id }, authorUsages.GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("id").GetInt64()));

        // 游标按内容 ID 排序，同篇多处引用不重复占页；不可见私稿也不能泄露为分页项目。
        var firstPage = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl + "?limit=2", users.Admin, cancellationToken: Ct));
        Assert.Equal(2, firstPage.GetProperty("items").GetArrayLength());
        Assert.Equal(ownDraft.Id, firstPage.GetProperty("nextAfter").GetInt64());
        var secondPage = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl + $"?limit=2&after={ownDraft.Id}", users.Admin, cancellationToken: Ct));
        Assert.Equal(new[] { otherDraft.Id, fieldUsage.Id }, secondPage.GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("id").GetInt64()));
        Assert.Equal(JsonValueKind.Null, secondPage.GetProperty("nextAfter").ValueKind);
        var authorFirst = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl + "?limit=1", users.Author, cancellationToken: Ct));
        Assert.Equal(multiple.Id, authorFirst.GetProperty("nextAfter").GetInt64());
        var authorLast = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl + $"?limit=1&after={multiple.Id}", users.Author, cancellationToken: Ct));
        Assert.Equal(ownDraft.Id, Assert.Single(authorLast.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        Assert.Equal(JsonValueKind.Null, authorLast.GetProperty("nextAfter").ValueKind);
        var clampedPage = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl + "?after=-1&limit=0", users.Admin, cancellationToken: Ct));
        Assert.Equal(multiple.Id, Assert.Single(clampedPage.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        var defaultPage = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl + "?after=bad&limit=bad", users.Admin, cancellationToken: Ct));
        Assert.Equal(4, defaultPage.GetProperty("items").GetArrayLength());
        var emptyPage = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl + "?after=9223372036854775807", users.Admin, cancellationToken: Ct));
        Assert.Empty(emptyPage.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, emptyPage.GetProperty("nextAfter").ValueKind);

        // 只检查当前版本，正文移除、特色图取消或文章删除后不从修订恢复引用。
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            Assert.False((await contents.SaveAsync(multiple.ToDraft() with { FeaturedMediaId = null, Body = BlockTree.Empty }, Ct)).Vetoed);
            Assert.True(await contents.DeleteAsync(ownDraft.Id, Ct));
        }
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl, users.Author, cancellationToken: Ct)).GetProperty("items").EnumerateArray());
        var remaining = ApiClient.Json(await ApiClient.GetAsync(site, usagesUrl, users.Admin, cancellationToken: Ct));
        Assert.Equal(new[] { otherDraft.Id, fieldUsage.Id }, remaining.GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("id").GetInt64()));

        // 真实旧库升级：站点、用户、正文和附件先存在，再应用新增图片外键的迁移。
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var before = await db.Sites.AsNoTracking().SingleAsync(Ct);
            var contentCount = await db.Contents.CountAsync(Ct);
            var mediaCount = await db.MediaFiles.CountAsync(Ct);
            var userCount = await db.Users.CountAsync(Ct);
            var migrations = db.Database.GetMigrations().ToArray();
            var identityMigration = Array.FindIndex(migrations, migration => migration.EndsWith("_SiteIdentityImages", StringComparison.Ordinal));
            Assert.InRange(identityMigration, 1, migrations.Length - 1);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(migrations[identityMigration - 1], Ct);
            Assert.DoesNotContain(migrations[identityMigration], await db.Database.GetAppliedMigrationsAsync(Ct));
            Assert.Equal(before.Name, await db.Database.SqlQuery<string>($"SELECT name AS \"Value\" FROM sites").SingleAsync(Ct));
            await migrator.MigrateAsync(migrations[^1], Ct);
            var after = await db.Sites.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((before.Id, before.Uid, before.Name, before.Description, before.PrimaryUrl, before.Locale, before.TimeZone, before.Version, before.CreatedAt, before.UpdatedAt),
                (after.Id, after.Uid, after.Name, after.Description, after.PrimaryUrl, after.Locale, after.TimeZone, after.Version, after.CreatedAt, after.UpdatedAt));
            Assert.Null(after.LogoId);
            Assert.Null(after.IconId);
            Assert.Equal(contentCount, await db.Contents.CountAsync(Ct));
            Assert.Equal(mediaCount, await db.MediaFiles.CountAsync(Ct));
            Assert.Equal(userCount, await db.Users.CountAsync(Ct));
        }

        const string identityUrl = "/api/v1/settings/site/identity";
        async Task<JsonElement> SiteIdentity() => ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/settings/site", cancellationToken: Ct));
        async Task PatchIdentity(object body, int status, ClaimsPrincipal? user) => Assert.Equal(status,
            (await ApiClient.SendAsync(site, "PATCH", identityUrl, body, user, cancellationToken: Ct)).StatusCode);
        async Task AssertImages(long logo, long icon)
        {
            var current = await SiteIdentity();
            Assert.Equal(logo, current.GetProperty("logoId").GetInt64());
            Assert.Equal(icon, current.GetProperty("iconId").GetInt64());
        }
        await AssertImages(0, 0);
        var selectLogo = new { logoId = photoId, previousLogoId = 0 };
        await PatchIdentity(selectLogo, StatusCodes.Status401Unauthorized, null);
        foreach (var user in new[] { users.Editor, users.Author, users.Contributor, users.Subscriber })
        {
            await PatchIdentity(selectLogo, StatusCodes.Status403Forbidden, user);
        }
        foreach (var invalid in new object[]
        {
            new { logoId = photoId }, new { previousLogoId = 0 }, new { iconId = mediaId }, new { previousIconId = 0 },
            new { logoId = -1, previousLogoId = 0 }, new { iconId = mediaId, previousIconId = -1 },
            new { logoId = 999999, previousLogoId = 0 }, new { iconId = postId, previousIconId = 0 },
        })
        {
            await PatchIdentity(invalid, StatusCodes.Status400BadRequest, users.Admin);
        }
        // 即使测试宿主启用 ThrowOnBadRequest，绑定错误也由统一边界翻译成安全的 400。
        var malformed = await ApiClient.SendAsync(site, "PATCH", identityUrl,
            new { logoId = "0; DROP TABLE sites;--", previousLogoId = 0 }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, malformed.StatusCode);
        Assert.Equal("Errors.BadRequest", ApiClient.Json(malformed).GetProperty("code").GetString());
        Assert.DoesNotContain("DROP TABLE", malformed.Body, StringComparison.Ordinal);
        await AssertImages(0, 0);

        // 非图片附件不能被选作标识；验证失败也不能落库同一请求里的标题和另一张图。
        var (documentBody, documentType) = ApiClient.Multipart("file", "document.pdf", "%PDF-1.4\n%%EOF"u8.ToArray(), "application/pdf");
        var documentResponse = await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = documentBody, ContentType = documentType, User = users.Admin }, Ct);
        Assert.Equal(StatusCodes.Status201Created, documentResponse.StatusCode);
        var documentId = ApiClient.Json(documentResponse).GetProperty("id").GetInt64();
        var initialIdentity = await SiteIdentity();
        var initialName = initialIdentity.GetProperty("name").GetString()!;
        await PatchIdentity(new { name = "不应写入", previousName = initialName, logoId = photoId, previousLogoId = 0, iconId = documentId, previousIconId = 0 }, StatusCodes.Status400BadRequest, users.Admin);
        await AssertImages(0, 0);
        Assert.Equal(initialName, (await SiteIdentity()).GetProperty("name").GetString());

        const string quotedName = "站点' ; DROP TABLE sites;--";
        await PatchIdentity(new { name = quotedName, previousName = initialName, logoId = photoId, previousLogoId = 0, iconId = mediaId, previousIconId = 0 }, StatusCodes.Status200OK, users.Admin);
        await AssertImages(photoId, mediaId);
        Assert.Equal(quotedName, (await SiteIdentity()).GetProperty("name").GetString());
        await PatchIdentity(new { name = "冲突不能部分写入", previousName = quotedName, logoId = mediaId, previousLogoId = 0, iconId = 0, previousIconId = mediaId }, StatusCodes.Status409Conflict, users.Admin);
        await AssertImages(photoId, mediaId);
        Assert.Equal(quotedName, (await SiteIdentity()).GetProperty("name").GetString());
        await PatchIdentity(new { logoId = 0, previousLogoId = photoId }, StatusCodes.Status200OK, users.Admin);
        await AssertImages(0, mediaId);
        await PatchIdentity(new { logoId = photoId, previousLogoId = 0 }, StatusCodes.Status200OK, users.Admin);
        await PatchIdentity(new { iconId = photoId, previousIconId = 0 }, StatusCodes.Status409Conflict, users.Admin);
        await PatchIdentity(new { iconId = 0, previousIconId = mediaId }, StatusCodes.Status200OK, users.Admin);
        await AssertImages(photoId, 0);
        await PatchIdentity(new { iconId = mediaId, previousIconId = 0 }, StatusCodes.Status200OK, users.Admin);

        // 数据库直接删附件验证迁移 SET NULL；随后 REST 删除验证站点快照立即刷新。
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            Assert.Equal(1, await db.MediaFiles.Where(m => m.ContentId == mediaId).ExecuteDeleteAsync(Ct));
            var current = await db.Sites.AsNoTracking().SingleAsync(Ct);
            Assert.Equal(photoId, current.LogoId);
            Assert.Null(current.IconId);
            await transaction.RollbackAsync(Ct);
        }
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/media/{photoId}", null, users.Admin, cancellationToken: Ct)).StatusCode);
        await AssertImages(0, mediaId);
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/media/{mediaId}", null, users.Admin, cancellationToken: Ct)).StatusCode);
        await AssertImages(0, 0);
        await PatchIdentity(new { logoId = photoId, previousLogoId = 0 }, StatusCodes.Status400BadRequest, users.Admin);

        await AssertNativeFileDownloadsAsync(site, users);
    }

    /// <summary>上传、保存与匿名下载使用同一站点的真实管线；微型签名只证明识别和保存，不证明格式可解码。</summary>
    private static async Task AssertNativeFileDownloadsAsync(TestSite site, TestUsers users)
    {
        await using var scope = site.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        var failures = new List<string>();
        async Task Check(string name, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failures.Add($"{name}：{error.Message}");
            }
        }

        async Task<TestResponse> Upload(string name, byte[] bytes, ClaimsPrincipal? user, params (string Name, string Value)[] fields)
        {
            // 故意谎报图片类型：落库和下载类型必须来自内容及受支持的扩展规则。
            var (body, contentType) = ApiClient.Multipart("file", name, bytes, "image/png", fields);
            return await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = body, ContentType = contentType, User = user }, Ct);
        }

        async Task Accept(string name, byte[] bytes, string mime, bool attachment, ClaimsPrincipal user, string? extension = null, params (string Name, string Value)[] fields)
        {
            var response = await Upload(name, bytes, user, fields);
            Assert.Equal(StatusCodes.Status201Created, response.StatusCode);
            var item = await library.GetAsync(ApiClient.Json(response).GetProperty("id").GetInt64(), Ct);
            Assert.NotNull(item);
            Assert.Equal(mime, item.MimeType);
            Assert.EndsWith("." + (extension ?? Path.GetExtension(name)[1..]), item.Path, StringComparison.Ordinal);
            Assert.Equal(bytes, await ReadFileAsync(store, item.Path));
            var (status, headers, downloaded) = await DownloadBytesAsync(site, item.Url);
            Assert.Equal(StatusCodes.Status200OK, status);
            Assert.Equal(mime, headers.ContentType.ToString());
            Assert.Equal("nosniff", headers["X-Content-Type-Options"].ToString());
            Assert.Equal(attachment ? "attachment" : "", headers.ContentDisposition.ToString());
            Assert.Equal(bytes, downloaded);
        }

        // 文本须通过编码与控制字符校验；UTF-16 带 BOM，原字节不能被重新编码。
        byte[] Utf16(string text, bool bigEndian = false)
        {
            var encoding = new UnicodeEncoding(bigEndian, byteOrderMark: true);
            return [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
        }
        var tar = new byte[512];
        "ustar"u8.CopyTo(tar.AsSpan(257));
        var bmp = new byte[26];
        "BM"u8.CopyTo(bmp);
        var cases = new List<(string Name, byte[] Bytes, string Mime, bool Attachment)>
        {
            ("utf8.txt", Encoding.UTF8.GetBytes("媒体附件\n原字节"), "text/plain", false),
            ("utf16.txt", Utf16("媒体附件\r\n原字节"), "text/plain", false),
            ("utf8.csv", Encoding.UTF8.GetBytes("姓名,数量\r\n甲,2"), "text/csv", false),
            ("utf16.csv", Utf16("姓名,数量\r\n甲,2"), "text/csv", false),
            ("utf8.tsv", Encoding.UTF8.GetBytes("姓名\t数量\n甲\t2"), "text/tab-separated-values", false),
            ("utf16.tsv", Utf16("姓名\t数量\n甲\t2", bigEndian: true), "text/tab-separated-values", false),
            ("utf8.ics", Encoding.UTF8.GetBytes("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR"), "text/calendar", false),
            ("utf16.ics", Utf16("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR"), "text/calendar", false),
            ("style.css", "body { color: red; }"u8.ToArray(), "text/css", false),
            ("captions.dfxp", "<tt xmlns=\"http://www.w3.org/ns/ttml\"><body/></tt>"u8.ToArray(), "application/ttaf+xml", true),
            ("archive.7z", [0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c, 0, 4], "application/x-7z-compressed", true),
            ("archive.gz", [0x1f, 0x8b, 8, 0, 0, 0, 0, 0], "application/x-gzip", true),
            ("archive.tar", tar, "application/x-tar", true),
            ("legacy.doc", [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1], "application/msword", true),
            ("legacy.xls", [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1], "application/vnd.ms-excel", true),
            ("ordinary.mpp", [0, 0xff, 1, 2], "application/vnd.ms-project", true),
            ("bytecode.class", [0xca, 0xfe, 0xba, 0xbe, 0, 0, 0, 52], "application/java", true),
            ("design.psd", "8BPS\0\x01"u8.ToArray(), "application/octet-stream", true),
            ("design.xcf", "gimp xcf v001\0"u8.ToArray(), "application/octet-stream", true),
            ("bitmap.bmp", bmp, "image/bmp", false),
            ("scan.tif", [0x49, 0x49, 0x2a, 0, 8, 0, 0, 0], "image/tiff", false),
            ("favicon.ico", [0, 0, 1, 0, 1, 0], "image/x-icon", false),
            ("mobile.3gp", [0, 0, 0, 12, 0x66, 0x74, 0x79, 0x70, 0x33, 0x67, 0x70, 0x34], "video/3gpp", false),
            ("document.pdf", "%PDF-1.4\n%%EOF"u8.ToArray(), "application/pdf", false),
            ("generic.zip", Package(("note.txt", "普通档案")), "application/zip", true),
        };

        // 结构证据与文件用途独立：主 part 的类型和实际 entry 都必须成立。
        foreach (var (extension, mime, part, mainType) in new[]
        {
            ("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"),
            ("docm", "application/vnd.ms-word.document.macroEnabled.12", "word/document.xml", "application/vnd.ms-word.document.macroEnabled.main+xml"),
            ("dotx", "application/vnd.openxmlformats-officedocument.wordprocessingml.template", "word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml"),
            ("dotm", "application/vnd.ms-word.template.macroEnabled.12", "word/document.xml", "application/vnd.ms-word.template.macroEnabledTemplate.main+xml"),
            ("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),
            ("xlsm", "application/vnd.ms-excel.sheet.macroEnabled.12", "xl/workbook.xml", "application/vnd.ms-excel.sheet.macroEnabled.main+xml"),
            ("pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation", "ppt/presentation.xml", "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"),
            ("potm", "application/vnd.ms-powerpoint.template.macroEnabled.12", "ppt/presentation.xml", "application/vnd.ms-powerpoint.template.macroEnabled.main+xml"),
        })
        {
            var types = $"<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Override PartName=\"/{part}\" ContentType=\"{mainType}\"/></Types>";
            cases.Add(("office." + extension, Package(("[Content_Types].xml", types), (part, "<document/>")), mime, true));
        }
        cases.Add(("open.odt", Package(("mimetype", "application/vnd.oasis.opendocument.text"), ("content.xml", "<document/>")), "application/vnd.oasis.opendocument.text", true));
        cases.Add(("native.pages", Package(("Index/Document.iwa", "native")), "application/vnd.apple.pages", true));
        cases.Add(("native.key", Package(("index.apxl", "<presentation/>")), "application/vnd.apple.keynote", true));
        cases.Add(("native.numbers", Package(("index.xml", "<document/>")), "application/vnd.apple.numbers", true));
        foreach (var sample in cases)
        {
            await Check(sample.Name, () => Accept(sample.Name, sample.Bytes, sample.Mime, sample.Attachment, users.Author));
        }

        // 无效包只可保为通用 ZIP，不能借扩展名冒充 Office、ODF 或 Apple 文档。
        var wordType = "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>";
        foreach (var (name, bytes) in new[]
        {
            ("generic.docx", Package(("note.txt", "not office"))),
            ("missing-part.docx", Package(("[Content_Types].xml", wordType))),
            ("wrong-family.xlsx", Package(("[Content_Types].xml", wordType), ("word/document.xml", "<document/>"))),
            ("wrong-mime.odt", Package(("mimetype", "application/vnd.oasis.opendocument.spreadsheet"))),
            ("fake.pages", Package(("note.txt", "not apple"))),
            ("broken.docx", new byte[] { 0x50, 0x4b, 3, 4, 0, 1, 2 }),
            ("empty.docx", Package()),
            ("xml-error.docx", Package(("[Content_Types].xml", "<Types"))),
        })
        {
            await Check(name, () => Accept(name, bytes, "application/zip", true, users.Author, extension: "zip"));
        }

        foreach (var (name, bytes) in new (string, byte[])[]
        {
            ("forged.exe", "MZ executable"u8.ToArray()),
            ("forged.php", "<?php echo 'unsafe';"u8.ToArray()),
            ("forged.csv", [0, 0xff, 1]),
            ("odd-utf16.csv", [0xff, 0xfe, 0x41]),
            ("control-utf16.txt", [0xff, 0xfe, 1, 0]),
            ("broken-utf16.ics", Utf16("BEGIN:VCALENDAR\r\n无结束标记")),
            ("forged.doc", "MZ executable"u8.ToArray()),
            ("forged.xls", [0x7f, 0x45, 0x4c, 0x46]),
            ("dtd.dfxp", "<!DOCTYPE tt [<!ENTITY x 'unsafe'>]><tt>&x;</tt>"u8.ToArray()),
        })
        {
            await Check(name + "REST拒绝且不抛异常", async () =>
                Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await Upload(name, bytes, users.Admin)).StatusCode));
        }

        // 权限来自真实用户能力；表单的大小写 flag 都不得抬高或降低能力。
        foreach (var (name, bytes, mime) in new[]
        {
            ("active.html", "<!doctype html><html><body>附件</body></html>"u8.ToArray(), "text/html"),
            ("active.js", "window.netpress = '附件';"u8.ToArray(), "application/javascript"),
        })
        {
            await Check(name + "管理员真实能力", () => Accept(name, bytes, mime, false, users.Admin));
            await Check(name + "伪造否不降低真实能力", () => Accept(name, bytes, mime, false, users.Admin, null, ("allowUnfilteredHtml", "false")));
            foreach (var user in new[] { users.Editor, users.Author })
            {
                await Check(name + user.Identity!.Name + "不能伪造权限", async () =>
                {
                    var rejected = await Upload(name, bytes, user, ("allowUnfilteredHtml", "true"), ("AllowUnfilteredHtml", "true"));
                    Assert.Equal(StatusCodes.Status422UnprocessableEntity, rejected.StatusCode);
                });
            }
            await Check(name + "匿名", async () => Assert.Equal(StatusCodes.Status401Unauthorized, (await Upload(name, bytes, null)).StatusCode));
            await Check(name + "无上传能力", async () => Assert.Equal(StatusCodes.Status403Forbidden, (await Upload(name, bytes, users.Subscriber)).StatusCode));
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>生成测试所需的最小 ZIP 容器，不依赖忽略目录里的外部文件。</summary>
    private static byte[] Package(params (string Path, string Text)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in entries)
            {
                using var output = archive.CreateEntry(path).Open();
                output.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return buffer.ToArray();
    }

    /// <summary>保留响应二进制字节，通过真实 Shell 管线读取上传目录。</summary>
    private static async Task<(int Status, IHeaderDictionary Headers, byte[] Bytes)> DownloadBytesAsync(TestSite site, string url)
    {
        var context = new DefaultHttpContext { RequestServices = site.HostServices, RequestAborted = Ct };
        context.Request.Method = "GET";
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = Uri.TryCreate(url, UriKind.Absolute, out var absolute) ? absolute.AbsolutePath : url;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        var accessor = site.HostServices.GetService<IHttpContextAccessor>();
        var previous = accessor?.HttpContext;
        accessor?.HttpContext = context;
        try
        {
            await new ShellMiddleware(static http =>
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }, site.ShellHost).InvokeAsync(context);
            return (context.Response.StatusCode, context.Response.Headers, buffer.ToArray());
        }
        finally
        {
            accessor?.HttpContext = previous;
        }
    }

    /// <summary>启用现有场景宿主的真实上传静态文件管线。</summary>
    private sealed class MediaWebEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = typeof(MediaApiTests).Assembly.GetName().Name!;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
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
