using System.Globalization;
using System.Text;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace NetPress.Blocks;

/// <summary>
/// 文本区块自己的根 class：对齐与首字下沉。对齐不走 supports 包装——段落与标题的 <c>align</c> 是定义里声明的枚举属性
/// （只有 left / center / right 三档，输出 <c>has-text-align-*</c>），而图片、多列、分组的 <c>align</c> 是 supports 的
/// 宽度对齐（输出 <c>alignwide</c> 这类 class），两者语义不同。
/// </summary>
internal static class TextBlockClasses
{
    /// <summary>算根 class：选择文字对齐后加 <c>has-text-align-{值}</c>（未选择时不加），首字下沉加 <c>has-drop-cap</c>；都没有时返回 <see langword="null"/>。</summary>
    /// <param name="align">对齐。</param>
    /// <param name="dropCap">首字下沉。</param>
    /// <returns>class 串；没有为 <see langword="null"/>。</returns>
    public static string? For(string? align, bool dropCap = false)
    {
        var alignment = align is "left" or "center" or "right" ? "has-text-align-" + align : null;
        return (alignment, dropCap) switch
        {
            (null, false) => null,
            (null, true) => "has-drop-cap",
            ({ } value, false) => value,
            ({ } value, true) => value + " has-drop-cap",
        };
    }
}

/// <summary>段落的属性。</summary>
/// <param name="Text">行内富文本（保存时已按白名单清洗，原样输出）。</param>
/// <param name="Align">对齐：<c>left</c> / <c>center</c> / <c>right</c>。</param>
/// <param name="DropCap">首字下沉。</param>
public sealed record ParagraphAttrs(string? Text, string? Align, bool? DropCap);

/// <summary><c>core/paragraph</c> 的渲染器：<c>&lt;p&gt;…&lt;/p&gt;</c>，文字原样输出。</summary>
public sealed class ParagraphBlock : BlockRenderer<ParagraphAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<ParagraphAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var wrapper = context.Wrapper(TextBlockClasses.For(context.TypedAttrs?.Align, context.TypedAttrs?.DropCap == true));
        return ValueTask.FromResult(new Html($"<p{wrapper}>{context.TypedAttrs?.Text}</p>\n"));
    }
}

/// <summary>标题的属性。</summary>
/// <param name="Text">行内富文本。</param>
/// <param name="Level">级别 1–6。</param>
/// <param name="Align">对齐：<c>left</c> / <c>center</c> / <c>right</c>。</param>
public sealed record HeadingAttrs(string? Text, int? Level, string? Align);

/// <summary><c>core/heading</c> 的渲染器：<c>&lt;h{级别}&gt;</c>，级别夹到 1–6。</summary>
public sealed class HeadingBlock : BlockRenderer<HeadingAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<HeadingAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var level = Math.Clamp(context.TypedAttrs?.Level ?? 2, 1, 6);
        var wrapper = context.Wrapper(TextBlockClasses.For(context.TypedAttrs?.Align));
        return ValueTask.FromResult(new Html($"<h{level}{wrapper}>{context.TypedAttrs?.Text}</h{level}>\n"));
    }
}

/// <summary>列表的属性。</summary>
/// <param name="Ordered">有序。</param>
/// <param name="Items">旧写法的列表项（字符串数组）；新内容用 <c>core/list-item</c> 子区块，保存时会升级过去。</param>
public sealed record ListAttrs(bool? Ordered, IReadOnlyList<JsonElement>? Items)
{
    /// <summary>显式起始值，反转且未设置时由浏览器按列表项数量开始编号。</summary>
    public int? Start { get; set; }

    /// <summary>列表记号的 WordPress 样式名。</summary>
    public string? Type { get; set; }

    /// <summary>按倒序编号。</summary>
    public bool Reversed { get; set; }
}

/// <summary><c>core/list</c> 的渲染器：<c>&lt;ul&gt;</c> / <c>&lt;ol&gt;</c>，先输出旧写法的 <c>items</c>，再接子区块。</summary>
public sealed class ListBlock : BlockRenderer<ListAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<ListAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tag = context.TypedAttrs?.Ordered == true ? "ol" : "ul";
        var html = new StringBuilder(128);
        var wrapper = context.WrapperAttributes;
        if (tag == "ol" && context.TypedAttrs?.Type is "upper-alpha" or "lower-alpha" or "upper-roman" or "lower-roman")
        {
            var style = "list-style-type:" + context.TypedAttrs.Type;
            wrapper = wrapper with { Style = string.IsNullOrEmpty(wrapper.Style) ? style : style + ";" + wrapper.Style };
        }
        html.Append('<').Append(tag).Append(wrapper.ToAttributes());
        if (context.TypedAttrs?.Reversed == true)
            html.Append(" reversed");
        if (context.TypedAttrs?.Start is int start)
            html.Append(" start=\"").Append(start.ToString(CultureInfo.InvariantCulture)).Append('"');
        html.Append(">\n");
        if (context.TypedAttrs?.Items is { } items)
        {
            foreach (var item in items)
            {
                html.Append("<li>").Append(item.ValueKind == JsonValueKind.String ? item.GetString() : "").Append("</li>\n");
            }
        }

        html.Append(context.ChildrenHtml.Value).Append("</").Append(tag).Append(">\n");
        return ValueTask.FromResult(new Html(html.ToString()));
    }
}

