namespace NetPress.Blocks;

/// <summary>独立公式只显示已清洗的块级 MathML，源码作为配置供编辑器再次编辑。</summary>
public sealed class MathBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var markup = BlockMath.Markup(context.Block.GetString("latex"), context.Block.GetString("mathML"));
        return ValueTask.FromResult(markup is null ? Html.Empty : new Html("<div" + context.Wrapper("np-block-math wp-block-math") + ">" + markup + "</div>\n"));
    }
}
