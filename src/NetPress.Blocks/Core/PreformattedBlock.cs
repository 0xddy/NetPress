namespace NetPress.Blocks;

/// <summary>预格式与诗歌以原生 pre 保存受限富文本，保留空白，不套入代码语义。</summary>
public sealed class PreformattedBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var verse = context.Block.Type == "core/verse";
        var sanitizer = context.Services.GetService(typeof(IRichTextSanitizer)) as IRichTextSanitizer ?? new RichTextSanitizer();
        var content = QuoteBlock.SanitizeCitation(context.Block.GetString("content") ?? "", sanitizer);
        var classes = verse ? "np-block-verse" : "np-block-preformatted";
        if (verse && TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align)
            classes += " " + align;
        // HTML 的 pre 起始标签会吃掉一个紧随的 LF，额外一个 LF 才能还原作者实际首行。
        return ValueTask.FromResult(new Html("<pre" + context.Wrapper(classes) + ">" +
            (content.StartsWith('\n') ? "\n" : "") + content + "</pre>\n"));
    }
}
