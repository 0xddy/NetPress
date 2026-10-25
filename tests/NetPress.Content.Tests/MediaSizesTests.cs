using Microsoft.Extensions.DependencyInjection;
using NetPress.Jobs;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Settings;
using SkiaSharp;

namespace NetPress.Contents.Tests;

/// <summary>派生尺寸：上传后按「媒体」设置缩三档、不放大、设置改了能重做（任务 <c>media.regenerate</c>）。</summary>
public sealed class MediaSizesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 上传后按缺省设置生成三档并落盘()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();

        var item = (await library.UploadAsync(new MediaUpload { FileName = "photo.png", Content = new MemoryStream(Png(2000, 1500)) }, Ct)).Item!;

        Assert.Equal((2000, 1500), (item.Width, item.Height));
        Assert.Equal(["large", "medium", "thumbnail"], item.Variants.Keys.Order(StringComparer.Ordinal));
        // 缩略图裁到精确尺寸，中与大等比缩进框里；命名照 WordPress 的 {主干}-{宽}x{高}.{扩展名}，放原图同一目录
        Assert.Equal(new MediaVariant("2026/01/photo-150x150.png", 150, 150, "image/png"), item.Variants["thumbnail"]);
        Assert.Equal(new MediaVariant("2026/01/photo-300x225.png", 300, 225, "image/png"), item.Variants["medium"]);
        Assert.Equal(new MediaVariant("2026/01/photo-1024x768.png", 1024, 768, "image/png"), item.Variants["large"]);
        Assert.Equal("/media/2026/01/photo-150x150.png", library.UrlFor(item, ImageSizes.Thumbnail));
        Assert.Equal("/media/2026/01/photo-1024x768.png", library.UrlFor(item, ImageSizes.Large));
        Assert.Equal("/media/2026/01/photo.png", library.UrlFor(item));
        Assert.Equal("/media/2026/01/photo.png", library.UrlFor(item, "没登记的尺寸"));

        // 文件真的在，而且就是那个尺寸
        Assert.Equal((150, 150), Dimensions(factory, "photo-150x150.png"));
        Assert.Equal((300, 225), Dimensions(factory, "photo-300x225.png"));
        Assert.Equal((1024, 768), Dimensions(factory, "photo-1024x768.png"));

        // 读回来也带着派生尺寸
        Assert.Equal(item, await library.GetAsync(item.Id, Ct));

        // 删除连派生文件一起删
        Assert.True(await library.DeleteAsync(item.Id, Ct));
        Assert.False(File.Exists(Path.Combine(factory.Uploads, "2026", "01", "photo-150x150.png")));
        Assert.False(File.Exists(Path.Combine(factory.Uploads, "2026", "01", "photo.png")));
    }

    [Fact]
    public async Task 设置改了之后的新上传按新尺寸且0不生成()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveMediaAsync(
            new MediaSettings { ThumbnailWidth = 100, ThumbnailHeight = 100, ThumbnailCrop = false, MediumWidth = 0, MediumHeight = 0 },
            Ct);

        var item = (await library.UploadAsync(new MediaUpload { FileName = "photo.png", Content = new MemoryStream(Png(2000, 1500)) }, Ct)).Item!;

        // 缩略图不裁了：等比缩到 100 的框里；中等尺寸两边都是 0，这一档不生成
        Assert.Equal(["large", "thumbnail"], item.Variants.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new MediaVariant("2026/01/photo-100x75.png", 100, 75, "image/png"), item.Variants["thumbnail"]);
        Assert.Equal((100, 75), Dimensions(factory, "photo-100x75.png"));
        Assert.Equal(1024, item.Variants["large"].Width);
    }

    [Fact]
    public async Task 小图不放大()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();

        // 120×90 比三档都小：缩略图要 150×150 的裁剪（会放大）不生成，中与大等比也不会变大
        var small = (await library.UploadAsync(new MediaUpload { FileName = "small.png", Content = new MemoryStream(Png(120, 90)) }, Ct)).Item!;
        Assert.Empty(small.Variants);
        Assert.Equal("/media/2026/01/small.png", library.UrlFor(small, ImageSizes.Thumbnail));

        // 200×200 只够缩略图：裁出 150×150，中与大仍不放大
        var medium = (await library.UploadAsync(new MediaUpload { FileName = "square.png", Content = new MemoryStream(Png(200, 200)) }, Ct)).Item!;
        Assert.Equal(["thumbnail"], medium.Variants.Keys);
        Assert.Equal((150, 150), Dimensions(factory, "square-150x150.png"));

        // 不是图片的不生成（也不报错）
        var pdf = (await library.UploadAsync(new MediaUpload { FileName = "doc.pdf", Content = new MemoryStream("%PDF-1.4\n%%EOF\n"u8.ToArray()) }, Ct)).Item!;
        Assert.Empty(pdf.Variants);
    }

    [Fact]
    public async Task 重做派生尺寸按新设置并删掉旧文件()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
        var item = (await library.UploadAsync(new MediaUpload { FileName = "photo.png", Content = new MemoryStream(Png(2000, 1500)) }, Ct)).Item!;
        Assert.Equal(3, item.Variants.Count);

        await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveMediaAsync(
            new MediaSettings { ThumbnailWidth = 96, ThumbnailHeight = 96, ThumbnailCrop = true, MediumWidth = 300, MediumHeight = 300, LargeWidth = 0, LargeHeight = 0 },
            Ct);
        var redone = (await library.RegenerateAsync(item.Id, Ct))!;

        Assert.Equal(["medium", "thumbnail"], redone.Variants.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new MediaVariant("2026/01/photo-96x96.png", 96, 96, "image/png"), redone.Variants["thumbnail"]);
        Assert.Equal((96, 96), Dimensions(factory, "photo-96x96.png"));
        // 不再需要的旧派生文件删掉，还要的那一档原样留着
        Assert.False(File.Exists(Path.Combine(factory.Uploads, "2026", "01", "photo-150x150.png")));
        Assert.False(File.Exists(Path.Combine(factory.Uploads, "2026", "01", "photo-1024x768.png")));
        Assert.True(File.Exists(Path.Combine(factory.Uploads, "2026", "01", "photo-300x225.png")));
        Assert.Equal(redone, await library.GetAsync(item.Id, Ct));

        // 媒体没了就什么都不做
        Assert.Null(await library.RegenerateAsync(9999, Ct));
    }

    [Fact]
    public async Task 任务media_regenerate重做一条媒体()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        Assert.Contains(MediaJobs.Regenerate, site.Shell.Registries.Get<IJobRegistry>().All.Select(static d => d.Type));

        long id;
        await using (var scope = site.CreateScope())
        {
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            id = (await library.UploadAsync(new MediaUpload { FileName = "photo.png", Content = new MemoryStream(Png(2000, 1500)) }, Ct)).Item!.Id;
            await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveMediaAsync(new MediaSettings { ThumbnailWidth = 64, ThumbnailHeight = 64 }, Ct);
            await scope.ServiceProvider.GetRequiredService<IJobQueue>().EnqueueAsync(MediaJobs.Regenerate, new RegenerateImages(id), cancellationToken: Ct);
        }

        Assert.Equal(1, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));

        await using var after = site.CreateScope();
        var item = (await after.ServiceProvider.GetRequiredService<IMediaLibrary>().GetAsync(id, Ct))!;
        Assert.Equal(new MediaVariant("2026/01/photo-64x64.png", 64, 64, "image/png"), item.Variants["thumbnail"]);
        Assert.Equal((64, 64), Dimensions(factory, "photo-64x64.png"));
    }

    [Fact]
    public async Task EXIF方向转正后再缩()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();

        // 左半红、右半白的 2000×1500，EXIF 方向 6（要顺时针转 90°）：转正后是 1500×2000，红的那半在上面
        var item = (await library.UploadAsync(new MediaUpload { FileName = "turned.jpg", Content = new MemoryStream(WithOrientation(Jpeg(2000, 1500), 6)) }, Ct)).Item!;

        Assert.Equal((1500, 2000), (item.Width, item.Height));
        Assert.Equal(new MediaVariant("2026/01/turned-150x150.jpg", 150, 150, "image/jpeg"), item.Variants["thumbnail"]);
        Assert.Equal(new MediaVariant("2026/01/turned-768x1024.jpg", 768, 1024, "image/jpeg"), item.Variants["large"]);

        using var thumbnail = SKBitmap.Decode(Path.Combine(factory.Uploads, "2026", "01", "turned-150x150.jpg"));
        Assert.Equal((150, 150), (thumbnail.Width, thumbnail.Height));
        var top = thumbnail.GetPixel(75, 20);
        var bottom = thumbnail.GetPixel(75, 130);
        Assert.True(top.Red > 200 && top.Green < 80 && top.Blue < 80, $"上面应该是红的，实际 {top}");
        Assert.True(bottom.Red > 200 && bottom.Green > 200 && bottom.Blue > 200, $"下面应该是白的，实际 {bottom}");
    }

    /// <summary>左半红、右半白的 PNG。</summary>
    private static byte[] Png(int width, int height) => Encode(width, height, SKEncodedImageFormat.Png, 100);

    /// <summary>左半红、右半白的 JPEG。</summary>
    private static byte[] Jpeg(int width, int height) => Encode(width, height, SKEncodedImageFormat.Jpeg, 92);

    private static byte[] Encode(int width, int height, SKEncodedImageFormat format, int quality)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = SKColors.Red })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawRect(0, 0, width / 2f, height, paint);
        }

        using var data = bitmap.Encode(format, quality);
        return data.ToArray();
    }

    /// <summary>给 JPEG 在 SOI 后插一段只含方向的 APP1（EXIF Orientation）。</summary>
    private static byte[] WithOrientation(byte[] jpeg, ushort orientation)
    {
        byte[] tiff =
        [
            0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,           // II*，IFD0 在偏移 8
            0x01, 0x00,                                               // 一个条目
            0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00,           // 0x0112 Orientation，SHORT，1 个
            (byte)orientation, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,                                   // 没有下一个 IFD
        ];
        var length = 2 + 6 + tiff.Length;                             // 段长含自己这两个字节
        byte[] app1 = [0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. "Exif\0\0"u8, .. tiff];
        return [.. jpeg.AsSpan(0, 2), .. app1, .. jpeg.AsSpan(2)];
    }

    /// <summary>读派生文件头里的宽高（顺带确认文件真的在）。</summary>
    private static (int Width, int Height) Dimensions(SiteFactory factory, string name)
    {
        var path = Path.Combine(factory.Uploads, "2026", "01", name);
        Assert.True(File.Exists(path), $"派生文件 {name} 不在");
        var bytes = File.ReadAllBytes(path);
        return MediaSniffer.ReadDimensions(bytes, name.EndsWith(".jpg", StringComparison.Ordinal) ? "image/jpeg" : "image/png") ?? (0, 0);
    }
}
