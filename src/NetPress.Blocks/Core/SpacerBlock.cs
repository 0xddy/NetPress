using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>间隔不带可访问内容。横向尺寸与 Flex 子项的伸缩基础尺寸分别保存。</summary>
public sealed class SpacerBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var stretch = context.Attrs.TryGetProperty("flexItem", out var flex) && flex.ValueKind == JsonValueKind.Object &&
            flex.TryGetProperty("selfStretch", out var mode) && mode.ValueKind == JsonValueKind.String ? mode.GetString() : null;
        var declarations = new List<string>();
        if (context.WrapperAttributes.Style is { } style)
            declarations.Add(style);
        if (stretch is not ("fit" or "fill"))
            declarations.Add("height:" + (BlockLayout.Spacing(context.Block.GetString("height")) ?? "100px"));
        if (BlockLayout.Spacing(context.Block.GetString("width")) is { } width)
            declarations.Add("width:" + width);
        var wrapper = context.WrapperAttributes with { Style = string.Join(';', declarations) };
        return ValueTask.FromResult(new Html($"<div{wrapper.ToAttributes("np-block-spacer")} aria-hidden=\"true\"></div>\n"));
    }
}
