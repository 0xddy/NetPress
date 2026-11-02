using System.Text;

namespace NetPress.Blocks;

/// <summary><c>core/buttons</c> 的渲染器：<c>&lt;div class="np-buttons"&gt;</c> 包住按钮子区块。</summary>
public sealed class ButtonsBlock : ContainerBlockRenderer
{
    /// <inheritdoc />
    protected override string ClassName => "buttons";
}

/// <summary>按钮的属性。</summary>
/// <param name="Text">文字（行内富文本，原样输出）。</param>
/// <param name="Url">地址。</param>
/// <param name="Target"><c>_self</c> 或 <c>_blank</c>。</param>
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
        var html = new StringBuilder(96);
        html.Append("<a").Append(context.Wrapper("np-button"));
        var url = string.IsNullOrEmpty(attrs?.Url) ? "" : BlockSchema.NavigationUrl(attrs.Url);
        if (url is not null)
        {
            html.Append(" href=\"").Append(Html.Escape(url)).Append('"');
        }

        if (url is not null && string.Equals(attrs?.Target, "_blank", StringComparison.Ordinal))
        {
            html.Append(" target=\"_blank\" rel=\"noopener noreferrer\"");
        }

        html.Append('>').Append(attrs?.Text).Append("</a>\n");
        return ValueTask.FromResult(new Html(html.ToString()));
    }
}
