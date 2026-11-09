using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>
/// 容器区块的渲染器基类：<c>&lt;div class="np-{名字}"&gt;</c> 包住已渲染的子区块，根元素带上 supports 包装
/// （对齐、颜色、间距、锚点、自定义 class、样式变体都由管线算好，见 <see cref="BlockWrapperAttributes"/>）。
/// 按属性算出来的类名与属性由 <see cref="ExtraClass"/> / <see cref="ExtraAttributes"/> 两个扩展点加。
/// </summary>
public abstract class ContainerBlockRenderer : BlockRenderer
{
    /// <summary>容器的类名后缀（<c>columns</c> / <c>column</c> / <c>group</c> / <c>buttons</c>）。</summary>
    protected abstract string ClassName { get; }

    /// <summary>根元素的标签名；缺省 <c>div</c>。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>标签名。</returns>
    protected virtual string Tag(BlockRenderContext context) => "div";

    /// <summary>按属性算出来的额外类名（如多列的垂直对齐）；缺省没有。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>类名，空或 <see langword="null"/> 表示没有。</returns>
    protected virtual string? ExtraClass(BlockRenderContext context) => null;

    /// <summary>按属性算出来的额外非样式属性串，以空格开头；缺省没有。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>属性串，空串表示没有。</returns>
    protected virtual string ExtraAttributes(BlockRenderContext context) => "";

    /// <summary>渲染器已校验的额外样式，与通用外观合并成一个 style 属性。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>样式声明；没有时为空引用。</returns>
    protected virtual string? ExtraStyle(BlockRenderContext context) => null;

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tag = Tag(context);
        var className = ExtraClass(context) is { Length: > 0 } extra ? "np-" + ClassName + " " + extra : "np-" + ClassName;
        var wrapper = context.WrapperAttributes;
        if (ExtraStyle(context) is { Length: > 0 } style)
            wrapper = wrapper with { Style = wrapper.Style is { Length: > 0 } existing ? existing + ";" + style : style };
        return ValueTask.FromResult(new Html($"<{tag}{wrapper.ToAttributes(className)}{ExtraAttributes(context)}>\n{context.ChildrenHtml.Value}</{tag}>\n"));
    }

    /// <summary>读一个字符串属性；没有或不是字符串为 <see langword="null"/>。</summary>
    /// <param name="context">上下文。</param>
    /// <param name="name">属性名。</param>
    /// <returns>值。</returns>
    protected static string? StringAttr(BlockRenderContext context, string name)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Attrs.ValueKind == JsonValueKind.Object
            && context.Attrs.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }
}

/// <summary>
/// <c>core/columns</c> 的渲染器：<c>verticalAlign</c> 为 <c>center</c> / <c>bottom</c> 时根元素多一个
/// <c>is-vertically-aligned-{值}</c> 类（<c>top</c> 是缺省，不出类），规则在 <c>BlockBaseCss</c> 里。
/// </summary>
public sealed class ColumnsBlock : ContainerBlockRenderer
{
    /// <inheritdoc />
    protected override string ClassName => "columns";

    /// <inheritdoc />
    protected override string? ExtraClass(BlockRenderContext context)
    {
        var classes = new List<string>();
        if (StringAttr(context, "verticalAlign") is ("center" or "bottom") and var align)
            classes.Add("is-vertically-aligned-" + align);
        if (!context.Block.GetBoolean("isStackedOnMobile", true))
            classes.Add("is-not-stacked-on-mobile");
        return string.Join(' ', classes);
    }
}

/// <summary>
/// <c>core/column</c> 的渲染器：<c>width</c> 是 <c>30%</c> / <c>240px</c> 这样的安全值时输出
/// <c>style="flex-basis:{宽}"</c>（配合 <c>BlockBaseCss</c> 里 <c>.np-column[style*="flex-basis"]{flex-grow:0}</c>
/// 让设了宽度的栏不再伸展）；为空或不合法就不输出，这栏按 <c>flex:1 1 0</c> 均分。
/// </summary>
public sealed partial class ColumnBlock : ContainerBlockRenderer
{
    /// <inheritdoc />
    protected override string ClassName => "column";

    /// <inheritdoc />
    protected override string? ExtraClass(BlockRenderContext context) =>
        StringAttr(context, "verticalAlign") is ("top" or "center" or "bottom" or "stretch") and var align ? "is-vertically-aligned-" + align : null;

    /// <inheritdoc />
    protected override string? ExtraStyle(BlockRenderContext context) => WidthValue(StringAttr(context, "width")) is { } width ? "flex-basis:" + width : null;

    private static string? WidthValue(string? value) => value is { Length: > 0 and <= 64 } && Width().IsMatch(value) ? value : null;

    /// <summary>只认数字加 <c>%</c> / <c>px</c> / <c>rem</c> / <c>em</c>（百分比最常见）：进 style 的值必须自己可控。</summary>
    [GeneratedRegex(@"\A\d+(\.\d+)?(%|px|rem|em|vw|vh)\z")]
    private static partial Regex Width();
}

/// <summary><c>core/group</c> 的渲染器：<c>tagName</c> 决定根元素标签（只认定义里枚举的那几个，其余一律 <c>div</c>）。</summary>
public sealed class GroupBlock : ContainerBlockRenderer
{
    private static readonly string[] Tags = ["div", "header", "main", "section", "article", "aside", "footer", "nav"];

    /// <inheritdoc />
    protected override string ClassName => "group";

    /// <inheritdoc />
    protected override string ExtraAttributes(BlockRenderContext context)
    {
        if (context.Block.GetString("tagName") == "nav" && context.Block.GetString("ariaLabel") is { } label && !string.IsNullOrWhiteSpace(label))
            return " aria-label=\"" + Html.Escape(label) + "\"";

        return context.WrapperAttributes.Id == "main" && context.WrapperAttributes.Classes.Contains("np-template-main", StringComparer.Ordinal)
            ? " tabindex=\"-1\"" : "";
    }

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