/// <summary>列表项的属性。</summary>
/// <param name="Text">行内富文本。</param>
public sealed record ListItemAttrs(string? Text);

/// <summary><c>core/list-item</c> 的渲染器：<c>&lt;li&gt;…&lt;/li&gt;</c>，子列表接在文字后面。</summary>
public sealed class ListItemBlock : BlockRenderer<ListItemAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<ListItemAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var children = context.ChildrenHtml.Value;
        return ValueTask.FromResult(new Html($"<li{context.Wrapper()}>{context.TypedAttrs?.Text}{(children.Length == 0 ? "" : "\n" + children)}</li>\n"));
    }
}

/// <summary>引用的属性。</summary>
/// <param name="Text">行内富文本。</param>
/// <param name="Citation">出处，旧资料按字面值输出，新编辑器显式声明行内 HTML。</param>
public sealed record QuoteAttrs(string? Text, string? Citation);

/// <summary><c>core/quote</c> 的渲染器：<c>&lt;blockquote&gt;&lt;p&gt;…&lt;/p&gt;&lt;cite&gt;…&lt;/cite&gt;&lt;/blockquote&gt;</c>。</summary>
public sealed class QuoteBlock : BlockRenderer<QuoteAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<QuoteAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var html = new StringBuilder(96);
        var alignment = TextBlockClasses.For(context.Block.GetString("textAlign"));
        // 早期版本提供居中摆放，继续显示旧文章；新的摆放菜单与文字对齐各自独立。
        if (context.Block.GetString("align") == "center")
            alignment = alignment is null ? "aligncenter" : "aligncenter " + alignment;
        if (!context.WrapperAttributes.Classes.Contains("np-block-quote", StringComparer.Ordinal))
            alignment = alignment is null ? "np-block-quote" : "np-block-quote " + alignment;
        html.Append("<blockquote").Append(context.Wrapper(alignment)).Append('>');
        if (!string.IsNullOrEmpty(context.TypedAttrs?.Text) || context.Children.Count == 0)
            html.Append("<p>").Append(context.TypedAttrs?.Text).Append("</p>");
        html.Append(context.ChildrenHtml.Value);
        if (context.TypedAttrs?.Citation is { Length: > 0 } citation)
        {
            var body = context.Block.GetString("citationFormat") == "html"
                ? SanitizeCitation(citation, context.Services.GetService(typeof(IRichTextSanitizer)) as IRichTextSanitizer ?? new RichTextSanitizer())
                : Html.Escape(citation);
            html.Append("<cite>").Append(body).Append("</cite>");
        }

        html.Append("</blockquote>\n");
        return ValueTask.FromResult(new Html(html.ToString()));
    }

    /// <summary>在容器中清洗，以保留出处开头与末尾的空白。</summary>
    internal static string SanitizeCitation(string citation, IRichTextSanitizer sanitizer)
    {
        using var document = new HtmlParser().ParseDocument(sanitizer.SanitizeBlockInline("<span>" + citation + "</span>"));
        var body = document.Body;
        return body?.ChildNodes.Length == 1 && body.FirstElementChild?.LocalName == "span"
            ? body.FirstElementChild.InnerHtml
            : Html.Escape(citation);
    }
}

/// <summary>代码的属性。</summary>
/// <param name="Text">源码（输出时整段 HTML 编码，不按富文本清洗）。</param>
/// <param name="Language">语言（高亮由主题样式做，这里只放到 <c>&lt;code&gt;</c> 的 class 上）。</param>
public sealed record CodeAttrs(string? Text, string? Language);

