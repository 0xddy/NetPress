using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>图片的属性。</summary>
/// <param name="Media">媒体 ID；<paramref name="Src"/> 为空时去媒体库取地址、替代文本与尺寸。</param>
/// <param name="Src">地址。</param>
/// <param name="Url">旧写法的地址（阶段 2 的核心渲染器读的是 <c>url</c>）；<paramref name="Src"/> 为空时回退到它。</param>
/// <param name="Alt">替代文本。</param>
/// <param name="Caption">说明（行内富文本，原样输出）。</param>
/// <param name="Width">显示宽度：旧数字像素或 px/auto 字符串。</param>
/// <param name="Height">显示高度：旧数字像素或 px/auto 字符串。</param>
/// <param name="Link">点击后跳转的地址；有就把图片包进 <c>&lt;a&gt;</c>。</param>
/// <param name="Size">用哪一档派生尺寸（<c>thumbnail</c> / <c>medium</c> / <c>large</c>……；空或 <c>full</c> 是原件）；只在没给 <c>src</c>、按 <c>media</c> 取地址时起作用。</param>
public sealed record ImageAttrs(long? Media, string? Src, string? Url, string? Alt, string? Caption, JsonElement? Width, JsonElement? Height, string? Link, string? Size = null)
{
    /// <summary>作为装饰图时不向辅助技术提供图片、说明或链接。</summary>
    public bool IsDecorative { get; init; }

    /// <summary>图片级放大设置；没有显式布尔值时沿用主题。</summary>
    public JsonElement? Lightbox { get; init; }

    /// <summary>编辑器或图库设置中选出的显示比例。</summary>
    public string? AspectRatio { get; init; }

    /// <summary>固定显示框中的图片适配方式：cover 或 contain。</summary>
    public string? Scale { get; set; }

    /// <summary>图片焦点，x/y 坐标范围为 0 到 1。</summary>
    public JsonElement? FocalPoint { get; set; }

    /// <summary>链接的浏览上下文，图库开新标签页时为 _blank。</summary>
    public string? LinkTarget { get; init; }

    /// <summary>作者为图片链接指定的关系。</summary>
    public string? Rel { get; init; }

