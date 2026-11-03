using System.Text;
using System.Text.Json;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary><c>core/buttons</c> 的渲染器：<c>&lt;div class="np-buttons"&gt;</c> 包住按钮子区块。</summary>
public sealed class ButtonsBlock : ContainerBlockRenderer
{
    /// <inheritdoc />
    protected override string ClassName => "buttons";

    /// <inheritdoc />
    protected override string? ExtraClass(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Attrs.ValueKind != JsonValueKind.Object || !context.Attrs.TryGetProperty("layout", out var layout) || layout.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? Field(string key) => layout.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        if (layout.TryGetProperty("type", out var type) && (type.ValueKind != JsonValueKind.String || type.GetString() != "flex"))
        {
            return null;
        }

        var classes = new List<string>();
        var justify = Field("justifyContent");
        if (justify is "left" or "center" or "right" or "space-between")
        {
            classes.Add($"is-content-justification-{justify}");
        }

        var vertical = Field("verticalAlignment");
        if (vertical is "top" or "center" or "bottom" or "stretch")
        {
            classes.Add($"are-vertically-aligned-{vertical}");
        }

        if (Field("orientation") == "vertical")
        {
            classes.Add("is-vertical");
        }

        if (Field("flexWrap") == "nowrap")
        {
            classes.Add("is-nowrap");
        }

        return classes.Count > 0 ? string.Join(' ', classes) : null;
    }
}

/// <summary>按钮的属性。</summary>
/// <param name="Text">文字（行内富文本，原样输出）。</param>
/// <param name="Url">地址。</param>
/// <param name="Target">链接目标，可使用保留名或命名浏览上下文。</param>
public sealed record ButtonAttrs(string? Text, string? Url, string? Target);

/// <summary>
/// <c>core/button</c> 的渲染器：<c>&lt;a class="np-button" href="…"&gt;文字&lt;/a&gt;</c>。
/// <c>_blank</c> 时补 <c>rel="noopener noreferrer"</c>；样式变体不在这里管——
/// <c>style</c> 属性由 supports 包装输出成 <c>is-style-{名字}</c> class。
/// </summary>
public sealed class ButtonBlock : BlockRenderer<ButtonAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<ButtonAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var attrs = context.TypedAttrs;
        var text = attrs?.Text ?? "";
        if (text.Length == 0 && !context.Options.Preview)
            return ValueTask.FromResult(Html.Empty);
        var html = new StringBuilder(96);
        var align = context.Block.GetString("textAlign");
        var classes = align is "left" or "center" or "right" ? $"np-button has-text-align-{align}" : "np-button";
        var width = context.Block.GetString("buttonWidth");
        var hasScope = context.WrapperAttributes.Classes.Contains("np-block-button");
        var boxed = hasScope || width != "0" && BlockButtonWidth.IsValid(width);
        if (boxed)
        {
            html.Append(hasScope ? "<div class=\"np-button-box np-block-button-box\"" : "<div class=\"np-button-box\"");
            if (width is not null && BlockButtonWidth.BoxStyle(width, (context.Services.GetService(typeof(IThemePalette)) as IThemePalette)?.ButtonWidths) is { } style)
                html.Append(" style=\"").Append(Html.Escape(style)).Append('"');
            html.Append('>');
        }
        html.Append("<a").Append(context.Wrapper(classes));
        var url = string.IsNullOrEmpty(attrs?.Url) ? "" : BlockSchema.NavigationUrl(attrs.Url);
        if (url is not null)
        {
            html.Append(" href=\"").Append(Html.Escape(url)).Append('"');
        }

        if (url is not null)
        {
            var target = attrs?.Target;
            if (target is not null)
                html.Append(" target=\"").Append(Html.Escape(target)).Append('"');
            var rel = context.Block.GetString("rel");
            if (string.Equals(target, "_blank", StringComparison.OrdinalIgnoreCase))
            {
                var tokens = (rel ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                rel = string.Join(' ', tokens.Where(static token => !token.Equals("opener", StringComparison.OrdinalIgnoreCase))
                    .Append("noopener").Append("noreferrer").Distinct(StringComparer.OrdinalIgnoreCase));
            }
            if (rel is not null)
                html.Append(" rel=\"").Append(Html.Escape(rel)).Append('"');
        }

        html.Append('>').Append(text).Append(boxed ? "</a></div>\n" : "</a>\n");
        return ValueTask.FromResult(new Html(html.ToString()));
    }
}
