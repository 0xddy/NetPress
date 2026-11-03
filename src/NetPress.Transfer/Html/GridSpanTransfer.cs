using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>统一投影网格位置、跨度和 Flex 子项尺寸；只合并保存注释，不改变区块的 HTML 与其它样式。</summary>
internal static class GridSpanTransfer
{
    internal static void Import(Block block, JsonObject? attributes)
    {
        var source = (attributes?["style"] as JsonObject)?["layout"];
        var span = Project(source, "columnSpan", "rowSpan");
        var position = Project(source, "columnStart", "rowStart");
        var flex = Flex(source);
        if (span is null && position is null && flex is null)
            return;
        var result = block.Attrs is { ValueKind: JsonValueKind.Object } attrs ? JsonNode.Parse(attrs.GetRawText())!.AsObject() : new JsonObject();
        if (span is not null)
            result["gridSpan"] = span;
        if (position is not null)
            result["gridPosition"] = position;
        if (flex is not null)
            result["flexItem"] = flex;
        block.Attrs = JsonSerializer.SerializeToElement(result);
    }

    internal static string? Export(Block block, string? attributes)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attrs)
            return attributes;
        var span = Read("gridSpan", "columnSpan", "rowSpan");
        var position = Read("gridPosition", "columnStart", "rowStart");
        var flex = attrs.TryGetProperty("flexItem", out var item) ? Flex(JsonNode.Parse(item.GetRawText())) : null;
        if (span is null && position is null && flex is null)
            return attributes;
        var result = attributes is null ? new JsonObject() : JsonNode.Parse(attributes)!.AsObject();
        if (result["style"] is not JsonObject style)
            result["style"] = style = new JsonObject();
        if (style["layout"] is not JsonObject layout)
            style["layout"] = layout = new JsonObject();
        Merge(span);
        Merge(position);
        Merge(flex);
        return result.ToJsonString();

        void Merge(JsonObject? fields)
        {
            if (fields is not null)
            {
                foreach (var pair in fields)
                    layout[pair.Key] = pair.Value?.DeepClone();
            }
        }

        JsonObject? Read(string key, string column, string row) => attrs.TryGetProperty(key, out var raw) && raw.ValueKind == JsonValueKind.Object
            ? Project(JsonNode.Parse(raw.GetRawText()), column, row) : null;
    }

    private static JsonObject? Flex(JsonNode? source)
    {
        if (source is not JsonObject item || item["selfStretch"] is not JsonValue value ||
            !value.TryGetValue<string>(out var mode) || mode is not ("fit" or "fill" or "fixed" or "fixedNoShrink"))
        {
            return null;
        }
        var result = new JsonObject { ["selfStretch"] = mode };
        if (item["flexSize"] is JsonValue size && size.TryGetValue<string>(out var text) && SpacerTransfer.Size(text) is { } valid)
        {
            result["flexSize"] = valid;
        }
        else if (item.ContainsKey("flexSize") && item["flexSize"] is null)
        {
            result["flexSize"] = null;
        }
        return result;
    }

    private static JsonObject? Project(JsonNode? source, string column, string row)
    {
        if (source is not JsonObject span)
            return null;
        var result = new JsonObject();
        foreach (var key in new[] { column, row })
        {
            if (span[key] is JsonValue count && count.TryGetValue<int>(out var number) && number > 0)
                result[key] = number;
        }
        return result.Count == 0 ? null : result;
    }
}
