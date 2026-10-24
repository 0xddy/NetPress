using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Media;

namespace NetPress.Blocks;

/// <summary>图片的属性。</summary>
/// <param name="Media">媒体 ID；<paramref name="Src"/> 为空时去媒体库取地址、替代文本与尺寸。</param>
/// <param name="Src">地址。</param>
/// <param name="Url">旧写法的地址（阶段 2 的核心渲染器读的是 <c>url</c>）；<paramref name="Src"/> 为空时回退到它。</param>
/// <param name="Alt">替代文本。</param>
/// <param name="Caption">说明（行内富文本，原样输出）。</param>
/// <param name="Width">宽。</param>
/// <param name="Height">高。</param>
/// <param name="Link">点击后跳转的地址；有就把图片包进 <c>&lt;a&gt;</c>。</param>
public sealed record ImageAttrs(long? Media, string? Src, string? Url, string? Alt, string? Caption, int? Width, int? Height, string? Link);

/// <summary>
/// <c>core/image</c> 的渲染器：<c>&lt;figure class="np-image"&gt;&lt;img …&gt;&lt;figcaption&gt;…&lt;/figcaption&gt;&lt;/figure&gt;</c>
/// （类名让 <c>BlockBaseCss</c> 的基础样式认得出根元素，与图集 / 视频 / 嵌入一致）。
/// 地址与替代文本 HTML 编码，说明是行内富文本原样输出；一律带 <c>loading="lazy" decoding="async"</c>。
/// 没给 <c>src</c> 但给了 <c>media</c> 时去媒体库取地址与尺寸，并加一条 <c>media:{id}</c> 缓存失效标签。
/// 对齐、颜色这些 supports 的 class 由管线算好放在 <c>&lt;figure&gt;</c> 上。
/// </summary>
public sealed class ImageBlock : BlockRenderer<ImageAttrs>
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<ImageAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var attrs = context.TypedAttrs;
        var source = attrs?.Src is { Length: > 0 } src ? src : attrs?.Url ?? "";
        var alt = attrs?.Alt ?? "";
        var width = attrs?.Width;
        var height = attrs?.Height;
        if (attrs?.Media is { } id && id > 0)
        {
            context.Inner.AddCacheTag($"media:{id.ToString(CultureInfo.InvariantCulture)}");
            if (context.Services.GetService<IMediaLibrary>() is { } library
                && await library.GetAsync(id, context.CancellationToken).ConfigureAwait(false) is { } item)
            {
                source = source.Length > 0 ? source : item.Url;
                alt = alt.Length > 0 ? alt : item.Alt;
                width ??= item.Width;
                height ??= item.Height;
            }
        }

        var html = new StringBuilder(192);
        html.Append("<figure").Append(context.Wrapper("np-image")).Append('>');
        if (attrs?.Link is { Length: > 0 } link)
        {
            html.Append("<a href=\"").Append(Html.Escape(link)).Append("\">");
        }

        html.Append("<img src=\"").Append(Html.Escape(source)).Append("\" alt=\"").Append(Html.Escape(alt)).Append('"');
        if (width is { } w && w > 0)
        {
            html.Append(" width=\"").Append(w.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        if (height is { } h && h > 0)
        {
            html.Append(" height=\"").Append(h.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        html.Append(" loading=\"lazy\" decoding=\"async\">");
        if (attrs?.Link is { Length: > 0 })
        {
            html.Append("</a>");
        }

        if (attrs?.Caption is { Length: > 0 } caption)
        {
            html.Append("<figcaption>").Append(caption).Append("</figcaption>");
        }

        html.Append("</figure>\n");
        return new Html(html.ToString());
    }
}
