using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>把保存注释中的声明与区块树互转，保留已有的其它排版和样式属性。</summary>
internal static class BindingTransfer
{
    internal static JsonObject? Declarations(JsonObject? attributes) =>
        (attributes?["metadata"] as JsonObject)?["bindings"] as JsonObject;

    internal static void Import(Block block, JsonObject? attributes)
    {
        EditorNoteTransfer.ImportMetadata(block, attributes);
        var name = HasPatternSlots(block) ? QuoteTransfer.Text(attributes?["metadata"] as JsonObject, "name") : null;
        if (name is not null)
            block.Name = name;
        var declarations = Declarations(attributes);
        if (declarations is { Count: > 0 })
            WordPressFieldBindings.Read(block, declarations);

        // 已投影的元数据只保留在区块上，重命名或解绑后不能从属性复活。
        if ((name is not null || declarations is { Count: > 0 }) &&
            block.Attrs is { ValueKind: System.Text.Json.JsonValueKind.Object } raw)
        {
            var attrs = JsonNode.Parse(raw.GetRawText())!.AsObject();
            if (attrs["metadata"] is JsonObject metadata)
            {
                if (name is not null)
                    metadata.Remove("name");
                if (declarations is { Count: > 0 })
                    metadata.Remove("bindings");
                if (metadata.Count == 0)
                    attrs.Remove("metadata");
                block.Attrs = System.Text.Json.JsonSerializer.SerializeToElement(attrs);
            }
        }
    }

    internal static string? Export(Block block, string? attributes)
    {
        var declarations = WordPressFieldBindings.Write(block);
        var name = HasPatternSlots(block) ? block.Name : null;
        if (name is null && declarations is null)
            return attributes;
        var result = attributes is null ? new JsonObject() : JsonNode.Parse(attributes)!.AsObject();
        if (result["metadata"] is not JsonObject metadata)
            result["metadata"] = metadata = new JsonObject();
        if (name is not null)
            metadata["name"] = name;
        if (declarations is not null)
            metadata["bindings"] = declarations;
        return result.ToJsonString().Replace("--", "\\u002d\\u002d", StringComparison.Ordinal);
    }

    // 其他区块仍由各自的原生转换器保存元数据，避免改写历史区块树。
    private static bool HasPatternSlots(Block block) => PatternOverrides.Slots.Any(slot => slot.Type == block.Type);
}
