using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Blocks;

/// <summary>简码块只对保存原文自动分段，执行留在文档末尾，未知标签保持可编辑身份。</summary>
public sealed class ShortcodeBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var text = context.Block.GetString("text") ?? "";
        var sanitizer = context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer();
        return new(new Html(FreeformBlock.Autop(sanitizer.SanitizeBlock(text))));
    }
}
