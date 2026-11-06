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
        if (Declarations(attributes) is { Count: > 0 } declarations)
        {
            WordPressFieldBindings.Read(block, declarations);
            // 原生声明已分流到可执行绑定或外来声明，不能留下解绑后复活的影子副本。
            if (block.Attrs is { ValueKind: System.Text.Json.JsonValueKind.Object } raw)
            {
                var attrs = JsonNode.Parse(raw.GetRawText())!.AsObject();
                if (attrs["metadata"] is JsonObject metadata)
                {
                    metadata.Remove("bindings");
                    if (metadata.Count == 0)
                        attrs.Remove("metadata");
                    block.Attrs = System.Text.Json.JsonSerializer.SerializeToElement(attrs);
                }
            }
        }
    }

    internal static string? Export(Block block, string? attributes)
    {
        if (WordPressFieldBindings.Write(block) is not { } declarations)
            return attributes;
        var result = attributes is null ? new JsonObject() : JsonNode.Parse(attributes)!.AsObject();
        if (result["metadata"] is not JsonObject metadata)
            result["metadata"] = metadata = new JsonObject();
        metadata["bindings"] = declarations;
        return result.ToJsonString().Replace("--", "\\u002d\\u002d", StringComparison.Ordinal);
    }
}
