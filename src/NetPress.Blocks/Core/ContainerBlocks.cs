using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>
/// 容器区块的渲染器基类：<c>&lt;div class="np-{名字}"&gt;</c> 包住已渲染的子区块，根元素带上 supports 包装
/// （对齐、颜色、间距、锚点、自定义 class、样式变体都由管线算好，见 <see cref="BlockWrapperAttributes"/>）。
/// </summary>
public abstract class ContainerBlockRenderer : BlockRenderer
{
    /// <summary>容器的类名后缀（<c>columns</c> / <c>column</c> / <c>group</c> / <c>buttons</c>）。</summary>
    protected abstract string ClassName { get; }

    /// <summary>根元素的标签名；缺省 <c>div</c>。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>标签名。</returns>
    protected virtual string Tag(BlockRenderContext context) => "div";

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tag = Tag(context);
        return ValueTask.FromResult(new Html($"<{tag}{context.Wrapper("np-" + ClassName)}>\n{context.ChildrenHtml.Value}</{tag}>\n"));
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

/// <summary><c>core/group</c> 的渲染器：<c>tagName</c> 决定根元素标签（只认定义里枚举的那几个，其余一律 <c>div</c>）。</summary>
public sealed class GroupBlock : ContainerBlockRenderer
{
    private static readonly string[] Tags = ["div", "section", "aside", "header", "footer"];

    /// <inheritdoc />
    protected override string ClassName => "group";

    /// <inheritdoc />
    protected override string Tag(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Attrs.ValueKind == JsonValueKind.Object
            && context.Attrs.TryGetProperty("tagName", out var value)
            && value.ValueKind == JsonValueKind.String
            && Tags.Contains(value.GetString(), StringComparer.Ordinal)
                ? value.GetString()!
                : "div";
    }
}