/// <summary>代码的可选格式须精确表示同一段源码，旧代码始终按字面值处理。</summary>
internal static class CodeInlineHtml
{
    internal static string? Normalize(string text, string? formatted, IRichTextSanitizer sanitizer)
    {
        if (string.IsNullOrEmpty(formatted))
            return null;
        // 外壳使开头、结尾的换行和空格也属于片段；清洗后再按 DOM 文本核对。
        var clean = sanitizer.SanitizeBlockInline("<span>" + formatted + "</span>");
        using var document = new HtmlParser().ParseDocument(clean);
        var body = document.Body;
        var span = body?.FirstElementChild;
        if (body?.ChildNodes.Length != 1 || span?.LocalName != "span" || span.ChildElementCount == 0)
            return null;
        var literal = (IElement)span.Clone();
        foreach (var formula in literal.QuerySelectorAll("math"))
            formula.Parent!.ReplaceChild(document.CreateTextNode(formula.GetAttribute("data-latex") ?? ""), formula);
        if (literal.TextContent != text)
            return null;
        foreach (var mark in span.QuerySelectorAll("*"))
        {
            if (mark.LocalName == "sup" && int.TryParse(mark.TextContent, out var number) && BlockFootnotes.Reference(mark.GetAttribute("data-fn"), number) is { } reference)
            {
                mark.OuterHtml = reference;
                continue;
            }
            if (mark.Closest("sup[data-fn]") is not null)
                continue;
            if (mark.LocalName == "math")
            {
                if (InlineMath.Markup(mark.OuterHtml) is not { } math)
                    return null;
                mark.OuterHtml = math;
                continue;
            }
            if (mark.Closest("math") is not null)
                continue;
            if (mark.LocalName == "img")
            {
                if (InlineImage.Markup(mark.GetAttribute("src"), mark.GetAttribute("alt"), mark.ClassName, mark.GetAttribute("style")) is not { } markup)
                    return null;
                mark.OuterHtml = markup;
                continue;
            }
            if (mark.LocalName is not ("strong" or "b" or "bdo" or "kbd" or "em" or "i" or "u" or "s" or "del" or "code" or "mark" or "sub" or "sup" or "a") ||
                mark.LocalName == "a" && BlockSchema.NavigationUrl(mark.GetAttribute("href")) is null)
            {
                return null;
            }
            foreach (var attribute in mark.Attributes.ToArray())
            {
                if (mark.LocalName == "bdo" && (attribute.Name == "lang" || attribute.Name == "dir" && attribute.Value is "ltr" or "rtl"))
                    continue;
                if (mark.LocalName != "a" || attribute.Name is not ("href" or "title" or "target" or "rel") ||
                    attribute.Name == "target" && attribute.Value != "_blank")
                {
                    mark.RemoveAttribute(attribute.Name);
                }
            }
        }
        return span.InnerHtml;
    }
}

/// <summary><c>core/code</c> 的渲染器：仅将通过校验的行内格式用于字面源码。</summary>
public sealed class CodeBlock : BlockRenderer<CodeAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<CodeAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var language = context.TypedAttrs?.Language?.Trim();
        var classAttr = !string.IsNullOrEmpty(language) && language.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+' or '#' or '.')
            ? $" class=\"language-{language}\""
            : "";
        var text = context.TypedAttrs?.Text ?? "";
        var formatted = context.Block.GetString("formattedText") is { Length: > 0 } rich
            ? CodeInlineHtml.Normalize(text, rich, context.Services.GetService(typeof(IRichTextSanitizer)) as IRichTextSanitizer ?? new RichTextSanitizer())
            : null;
        // 文档末尾会执行简码，代码中的方括号仍须按字面显示。
        var content = (formatted ?? Html.Escape(text)).Replace("[", "&#91;", StringComparison.Ordinal);
        return ValueTask.FromResult(new Html($"<pre{context.Wrapper()}><code{classAttr}>{content}</code></pre>\n"));
    }
}

/// <summary>原始 HTML 区块的属性。</summary>
/// <param name="Html">一段 HTML（没有 <c>html:unfiltered</c> 能力时保存前已按块级白名单清洗）。</param>
public sealed record HtmlAttrs(string? Html);

/// <summary>
/// <c>core/html</c> 的渲染器：原样输出，末尾补换行。这块没有自己的根元素，所以 supports 包装
/// （自定义 class、锚点）只在确实有东西要放时才包一层 <c>&lt;div&gt;</c>——什么都没声明时输出和从前一样。
/// </summary>
public sealed class HtmlBlock : BlockRenderer<HtmlAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<HtmlAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var raw = context.TypedAttrs?.Html;
        return ValueTask.FromResult(context.WrapperAttributes.IsEmpty
            ? new Html($"{raw}\n")
            : new Html($"<div{context.Wrapper()}>{raw}</div>\n"));
    }
}

/// <summary><c>core/separator</c> 的渲染器：<c>&lt;hr&gt;</c>。</summary>
public sealed class SeparatorBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var decorative = context.Block.GetString("tagName") == "div";
        var cssOpacity = context.Block.GetString("opacity") == "css";
        var classes = decorative ? "np-block-separator np-separator" : "np-block-separator";
        if (cssOpacity)
        {
            classes += " has-css-opacity";
        }

        var wrapper = context.Wrapper(classes);
        return ValueTask.FromResult(new Html(decorative ? $"<div{wrapper}></div>\n" : $"<hr{wrapper}>\n"));
    }
}
