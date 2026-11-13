using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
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
        return BlockLayout.FlexClasses(context.Attrs);
    }
}

/// <summary>按钮的属性。</summary>
/// <param name="Text">文字（行内富文本，原样输出）。</param>
/// <param name="Url">地址。</param>
/// <param name="Target">链接目标，可使用保留名或命名浏览上下文。</param>
public sealed record ButtonAttrs(string? Text, string? Url, string? Target);

/// <summary>
/// <c>core/button</c> 按作者选择渲染主页内外的链接或原生 HTML 按钮。按钮只接受 button、submit、reset 三种类型。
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
        if (context.Block.Bindings?.ContainsKey("text") == true && text.Contains("<a", StringComparison.OrdinalIgnoreCase))
        {
            // 同一个富文本字段可以供段落使用。投影为按钮标签时只移除内层链接。
            using var document = new HtmlParser().ParseDocument(text);
            var body = document.Body!;
            foreach (var link in body.QuerySelectorAll("a"))
            {
                var parent = link.Parent!;
                foreach (var child in link.ChildNodes.ToArray())
                {
                    parent.InsertBefore(child, link);
                }

                link.Remove();
            }

            text = body.InnerHtml;
        }

        if (text.Length == 0 && !context.Options.Preview)
            return ValueTask.FromResult(Html.Empty);
        var html = new StringBuilder(96);
        var align = context.Block.GetString("textAlign");
        var classes = align is "left" or "center" or "right" ? $"np-button has-text-align-{align}" : "np-button";
        var width = context.Block.GetString("buttonWidth");
        var wrapper = context.WrapperAttributes;
        var hasScope = wrapper.Classes.Contains("np-block-button");
        var boxed = hasScope || wrapper.Id is not null || width != "0" && BlockButtonWidth.IsValid(width) || BlockViewportStyles.HasButtonWidth(context.Attrs);
        if (boxed)
        {
            html.Append(hasScope ? "<div class=\"np-button-box np-block-button-box\"" : "<div class=\"np-button-box\"");
            if (wrapper.Id is { } anchor)
            {
                html.Append(" id=\"").Append(Html.Escape(anchor)).Append('"');
                wrapper = wrapper with { Id = null };
            }
            if (width is not null && BlockButtonWidth.BoxStyle(width, (context.Services.GetService(typeof(IThemePalette)) as IThemePalette)?.ButtonWidths) is { } style)
                html.Append(" style=\"").Append(Html.Escape(style)).Append('"');
            html.Append('>');
        }
        var button = context.Block.GetString("tagName") == "button";
        html.Append(button ? "<button" : "<a").Append(wrapper.ToAttributes(classes));
        if (button)
        {
            var type = context.Block.GetString("type");
            html.Append(" type=\"").Append(type is "submit" or "reset" ? type : "button").Append('"');
        }
        else if (BlockSchema.NavigationUrl(attrs?.Url) is { } url)
        {
            html.Append(" href=\"").Append(Html.Escape(url)).Append('"');
            var target = attrs?.Target;
            if (target is not null)
                html.Append(" target=\"").Append(Html.Escape(target)).Append('"');
            var rel = context.Block.GetString("rel");
            if (string.Equals(target, "_blank", StringComparison.OrdinalIgnoreCase))
            {
                rel = BlockSchema.BlankTargetRel(rel);
            }
            if (rel is not null)
                html.Append(" rel=\"").Append(Html.Escape(rel)).Append('"');
        }

        if (context.Block.GetString("title") is { } title)
            html.Append(" title=\"").Append(Html.Escape(title)).Append('"');
        html.Append('>').Append(text).Append(button ? "</button>" : "</a>");
        if (boxed)
            html.Append("</div>");
        html.Append('\n');
        return ValueTask.FromResult(new Html(html.ToString()));
    }
}
