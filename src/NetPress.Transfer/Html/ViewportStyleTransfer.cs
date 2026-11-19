using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>在公开 WordPress 块注释和本站的设备状态属性之间传递样式，保留未识别的组供再次导出。</summary>
internal static class ViewportStyleTransfer
{
    private const string Attribute = "viewportStyles";
    private static readonly string[] States = ["@mobile", "@tablet"];
    private static readonly string[] ButtonStates = [":hover", ":focus", ":focus-visible", ":active"];

    internal static void Import(Block block, JsonObject? attributes)
    {
        if (attributes?["style"] is not JsonObject style || Read(style, block.Type) is not { } viewport)
            return;
        var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } value ? JsonNode.Parse(value.GetRawText())!.AsObject() : new JsonObject();
        attrs[Attribute] = viewport;
        block.Attrs = JsonSerializer.SerializeToElement(attrs);
    }

    internal static string? Export(Block block, string? attributes)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attrs || !attrs.TryGetProperty(Attribute, out var raw) ||
            raw.ValueKind != JsonValueKind.Object || Read(JsonNode.Parse(raw.GetRawText())!.AsObject(), block.Type) is not { } viewport)
        {
            return attributes;
        }

        var result = attributes is null ? new JsonObject() : JsonNode.Parse(attributes)!.AsObject();
        if (result["style"] is not JsonObject style)
        {
            result["style"] = style = new JsonObject();
        }
        foreach (var (key, value) in viewport)
            style[key] = value?.DeepClone();
        return result.ToJsonString();
    }

    private static JsonObject? Read(JsonObject source, string blockType)
    {
        var result = new JsonObject();
        foreach (var key in blockType == "core/button" ? States.Concat(ButtonStates) : States)
        {
            if (source[key] is JsonObject { Count: > 0 } value)
                result[key] = value.DeepClone();
        }
        return result.Count == 0 ? null : result;
    }
}
