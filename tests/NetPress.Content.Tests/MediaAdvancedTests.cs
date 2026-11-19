using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Media;
using NetPress.Modules.Posts;
using SkiaSharp;

namespace NetPress.Contents.Tests;

/// <summary>
/// 媒体进阶（41 §三 第 4 周）：「上传至」（挂内容、解开、筛选、内容删了自动解开）、编辑图片（裁剪 / 旋转 / 翻转 / 缩放，另存 -e 文件、派生重做、
/// 只换缩略图）与还原原始图片；按月（清单与筛选按站点时区）。
/// </summary>
public sealed class MediaAdvancedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 上传至附加分离与编辑图片另存还原只换缩略图()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();

        // —— 步骤：上传至能挂能解开能筛选，内容删了自动解开 ——
        var post = (await contents.SaveAsync(new ContentDraft("post") { Title = "游记", Slug = "trip", Status = ContentStatus.Published }, Ct)).Content!;

        // 从编辑器里上传：记下那篇；挂到不存在的或挂到媒体上都拒
        var attached = (await library.UploadAsync(new MediaUpload { FileName = "a.png", Content = new MemoryStream(Png(40, 30)), AttachedTo = post.Id }, Ct)).Item!;
        var loose = (await library.UploadAsync(new MediaUpload { FileName = "b.png", Content = new MemoryStream(Png(40, 30)) }, Ct)).Item!;
        Assert.Equal(post.Id, attached.AttachedTo);
        Assert.Null(loose.AttachedTo);
        Assert.True((await library.UploadAsync(new MediaUpload { FileName = "c.png", Content = new MemoryStream(Png(40, 30)), AttachedTo = 999_999 }, Ct)).Vetoed);
        Assert.True((await library.UploadAsync(new MediaUpload { FileName = "d.png", Content = new MemoryStream(Png(40, 30)), AttachedTo = loose.Id }, Ct)).Vetoed);

        // 筛选：挂在这篇下的 / 没挂的
        Assert.Equal([attached.Id], (await library.QueryAsync(new MediaQuery { AttachedTo = post.Id }, Ct)).Items.Select(static m => m.Id));
        Assert.Equal([loose.Id], (await library.QueryAsync(new MediaQuery { Unattached = true }, Ct)).Items.Select(static m => m.Id));

        // 附加 / 分离（WordPress 的 attach / detach）
        Assert.Equal(post.Id, (await library.AttachAsync(loose.Id, post.Id, Ct)).AttachedTo);
        Assert.Null((await library.AttachAsync(loose.Id, null, Ct)).AttachedTo);
        await Assert.ThrowsAsync<ContentNotFoundException>(() => library.AttachAsync(loose.Id, 999_999, Ct));
        await Assert.ThrowsAsync<ContentException>(() => library.AttachAsync(loose.Id, attached.Id, Ct));

        // 那篇删了：挂着的媒体自动解开，文件还在
        await contents.DeleteAsync(post.Id, Ct);
        var orphan = await library.GetAsync(attached.Id, Ct);
        Assert.NotNull(orphan);
        Assert.Null(orphan.AttachedTo);

        // —— 步骤：编辑图片另存、派生重做并可还原 ——
        var item = (await library.UploadAsync(new MediaUpload { FileName = "photo.png", Content = new MemoryStream(Png(400, 200)) }, Ct)).Item!;
        Assert.False(item.CanRestore);
        Assert.Equal("2026/01/photo.png", item.Path);

        // 固定时钟下预占全部随机候选：保证撞名，原件必须递增 -e 数字，已有字节不能覆盖。
        var editSecond = factory.Fixture.Clock.GetUtcNow().ToUnixTimeSeconds() * 1000;
        var occupied = Png(2, 2);
        for (var suffix = 100; suffix < 1000; suffix++)
        {
            using var stream = new MemoryStream(occupied, writable: false);
            await store.SaveAsync(string.Create(CultureInfo.InvariantCulture, $"2026/01/photo-e{editSecond + suffix}.png"), stream, Ct);
        }

        // 水平翻转：另存成 {主干}-e{13 位}.png，原件记下、派生重做（名字带 -e）；左上角从红变白
        var flipped = await library.EditImageAsync(item.Id, new ImageEdit([new ImageOperation { Flip = ImageFlip.Horizontal }]), Ct);
        Assert.Matches(@"^2026/01/photo-e\d{13}\.png$", flipped.Path);
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"2026/01/photo-e{editSecond + 1000}.png"), flipped.Path);
        for (var suffix = 100; suffix < 1000; suffix++)
        {
            await using var stream = (await store.OpenReadAsync(string.Create(CultureInfo.InvariantCulture, $"2026/01/photo-e{editSecond + suffix}.png"), Ct))!;
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, Ct);
            Assert.Equal(occupied, buffer.ToArray());
        }

        Assert.Equal("2026/01/photo.png", flipped.OriginalPath);
        Assert.True(flipped.CanRestore);
        Assert.Equal((400, 200), (flipped.Width, flipped.Height));
        Assert.All(flipped.Variants.Values, static v => Assert.Contains("-e", v.Path, StringComparison.Ordinal));
        Assert.Equal(SKColors.White, await PixelAsync(store, flipped.Path, 0, 0));
        Assert.Equal(SKColors.Red, await PixelAsync(store, flipped.Path, 399, 0));
        Assert.True(await store.ExistsAsync("2026/01/photo.png", Ct));   // 原件还在

        // 再向左转 90°：宽高对调，另存的名字不会叠成 -e…-e…，原件仍是最初那个
        var rotated = await library.EditImageAsync(flipped.Id, new ImageEdit([new ImageOperation { Rotate = 90 }]), Ct);
        Assert.Matches(@"^2026/01/photo-e\d{13}\.png$", rotated.Path);
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"2026/01/photo-e{editSecond + 1001}.png"), rotated.Path);
        Assert.NotEqual(flipped.Path, rotated.Path);
        Assert.Equal("2026/01/photo.png", rotated.OriginalPath);
        Assert.Equal((200, 400), (rotated.Width, rotated.Height));

        // 裁剪 + 缩放一次做完；越界、放大、空步骤都拒
        var cropped = await library.EditImageAsync(rotated.Id, new ImageEdit([new ImageOperation { Crop = new ImageCrop(0, 0, 200, 200) }, new ImageOperation { Scale = new ImageScale(100, 100) }]), Ct);
        Assert.Equal((100, 100), (cropped.Width, cropped.Height));
        await Assert.ThrowsAsync<ContentException>(() => library.EditImageAsync(item.Id, new ImageEdit([new ImageOperation { Crop = new ImageCrop(50, 50, 100, 100) }]), Ct));
        await Assert.ThrowsAsync<ContentException>(() => library.EditImageAsync(item.Id, new ImageEdit([new ImageOperation { Scale = new ImageScale(800, 800) }]), Ct));
        await Assert.ThrowsAsync<ContentException>(() => library.EditImageAsync(item.Id, new ImageEdit([]), Ct));
        await Assert.ThrowsAsync<ContentException>(() => library.EditImageAsync(item.Id, new ImageEdit([new ImageOperation { Rotate = 45 }]), Ct));

        // 还原原始图片：路径、宽高回到原件，派生按原件重做（名字不带 -e），编辑另存的副本不删（同 WordPress）
        var restored = await library.RestoreOriginalAsync(item.Id, Ct);
        Assert.Equal("2026/01/photo.png", restored.Path);
        Assert.Null(restored.OriginalPath);
        Assert.False(restored.CanRestore);
        Assert.Equal((400, 200), (restored.Width, restored.Height));
        Assert.Equal(SKColors.Red, await PixelAsync(store, restored.Path, 0, 0));
        Assert.All(restored.Variants.Values, static v => Assert.DoesNotContain("-e", v.Path, StringComparison.Ordinal));
        Assert.True(await store.ExistsAsync(cropped.Path, Ct));
        Assert.Equal(restored.Path, (await library.RestoreOriginalAsync(item.Id, Ct)).Path);   // 没编辑过：原样返回

        // 旧版本撞名留下的 -e数字-N 也要清掉，继续编辑不能叠加旧后缀。
        var legacy = (await library.UploadAsync(new MediaUpload { FileName = "legacy-e1234567890123-2.png", Content = new MemoryStream(Png(40, 30)) }, Ct)).Item!;
        var legacyEdited = await library.EditImageAsync(legacy.Id, new ImageEdit([new ImageOperation { Flip = ImageFlip.Horizontal }]), Ct);
        Assert.Matches(@"^2026/01/legacy-e\d{13}\.png$", legacyEdited.Path);
        Assert.Equal(legacy.Path, legacyEdited.OriginalPath);
        Assert.Equal(SKColors.Red, await PixelAsync(store, legacy.Path, 0, 0));

        // —— 步骤：只换缩略图时原件不动 ——
        var banner = (await library.UploadAsync(new MediaUpload { FileName = "banner.png", Content = new MemoryStream(Png(600, 300)) }, Ct)).Item!;

        var edited = await library.EditImageAsync(banner.Id, new ImageEdit([new ImageOperation { Crop = new ImageCrop(300, 0, 300, 300) }], ImageEditTarget.Thumbnail), Ct);
        Assert.Equal(banner.Path, edited.Path);
        Assert.False(edited.CanRestore);
        Assert.Equal(banner.Variants["medium"], edited.Variants["medium"]);
        Assert.Matches(@"^2026/01/banner-e\d{13}-150x150\.png$", edited.Variants["thumbnail"].Path);
        Assert.Equal((150, 150), (edited.Variants["thumbnail"].Width, edited.Variants["thumbnail"].Height));

        // 除缩略图外全部：原件换、派生重做，缩略图留着刚才那张
        var others = await library.EditImageAsync(banner.Id, new ImageEdit([new ImageOperation { Flip = ImageFlip.Vertical }], ImageEditTarget.AllButThumbnail), Ct);
        Assert.NotEqual(banner.Path, others.Path);
        Assert.Equal(edited.Variants["thumbnail"], others.Variants["thumbnail"]);
        Assert.NotEqual(banner.Variants["medium"], others.Variants["medium"]);

        await AssertFileUploadPolicyAsync(library, store);
    }

    [Fact]
    public async Task 月份清单与按月筛选按站点时区()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();

        // 时钟在 2026-01-01 00:00 UTC；站点时区 Asia/Shanghai 下这是 1 月 8 点
        var january = (await library.UploadAsync(new MediaUpload { FileName = "jan.png", Content = new MemoryStream(Png(40, 30)) }, Ct)).Item!;
        factory.Fixture.Clock.Advance(TimeSpan.FromDays(40));
        var february = (await library.UploadAsync(new MediaUpload { FileName = "feb-1.png", Content = new MemoryStream(Png(40, 30)) }, Ct)).Item!;
        var februaryToo = (await library.UploadAsync(new MediaUpload { FileName = "feb-2.png", Content = new MemoryStream(Png(40, 30)) }, Ct)).Item!;

        Assert.Equal([new MediaMonth(2026, 2, 2), new MediaMonth(2026, 1, 1)], await library.MonthsAsync(Ct));
        Assert.Equal([februaryToo.Id, february.Id], (await library.QueryAsync(new MediaQuery { Year = 2026, Month = 2 }, Ct)).Items.Select(static m => m.Id));
        Assert.Equal([january.Id], (await library.QueryAsync(new MediaQuery { Year = 2026, Month = 1 }, Ct)).Items.Select(static m => m.Id));
        Assert.Empty((await library.QueryAsync(new MediaQuery { Year = 2025, Month = 12 }, Ct)).Items);
    }

    /// <summary>同一站点验证 SDK 的可信调用边界及拒绝路径；只验证类型和原字节，不承诺解码。</summary>
    private static async Task AssertFileUploadPolicyAsync(IMediaLibrary library, IFileStore store)
    {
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

        foreach (var (name, mime, bytes) in new[]
        {
            ("trusted.html", "text/html", Encoding.UTF8.GetBytes("<!doctype html><html><body>可信附件</body></html>")),
            ("trusted.js", "application/javascript", Encoding.UTF8.GetBytes("window.netpress = '可信附件';")),
        })
        {
            await Check(name + "默认拒绝", async () =>
            {
                using var input = new MemoryStream(bytes, writable: false);
                var rejected = await library.UploadAsync(new MediaUpload { FileName = name, ContentType = mime, Content = input }, Ct);
                Assert.True(rejected.Vetoed);
                Assert.Null(rejected.Item);
            });
            await Check(name + "显式可信调用", async () =>
            {
                using var input = new MemoryStream(bytes, writable: false);
                var result = await library.UploadAsync(new MediaUpload { FileName = name, ContentType = "image/png", Content = input, AllowUnfilteredHtml = true }, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
                Assert.NotNull(result.Item);
                Assert.Equal(mime, result.Item.MimeType);
                await using var saved = await store.OpenReadAsync(result.Item.Path, Ct);
                Assert.NotNull(saved);
                using var buffer = new MemoryStream();
                await saved.CopyToAsync(buffer, Ct);
                Assert.Equal(bytes, buffer.ToArray());
            });
        }

        foreach (var (name, bytes) in new (string, byte[])[]
        {
            ("unknown.exe", "MZ executable"u8.ToArray()),
            ("unknown.php", "<?php echo 'unsafe';"u8.ToArray()),
            ("binary.txt", [0, 1, 2, 0xff]),
            ("binary.csv", [0xff, 0x80, 0x81]),
            ("binary.css", [0, 1, 0, 2]),
            ("fake.doc", "MZ executable"u8.ToArray()),
            ("fake.xls", [0x7f, 0x45, 0x4c, 0x46, 1]),
            ("bad-calendar.ics", "not a calendar"u8.ToArray()),
            ("dtd.dfxp", "<!DOCTYPE tt [<!ENTITY x 'unsafe'>]><tt>&x;</tt>"u8.ToArray()),
            ("broken.class", "not a Java class"u8.ToArray()),
        })
        {
            await Check(name + "拒绝且不抛异常", async () =>
            {
                using var input = new MemoryStream(bytes, writable: false);
                var rejected = await library.UploadAsync(new MediaUpload { FileName = name, ContentType = "text/plain", Content = input, AllowUnfilteredHtml = true }, Ct);
                Assert.True(rejected.Vetoed);
                Assert.Null(rejected.Item);
            });
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>左半红、右半白的 PNG。</summary>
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

    private static async Task<SKColor> PixelAsync(IFileStore store, string path, int x, int y)
    {
        await using var stream = (await store.OpenReadAsync(path, Ct))!;
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, Ct);
        using var bitmap = SKBitmap.Decode(buffer.ToArray());
        return bitmap.GetPixel(x, y);
    }
}