    /// <summary>作者指定给链接元素的 CSS 类。</summary>
    public string? LinkClass { get; init; }
}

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
        // 显式清空的绑定地址优先于旧地址和媒体 ID，未解析的来源仍沿用作者回退。
        var cleared = attrs?.Src == "" && context.Block.Bindings?.ContainsKey("src") == true;
        var source = cleared ? "" : attrs?.Src is { Length: > 0 } src ? src : attrs?.Url ?? "";
        var alt = attrs?.Alt ?? "";
        var width = ImageDimensions.Pixels(attrs?.Width);
        var height = ImageDimensions.Pixels(attrs?.Height);
        var cssWidth = ImageDimensions.Length(attrs?.Width);
        var cssHeight = ImageDimensions.Length(attrs?.Height);
        var fullSource = source;
        var decorative = attrs?.IsDecorative == true;
        var link = decorative ? null : BlockSchema.NavigationUrl(attrs?.Link);
        var enlarge = !decorative && link is null && LightboxEnabled(context.Block, attrs?.Lightbox, context.Services);
        var gallery = context.Context.GetValueOrDefault(GalleryBlock.MediaContextKey) as GalleryBlock.MediaLookup;
        if (!cleared && attrs?.Media is { } id && id > 0)
        {
            context.Inner.AddCacheTag($"media:{id.ToString(CultureInfo.InvariantCulture)}");
            if (context.Services.GetService<IMediaLibrary>() is { } library &&
                (gallery?.Requested.Contains(id) == true ? gallery.Found.GetValueOrDefault(id) :
                    await library.GetAsync(id, context.CancellationToken).ConfigureAwait(false)) is { } item)
            {
                // 「附件显示设置」选的尺寸：有那一档派生文件就用它的地址与宽高，没有（没生成、full）就是原件
                var variant = attrs.Size is { Length: > 0 } size && size != "full" && item.Variants.TryGetValue(size, out var found) ? found : null;
                source = source.Length > 0 ? source : variant is null ? item.Url : library.UrlFor(item, attrs.Size);
                if (enlarge)
                    fullSource = source == item.Url || item.Variants.Keys.Any(key => library.UrlFor(item, key) == source) ? item.Url : source;
                alt = attrs.Alt ?? item.Alt;
                width ??= variant?.Width ?? item.Width;
                height ??= variant?.Height ?? item.Height;
            }
        }

        // 空图在编辑预览与导出中保留结构，访客页面不输出无地址的 figure/img；非图库也必须校验安全图片协议。
        if ((source.Length == 0 && !context.Options.Preview) || (source.Length > 0 && !InlineImage.IsSafeSource(source)))
            return Html.Empty;
        var html = new StringBuilder(192);
        var figureClass = gallery is null ? "np-image" : "np-image np-gallery__item";
        if (cssWidth is not null || cssHeight is not null)
            figureClass += " is-resized";
        html.Append("<figure").Append(context.Wrapper(figureClass)).Append('>');
        var filterId = ImageDuotone.AppendDefinition(html, context.Block, context.Services);
        if (link is not null)
        {
            html.Append("<a href=\"").Append(Html.Escape(link)).Append('"');
            var newTab = attrs?.LinkTarget == "_blank";
            if (newTab)
            {
                html.Append(" target=\"_blank\"");
                var tokens = (attrs?.Rel ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var safe = tokens.Where(t => !t.Equals("opener", StringComparison.OrdinalIgnoreCase))
                    .Append("noopener").Distinct(StringComparer.OrdinalIgnoreCase);
                html.Append(" rel=\"").Append(Html.Escape(string.Join(' ', safe))).Append('"');
            }
            else if (!string.IsNullOrWhiteSpace(attrs?.Rel))
            {
                html.Append(" rel=\"").Append(Html.Escape(attrs.Rel)).Append('"');
            }
            if (!string.IsNullOrWhiteSpace(attrs?.LinkClass))
                html.Append(" class=\"").Append(Html.Escape(attrs.LinkClass)).Append('"');
            html.Append('>');
        }

        html.Append("<img src=\"").Append(Html.Escape(source)).Append("\" alt=\"").Append(decorative ? "" : Html.Escape(alt)).Append('"');
        var effects = ImageEffects.Build(context.Definition, context.Attrs);
        var imageClasses = effects.Classes.ToList();
        if (context.Block.Bindings?.ContainsKey("media") == true && attrs?.Media is > 0 and var boundId)
            imageClasses.Add("wp-image-" + boundId.ToString(CultureInfo.InvariantCulture));
        if (imageClasses.Count > 0)
            html.Append(new BlockWrapperAttributes(imageClasses, null).ToAttributes());
        if (context.Block.GetString("title") is { } title)
            html.Append(" title=\"").Append(Html.Escape(title)).Append('"');
        var ratio = ImageDimensions.Ratio(attrs?.AspectRatio);
        var scale = attrs?.Scale is "cover" or "contain" ? attrs.Scale : null;
        var position = scale is null ? null : ImageDimensions.Position(attrs?.FocalPoint);
        var styles = new List<string>();
        if (effects.Style is not null)
            styles.Add(effects.Style);
        if (filterId is not null)
            styles.Add("filter:url(#" + filterId + ")");
        if (ratio is not null)
            styles.Add("aspect-ratio:" + ratio);
        if (cssWidth is not null)
            styles.Add("width:" + cssWidth);
        else if (cssHeight is not null && cssHeight != "auto")
            styles.Add("width:auto");
        if (cssHeight is not null)
            styles.Add("height:" + cssHeight);
        if (scale is not null)
            styles.Add("object-fit:" + scale);
        if (position is not null)
            styles.Add("object-position:" + position);
        if (styles.Count > 0)
        {
            html.Append(" style=\"").Append(string.Join(';', styles)).Append('"');
        }
        if (decorative)
            html.Append(" role=\"none\"");
        if (width is { } w && w >= 0)
        {
            html.Append(" width=\"").Append(w.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        if (height is { } h && h >= 0)
        {
            html.Append(" height=\"").Append(h.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        html.Append(" loading=\"lazy\" decoding=\"async\">");
        if (link is not null)
        {
            html.Append("</a>");
        }

        if (enlarge && InlineImage.IsSafeSource(fullSource))
        {
            var text = PostData.Translator(context.Services);
            context.Services.GetService<ImageLightboxAssets>()?.Enqueue();
            html.Append("<button type=\"button\" class=\"np-image__enlarge\" aria-haspopup=\"dialog\" aria-label=\"")
                .Append(Html.Escape(text[I18n.Mark("Image.Enlarge")].Value)).Append("\" data-full-src=\"").Append(Html.Escape(fullSource))
                .Append("\" data-dialog-label=\"").Append(Html.Escape(alt.Length == 0 ? text[I18n.Mark("Image.Enlarged")].Value : text[I18n.Mark("Image.EnlargedWithAlt"), alt].Value))
                .Append("\" data-close-label=\"").Append(Html.Escape(text["Common.Close"].Value)).Append("\">")
                .Append("<svg aria-hidden=\"true\" viewBox=\"0 0 12 12\" width=\"12\" height=\"12\" fill=\"none\" stroke=\"currentColor\"><path d=\"M1 4V1h3m4 0h3v3m0 4v3H8m-4 0H1V8\"/></svg></button>");
        }
        if (!decorative && attrs?.Caption is { Length: > 0 } caption)
        {
            html.Append("<figcaption>").Append(caption).Append("</figcaption>");
        }

        html.Append("</figure>\n");
        return new Html(html.ToString());
    }

    private static bool LightboxEnabled(Block block, JsonElement? lightbox, IServiceProvider services)
    {
        if (lightbox is { ValueKind: JsonValueKind.Object } setting && setting.TryGetProperty("enabled", out var enabled) &&
            enabled.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return enabled.GetBoolean();
        }
        var palette = services.GetService<IThemePalette>();
        if (palette is null)
            return false;
        var variants = palette.ImageLightboxVariants;
        foreach (var variant in ImageDuotone.Variants(block))
        {
            if (variants.TryGetValue(variant, out var enabledForVariant))
                return enabledForVariant;
        }
        return palette.ImageLightboxEnabled;
    }
}
