using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Media;

namespace NetPress.Blocks;

/// <summary>独立音频播放器：保留原生 controls、可选预加载与富文本说明。</summary>
public sealed class AudioBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        var source = block.GetString("src");
        if (block.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty("media", out var reference) && reference.ValueKind == JsonValueKind.Number && reference.TryGetInt64(out var id) && id > 0)
        {
            context.AddCacheTag("media:" + id.ToString(CultureInfo.InvariantCulture));
            if (string.IsNullOrEmpty(source) && context.Services.GetService<IMediaLibrary>() is { } library)
            {
                var item = await library.GetAsync(id, context.CancellationToken).ConfigureAwait(false);
                if (item?.MimeType.StartsWith("audio/", StringComparison.Ordinal) == true)
                    source = item.Url;
            }
        }
        // 二〇二五等原版样板用 # 保留待替换的播放器。
        if (source != "#" && !InlineImage.IsSafeSource(source))
            return Html.Empty;
        var html = new StringBuilder("<figure").Append(context.Wrapper("np-audio wp-block-audio")).Append("><audio controls src=\"").Append(Html.Escape(source)).Append('"');
        if (block.GetBoolean("autoplay"))
            html.Append(" autoplay");
        if (block.GetBoolean("loop"))
            html.Append(" loop");
        if (block.GetString("preload") is ("none" or "metadata" or "auto") and var preload)
            html.Append(" preload=\"").Append(preload).Append('"');
        html.Append("></audio>");
        if (block.GetString("caption") is { Length: > 0 } caption)
            html.Append("<figcaption class=\"wp-element-caption\">").Append(Caption(context, caption)).Append("</figcaption>");
        if (!context.Options.Preview)
            context.Services.GetService<AudioPlaylistAssets>()?.Enqueue(playlist: false);
        return new Html(html.Append("</figure>\n").ToString());
    }

    internal static string Caption(BlockRenderContext context, string value) =>
        (context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer()).SanitizeBlockInline(value);
}
