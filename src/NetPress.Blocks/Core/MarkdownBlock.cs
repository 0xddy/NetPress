using Markdig;

namespace NetPress.Blocks;

/// <summary>Markdown 区块存储作者输入的源码。</summary>
internal sealed class MarkdownAttrs
{
    public string? Source { get; set; }
}

/// <summary>渲染 Markdown，保留源码中的 HTML 为文字，并清洗生成的链接和图片。</summary>
internal sealed class MarkdownBlock : BlockRenderer<MarkdownAttrs>
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().DisableHtml().Build();
    private readonly IRichTextSanitizer _sanitizer;

    public MarkdownBlock(IRichTextSanitizer? sanitizer = null)
    {
        _sanitizer = sanitizer ?? RichTextSanitizer.Default;
    }

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<MarkdownAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var html = Markdown.ToHtml(context.TypedAttrs?.Source ?? string.Empty, Pipeline);
        return ValueTask.FromResult(new Html($"<div{context.Wrapper("np-markdown")}>{_sanitizer.SanitizeBlock(html)}</div>\n"));
    }
}
