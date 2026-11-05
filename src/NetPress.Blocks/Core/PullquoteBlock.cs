using System.Text;

namespace NetPress.Blocks;

/// <summary>醒目引文的原生 figure 外壳；正文与出处都是独立的行内富文本，不变成嵌套段落区块。</summary>
public sealed class PullquoteBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sanitizer = context.Services.GetService(typeof(IRichTextSanitizer)) as IRichTextSanitizer ?? new RichTextSanitizer();
        var classes = "np-block-pullquote";
        if (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } alignment)
            classes += " " + alignment;
        var html = new StringBuilder("<figure").Append(context.Wrapper(classes)).Append("><blockquote><p>")
            .Append(QuoteBlock.SanitizeCitation(context.Block.GetString("value") ?? "", sanitizer)).Append("</p>");
        if (context.Block.GetString("citation") is { Length: > 0 } citation)
            html.Append("<cite>").Append(QuoteBlock.SanitizeCitation(citation, sanitizer)).Append("</cite>");
        return ValueTask.FromResult(new Html(html.Append("</blockquote></figure>\n").ToString()));
    }
}
