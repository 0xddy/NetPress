using System.Text;
using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>段落的属性。</summary>
/// <param name="Text">行内富文本（保存时已按白名单清洗，原样输出）。</param>
public sealed record ParagraphAttrs(string? Text);

/// <summary><c>core/paragraph</c> 的渲染器：<c>&lt;p&gt;…&lt;/p&gt;</c>，文字原样输出。</summary>
public sealed class ParagraphBlock : BlockRenderer<ParagraphAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<ParagraphAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ValueTask.FromResult(new Html($"<p>{context.TypedAttrs?.Text}</p>\n"));
    }
}

/// <summary>标题的属性。</summary>
/// <param name="Text">行内富文本。</param>
/// <param name="Level">级别 1–6。</param>
public sealed record HeadingAttrs(string? Text, int? Level);

/// <summary><c>core/heading</c> 的渲染器：<c>&lt;h{级别}&gt;</c>，级别夹到 1–6。</summary>
public sealed class HeadingBlock : BlockRenderer<HeadingAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<HeadingAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var level = Math.Clamp(context.TypedAttrs?.Level ?? 2, 1, 6);
        return ValueTask.FromResult(new Html($"<h{level}>{context.TypedAttrs?.Text}</h{level}>\n"));
    }
}

/// <summary>列表的属性。</summary>
/// <param name="Ordered">有序。</param>
/// <param name="Items">旧写法的列表项（字符串数组）；新内容用 <c>core/list-item</c> 子区块，保存时会升级过去。</param>
public sealed record ListAttrs(bool? Ordered, IReadOnlyList<JsonElement>? Items);

/// <summary><c>core/list</c> 的渲染器：<c>&lt;ul&gt;</c> / <c>&lt;ol&gt;</c>，先输出旧写法的 <c>items</c>，再接子区块。</summary>
public sealed class ListBlock : BlockRenderer<ListAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<ListAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tag = context.TypedAttrs?.Ordered == true ? "ol" : "ul";
        var html = new StringBuilder(128);
        html.Append('<').Append(tag).Append(">\n");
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

/// <summary><c>core/list-item</c> 的渲染器：<c>&lt;li&gt;…&lt;/li&gt;</c>。嵌套子列表随第 3 周的 supports 包装一起做，这里先不输出子区块。</summary>
public sealed class ListItemBlock : BlockRenderer<ListItemAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<ListItemAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ValueTask.FromResult(new Html($"<li>{context.TypedAttrs?.Text}</li>\n"));
    }
}

/// <summary>引用的属性。</summary>
/// <param name="Text">行内富文本。</param>
/// <param name="Citation">出处（输出时 HTML 编码）。</param>
public sealed record QuoteAttrs(string? Text, string? Citation);

/// <summary><c>core/quote</c> 的渲染器：<c>&lt;blockquote&gt;&lt;p&gt;…&lt;/p&gt;&lt;cite&gt;…&lt;/cite&gt;&lt;/blockquote&gt;</c>。</summary>
public sealed class QuoteBlock : BlockRenderer<QuoteAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<QuoteAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var html = new StringBuilder(96);
        html.Append("<blockquote><p>").Append(context.TypedAttrs?.Text).Append("</p>");
        if (context.TypedAttrs?.Citation is { Length: > 0 } citation)
        {
            html.Append("<cite>").Append(Html.Escape(citation)).Append("</cite>");
        }

        html.Append("</blockquote>\n");
        return ValueTask.FromResult(new Html(html.ToString()));
    }
}

/// <summary>代码的属性。</summary>
/// <param name="Text">源码（输出时整段 HTML 编码，不按富文本清洗）。</param>
/// <param name="Language">语言（高亮随第 3 周的前台样式一起做，这里不输出）。</param>
public sealed record CodeAttrs(string? Text, string? Language);

/// <summary><c>core/code</c> 的渲染器：<c>&lt;pre&gt;&lt;code&gt;</c>，源码整段编码。</summary>
public sealed class CodeBlock : BlockRenderer<CodeAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<CodeAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ValueTask.FromResult(new Html($"<pre><code>{Html.Escape(context.TypedAttrs?.Text ?? "")}</code></pre>\n"));
    }
}

/// <summary>原始 HTML 区块的属性。</summary>
/// <param name="Html">一段 HTML（没有 <c>html:unfiltered</c> 能力时保存前已按块级白名单清洗）。</param>
public sealed record HtmlAttrs(string? Html);

/// <summary><c>core/html</c> 的渲染器：原样输出，末尾补换行。</summary>
public sealed class HtmlBlock : BlockRenderer<HtmlAttrs>
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<HtmlAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ValueTask.FromResult(new Html($"{context.TypedAttrs?.Html}\n"));
    }
}

/// <summary><c>core/separator</c> 的渲染器：<c>&lt;hr&gt;</c>。</summary>
public sealed class SeparatorBlock : BlockRenderer
{
    private static readonly Html Rule = new("<hr>\n");

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context) => ValueTask.FromResult(Rule);
}
