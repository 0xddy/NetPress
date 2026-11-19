using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using NetPress.Kernel.Shells;
using NetPress.Media;
using SkiaSharp;

namespace NetPress.Contents.Tests;

/// <summary>同一站点从公开媒体地址交付原图、WebP 和 AVIF，并在编码失败时回源。</summary>
public sealed class PublicImageDeliveryTests
{
    [Fact]
    public async Task 协商表示拥有独立验证器且损坏图片按原字节回源()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new SiteFactory();
        await using var host = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory }).Build();
        await using var site = await factory.CreateAsync([typeof(ImagePolicyPlugin)], null, null, null, install: true, ct,
            services => services.AddSingleton<IWebHostEnvironment>(host.Environment));
        using var bitmap = new SKBitmap(16, 10);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var original = png.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(factory.Uploads, "sample.png"), original, ct);

        var (identity, raw) = await FetchAsync("sample.png", "image/png");
        Assert.Equal(StatusCodes.Status200OK, identity.StatusCode);
        Assert.Contains(HeaderNames.Accept, identity.Headers.GetCommaSeparatedValues(HeaderNames.Vary));
        Assert.Equal("image/png", identity.ContentType);
        Assert.Equal(original, raw);
        var originalTag = Assert.IsType<EntityTagHeaderValue>(identity.GetTypedHeaders().ETag);
        Assert.False(originalTag.IsWeak);

        var (webp, webpBytes) = await FetchAsync("sample.png", "image/webp");
        Assert.Equal(StatusCodes.Status200OK, webp.StatusCode);
        Assert.Equal("image/webp", webp.ContentType);
        Assert.True(webpBytes.AsSpan().StartsWith("RIFF"u8));
        Assert.True(webpBytes.AsSpan(8).StartsWith("WEBP"u8));
        var webpTag = Assert.IsType<EntityTagHeaderValue>(webp.GetTypedHeaders().ETag);
        Assert.False(webpTag.IsWeak);
        Assert.NotEqual(originalTag, webpTag);

        var (avif, avifBytes) = await FetchAsync("sample.png", "image/avif", webpTag);
        Assert.Equal(StatusCodes.Status200OK, avif.StatusCode);
        Assert.Contains(HeaderNames.Accept, avif.Headers.GetCommaSeparatedValues(HeaderNames.Vary));
        Assert.Equal("image/avif", avif.ContentType);
        Assert.True(avifBytes.AsSpan(4).StartsWith("ftypavif"u8));
        var avifTag = Assert.IsType<EntityTagHeaderValue>(avif.GetTypedHeaders().ETag);
        Assert.False(avifTag.IsWeak);
        Assert.NotEqual(originalTag, avifTag);
        Assert.NotEqual(webpTag, avifTag);
        var (validated, empty) = await FetchAsync("sample.png", "image/avif", avifTag);
        Assert.Equal(StatusCodes.Status304NotModified, validated.StatusCode);
        Assert.Empty(empty);

        var broken = original.ToArray();
        var dataChunk = broken.AsSpan().IndexOf("IDAT"u8);
        Assert.True(dataChunk > 0);
        broken[dataChunk + 4] = 0;
        await File.WriteAllBytesAsync(Path.Combine(factory.Uploads, "broken.png"), broken, ct);
        var (fallback, body) = await FetchAsync("broken.png", "image/avif");
        Assert.Equal(StatusCodes.Status200OK, fallback.StatusCode);
        Assert.Equal("image/png", fallback.ContentType);
        Assert.True(fallback.GetTypedHeaders().CacheControl?.NoStore);
        Assert.Contains(HeaderNames.Accept, fallback.Headers.GetCommaSeparatedValues(HeaderNames.Vary));
        Assert.Equal(broken, body);

        // 直接读取 Shell 响应流，以便校验二进制文件。
        async Task<(HttpResponse Response, byte[] Bytes)> FetchAsync(string name, string accept, EntityTagHeaderValue? validator = null)
        {
            var http = new DefaultHttpContext { RequestServices = site.HostServices, RequestAborted = ct };
            http.Request.Method = HttpMethods.Get;
            http.Request.Scheme = "http";
            http.Request.Host = new HostString("localhost");
            http.Request.Path = "/media/" + name;
            http.Request.Headers.Accept = accept;
            if (validator is not null)
                http.Request.Headers.IfNoneMatch = validator.ToString();
            using var output = new MemoryStream();
            http.Response.Body = output;
            var middleware = new ShellMiddleware(Results.NotFound().ExecuteAsync, site.ShellHost);
            await middleware.InvokeAsync(http);
            return (http.Response, output.ToArray());
        }
    }

    /// <summary>测试站点通过公开 SDK 为明确请求的格式选择表示。</summary>
    public sealed class ImagePolicyPlugin : Plugin, IPublicImageVariantPolicy
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddSingleton<IPublicImageVariantPolicy>(this);

        public ValueTask<PublicImageVariant?> EvaluateAsync(HttpContext http, string sourceContentType, CancellationToken cancellationToken = default)
        {
            var accept = http.Request.Headers.Accept.ToString();
            return ValueTask.FromResult<PublicImageVariant?>(new(accept is "image/webp" or "image/avif" ? accept : null, "fixture", TimeSpan.FromMinutes(1)));
        }
    }
}
