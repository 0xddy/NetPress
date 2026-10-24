namespace NetPress.Blocks;

/// <summary>
/// 容器区块的渲染器基类：<c>&lt;div class="np-{名字}"&gt;</c> 包住已渲染的子区块。
/// 对齐、颜色、间距等 supports 的 class / style 包装随第 3 周的渲染管线加上，这里只出基础类名。
/// </summary>
public abstract class ContainerBlockRenderer : BlockRenderer
{
    /// <summary>容器的类名后缀（<c>columns</c> / <c>column</c> / <c>group</c>）。</summary>
    protected abstract string ClassName { get; }

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ValueTask.FromResult(new Html($"<div class=\"np-{ClassName}\">\n{context.ChildrenHtml.Value}</div>\n"));
    }
}

/// <summary><c>core/columns</c> 的渲染器。</summary>
public sealed class ColumnsBlock : ContainerBlockRenderer
{
    /// <inheritdoc />
    protected override string ClassName => "columns";
}

/// <summary><c>core/column</c> 的渲染器。</summary>
public sealed class ColumnBlock : ContainerBlockRenderer
{
    /// <inheritdoc />
    protected override string ClassName => "column";
}

/// <summary><c>core/group</c> 的渲染器。<c>tagName</c> 属性随第 3 周的 supports 包装生效，这里一律 <c>div</c>。</summary>
public sealed class GroupBlock : ContainerBlockRenderer
{
    /// <inheritdoc />
    protected override string ClassName => "group";
}
