using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Sites;
using NetPress.Testing;
using NetPress.Users;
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
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], cancellationToken: Ct);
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
