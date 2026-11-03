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
        if (Declarations(attributes) is { Count: > 0 } declarations)
            WordPressFieldBindings.Read(block, declarations);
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
