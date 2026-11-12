using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>一个嵌入的解析结果。</summary>
/// <param name="Provider">提供者名（<c>bilibili</c>、<c>youtube</c>、<c>vimeo</c>…）。</param>
/// <param name="Html">可直接输出的嵌入 HTML（由核心按提供者模板生成，不是用户给的）。</param>
/// <param name="Title">标题；没有为空。</param>
/// <param name="Url">规范化后的地址。</param>
public sealed record EmbedResult(string Provider, Html Html, string? Title, string Url)
{
    /// <summary>提供者支持静音循环背景时的 HTTPS 播放器地址。</summary>
    public string? BackgroundPlayerUrl { get; init; }

    /// <summary>解析时已经从同一来源得到的播放器尺寸与类型。</summary>
    public EmbedPlayback? Playback { get; init; }
}

/// <summary>编辑器取得的播放器尺寸和媒体类型，绑定到原规范地址。</summary>
/// <param name="Url">解析后的规范地址。</param>
/// <param name="Width">播放器宽度。</param>
/// <param name="Height">播放器高度。</param>
/// <param name="Kind">媒体类型，为 video 或 rich。</param>
public sealed record EmbedPlayback(string Url, int Width, int Height, string Kind)
{
    /// <summary>尺寸仅用于同一地址，且必须在 CSS 可用范围内。</summary>
    public bool Matches(string? url) => Url == url && Kind is "video" or "rich" &&
        ((Width == 0 && Height == 0) || (Width is > 0 and <= 4096 && Height is > 0 and <= 4096));

    /// <summary>读取同源的作者元数据，拒绝形状错误或过时的尺寸。</summary>
    public static EmbedPlayback? Read(JsonElement? value, string? url)
    {
        if (url is null || value is not { ValueKind: JsonValueKind.Object } data ||
            !data.TryGetProperty("url", out var source) || source.ValueKind != JsonValueKind.String || source.GetString() != url ||
            !data.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String ||
            !data.TryGetProperty("width", out var width) || width.ValueKind != JsonValueKind.Number || !width.TryGetInt32(out var w) ||
            !data.TryGetProperty("height", out var height) || height.ValueKind != JsonValueKind.Number || !height.TryGetInt32(out var h))
        {
            return null;
        }
        var playback = new EmbedPlayback(url, w, h, kind.GetString()!);
        return playback.Matches(url) ? playback : null;
    }

    /// <summary>原版按两位小数匹配常见比例，其他尺寸保留固有高度。</summary>
    public string? Aspect => Kind != "video" || Width <= 0 || Height <= 0 ? null : Math.Round(100d * Width / Height) switch
    {
        >= 233 and <= 243 => "21-9",
        >= 200 and <= 210 => "18-9",
        >= 178 and <= 188 => "16-9",
        >= 133 and <= 143 => "4-3",
        >= 100 and <= 110 => "1-1",
        >= 56 and <= 66 => "9-16",
        >= 50 and < 56 => "1-2",
        _ => null,
    };
}

/// <summary>仅在作者请求时读取已解析的固定提供者的播放器尺寸。</summary>
public interface IEmbedPlaybackReader
{
    /// <summary>读取数值元数据；传输失败时由调用者使用后备尺寸。</summary>
    /// <exception cref="HttpRequestException">提供者明确返回 404 或 410，内容已不可用。</exception>
    ValueTask<EmbedPlayback?> ReadAsync(EmbedResult embed, CancellationToken cancellationToken = default);
}

/// <summary>
/// 把地址解析成嵌入：支持已知提供者、本站公开文章和经过校验的 oEmbed 发现；失败时降级为链接。
/// 编辑器调用 <c>POST /api/v1/embeds</c> 后只保存规范地址和提供者；前台按当前公开状态重新生成，不信任存储里的 HTML。
/// </summary>
public interface IEmbedResolver
{
    /// <summary>解析；不认识的地址返回 <see langword="null"/>。</summary>
    /// <param name="url">地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken = default);
}
