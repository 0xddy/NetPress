using System.Globalization;
using System.Text;

namespace NetPress.Blocks;

/// <summary>图片的属性。</summary>
/// <param name="Src">地址。</param>
/// <param name="Url">旧写法的地址（阶段 2 的核心渲染器读的是 <c>url</c>）；<paramref name="Src"/> 为空时回退到它。</param>
/// <param name="Alt">替代文本。</param>
/// <param name="Caption">说明（行内富文本，原样输出）。</param>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
public sealed record ImageAttrs(string? Src, string? Url, string? Alt, string? Caption, int? Width, int? Height);

/// <summary>
/// <c>core/image</c> 的渲染器：<c>&lt;figure&gt;&lt;img …&gt;&lt;figcaption&gt;…&lt;/figcaption&gt;&lt;/figure&gt;</c>。
/// 地址与替代文本 HTML 编码，说明是行内富文本原样输出；一律带 <c>loading="lazy" decoding="async"</c>。
/// <c>media</c>（媒体 ID）与 <c>link</c> 的解析随第 3 周的媒体尺寸一起做，这里只认地址。
/// </summary>
public sealed class ImageBlock : BlockRenderer<ImageAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<ImageAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var attrs = context.TypedAttrs;
        var source = attrs?.Src is { Length: > 0 } src ? src : attrs?.Url ?? "";
        var html = new StringBuilder(192);
        html.Append("<figure><img src=\"").Append(Html.Escape(source)).Append("\" alt=\"").Append(Html.Escape(attrs?.Alt ?? "")).Append('"');
        if (attrs?.Width is { } width && width > 0)
        {
            html.Append(" width=\"").Append(width.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        if (attrs?.Height is { } height && height > 0)
        {
            html.Append(" height=\"").Append(height.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        html.Append(" loading=\"lazy\" decoding=\"async\">");
        if (attrs?.Caption is { Length: > 0 } caption)
        {
            html.Append("<figcaption>").Append(caption).Append("</figcaption>");
        }

        html.Append("</figure>\n");
        return ValueTask.FromResult(new Html(html.ToString()));
    }
}
