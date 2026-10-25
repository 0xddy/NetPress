using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace NetPress.Media;

/// <summary>
/// 用 SkiaSharp（MIT）缩派生尺寸的 <see cref="IImageResizer"/>：解码一次、按 EXIF 方向转正，再按每一档缩。
/// 不放大（原图比目标小的那一档不出文件，同 WordPress）；jpeg / png / webp 按原格式输出，gif 取第一帧出 png，别的类型不缩。
/// </summary>
public sealed class SkiaImageResizer : IImageResizer
{
    /// <summary>JPEG 与 WebP 的编码质量（同 WordPress 的 82）。</summary>
    public const int Quality = 82;

    private static readonly SKSamplingOptions Sampling = new(SKCubicResampler.Mitchell);

    private readonly ILogger<SkiaImageResizer> _logger;

    /// <summary>创建。</summary>
    /// <param name="logger">日志。</param>
    public SkiaImageResizer(ILogger<SkiaImageResizer> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <inheritdoc />
    public bool Supports(string mimeType) => OutputFor(mimeType) is not null;

    /// <inheritdoc />
    public Task<ImageResizeSet> ResizeAsync(ReadOnlyMemory<byte> source, string mimeType, IReadOnlyList<ImageSize> sizes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        return Task.FromResult(Resize(source, mimeType, sizes, cancellationToken));
    }

    private ImageResizeSet Resize(ReadOnlyMemory<byte> source, string mimeType, IReadOnlyList<ImageSize> sizes, CancellationToken cancellationToken)
    {
        if (OutputFor(mimeType) is not { } output || sizes.Count == 0 || source.IsEmpty)
        {
            return ImageResizeSet.Empty;
        }

        using var data = SKData.CreateCopy(source.ToArray());
        using var codec = SKCodec.Create(data);
        if (codec is null)
        {
            MediaLog.DecodeFailed(_logger, mimeType);
            return ImageResizeSet.Empty;
        }

        var origin = codec.EncodedOrigin;
        var decoded = SKBitmap.Decode(codec);
        if (decoded is null)
        {
            MediaLog.DecodeFailed(_logger, mimeType);
            return ImageResizeSet.Empty;
        }

        using var image = Orient(decoded, origin);
        var results = new Dictionary<string, ImageResizeResult>(StringComparer.Ordinal);
        foreach (var size in sizes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Plan(image.Width, image.Height, size) is not { } plan)
            {
                continue;
            }

            if (Render(image, plan) is not { } scaled)
            {
                continue;
            }

            using (scaled)
            {
                using var encoded = scaled.Encode(output.Format, output.Quality);
                if (encoded is null || encoded.Size == 0)
                {
                    MediaLog.EncodeFailed(_logger, size.Name, output.Mime);
                    continue;
                }

                results[size.Name] = new ImageResizeResult(encoded.ToArray(), scaled.Width, scaled.Height, output.Mime);
            }
        }

        return new ImageResizeSet(image.Width, image.Height, results);
    }

    /// <summary>缩到目标尺寸；裁剪档从原图居中裁出目标比例的最大区域。</summary>
    private static SKBitmap? Render(SKBitmap image, (SKRectI Source, int Width, int Height) plan)
    {
        var info = new SKImageInfo(plan.Width, plan.Height, image.ColorType, image.AlphaType);
        if (plan.Source.Left == 0 && plan.Source.Top == 0 && plan.Source.Width == image.Width && plan.Source.Height == image.Height)
        {
            return image.Resize(info, Sampling);
        }

        using var subset = new SKBitmap();
        return image.ExtractSubset(subset, plan.Source) ? subset.Resize(info, Sampling) : null;
    }

    /// <summary>
    /// 算这一档要从原图的哪块、缩到多大；不生成就是 <see langword="null"/>：裁剪档原图任一边比目标小，
    /// 或等比档算出来不比原图小（都是不放大，同 WordPress 的 <c>image_resize_dimensions</c>）。
    /// </summary>
    private static (SKRectI Source, int Width, int Height)? Plan(int sourceWidth, int sourceHeight, ImageSize size)
    {
        if (size.Crop && size.Width > 0 && size.Height > 0)
        {
            if (sourceWidth < size.Width || sourceHeight < size.Height)
            {
                return null;
            }

            var zoom = Math.Min((double)sourceWidth / size.Width, (double)sourceHeight / size.Height);
            var cropWidth = Math.Clamp((int)Math.Round(size.Width * zoom), 1, sourceWidth);
            var cropHeight = Math.Clamp((int)Math.Round(size.Height * zoom), 1, sourceHeight);
            var left = (sourceWidth - cropWidth) / 2;
            var top = (sourceHeight - cropHeight) / 2;
            return (new SKRectI(left, top, left + cropWidth, top + cropHeight), size.Width, size.Height);
        }

        var ratio = 1.0;
        if (size.Width > 0)
        {
            ratio = Math.Min(ratio, (double)size.Width / sourceWidth);
        }

        if (size.Height > 0)
        {
            ratio = Math.Min(ratio, (double)size.Height / sourceHeight);
        }

        if (ratio >= 1.0)
        {
            return null;
        }

        var width = Math.Max(1, (int)Math.Round(sourceWidth * ratio));
        var height = Math.Max(1, (int)Math.Round(sourceHeight * ratio));
        return width >= sourceWidth && height >= sourceHeight ? null : (new SKRectI(0, 0, sourceWidth, sourceHeight), width, height);
    }

    /// <summary>按 EXIF 方向转正；本来就是正的就原样返回（接管 <paramref name="bitmap"/> 的生命周期）。</summary>
    private static SKBitmap Orient(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.Default or SKEncodedOrigin.TopLeft)
        {
            return bitmap;
        }

        var (width, height) = (bitmap.Width, bitmap.Height);
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var target = new SKBitmap(swap ? height : width, swap ? width : height, bitmap.ColorType, bitmap.AlphaType);
        using (bitmap)
        using (var canvas = new SKCanvas(target))
        using (var source = SKImage.FromBitmap(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.SetMatrix(MatrixFor(origin, width, height));
            canvas.DrawImage(source, 0f, 0f, Sampling);
        }

        return target;
    }

    /// <summary>八种 EXIF 方向对应的变换：<c>x' = scaleX·x + skewX·y + transX</c>、<c>y' = skewY·x + scaleY·y + transY</c>。</summary>
    private static SKMatrix MatrixFor(SKEncodedOrigin origin, int width, int height) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, width, 0, 1, 0, 0, 0, 1),            // 左右镜像
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, width, 0, -1, height, 0, 0, 1),   // 转 180°
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, height, 0, 0, 1),         // 上下镜像
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),                  // 沿主对角线翻
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, height, 1, 0, 0, 0, 0, 1),           // 顺时针 90°
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, height, -1, 0, width, 0, 0, 1),   // 沿副对角线翻
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, width, 0, 0, 1),          // 逆时针 90°
        _ => SKMatrix.Identity,
    };

    /// <summary>输出格式：按原格式，gif 出 png（Skia 不能编码 gif，派生文件只取第一帧）。</summary>
    private static (SKEncodedImageFormat Format, string Mime, int Quality)? OutputFor(string mimeType) => mimeType switch
    {
        "image/jpeg" => (SKEncodedImageFormat.Jpeg, "image/jpeg", Quality),
        "image/png" => (SKEncodedImageFormat.Png, "image/png", 100),
        "image/webp" => (SKEncodedImageFormat.Webp, "image/webp", Quality),
        "image/gif" => (SKEncodedImageFormat.Png, "image/png", 100),
        _ => null,
    };
}
