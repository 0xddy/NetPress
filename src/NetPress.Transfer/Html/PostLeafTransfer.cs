using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>文章标题、摘要和组合作者保持动态声明；本站旧模式通过标准元数据往返。</summary>
internal static class PostLeafTransfer
{
    internal static JsonObject Import(string type, JsonObject? source)
    {
        source ??= new JsonObject();
        var result = ContextualBlockTransfer.Import(source, false);
        if (type == "core/post-title" && source["align"] is { } align)
            result["align"] = align.DeepClone();
        if (type == "core/post-excerpt")
        {
            result["excerptLength"] = source["excerptLength"]?.DeepClone() ?? JsonValue.Create(55);
            result["showMoreOnNewLine"] = source["showMoreOnNewLine"]?.DeepClone() ?? JsonValue.Create(true);
        }
        if (type == "core/post-author")
        {
            result["showAvatar"] = source["showAvatar"]?.DeepClone() ?? JsonValue.Create(true);
            result["avatarSize"] = source["avatarSize"]?.DeepClone() ?? JsonValue.Create(48);
            ImageTransfer.ImportDuotone(result, source);
        }
        if (type != "core/post-excerpt")
            result["linkTarget"] = source["linkTarget"]?.DeepClone() ?? JsonValue.Create("_self");
        if (type == "core/post-author-name")
            return result;
        if ((source["metadata"] as JsonObject)?["netpressPost"] is JsonObject bridge &&
            bridge["version"] is JsonValue version && version.TryGetValue<int>(out var number) && number == 1 &&
            JsonNode.DeepEquals(State(type, source), bridge["nativeState"]) && bridge["attributes"] is JsonObject legacy)
        {
            foreach (var field in new[] { "length", "excerptLength", "prefix", "byline", "showAvatar" })
            {
                if (legacy.ContainsKey(field))
                    result[field] = legacy[field]?.DeepClone();
                else if (field is "byline" or "prefix")
                    result.Remove(field);
            }
        }
        return result;
    }

    internal static string Export(Block block)
    {
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } attrs ? JsonNode.Parse(attrs.GetRawText())!.AsObject() : new JsonObject();
        var result = JsonNode.Parse(block.Type == "core/post-author" ? AvatarTransfer.Export(block) : ContextualBlockTransfer.Export(block))!.AsObject();
        if (block.Type == "core/post-title" && source["align"] is { } align)
            result["align"] = align.DeepClone();
        if (block.Type != "core/post-excerpt")
            result["linkTarget"] = source["linkTarget"]?.DeepClone() ?? JsonValue.Create("_self");
        if (block.Type == "core/post-author-name")
            return result.ToJsonString();
        // 每次出口以当前有效模式重建快照，不能让旧桥接在用户改回默认值时复活。
        if (result["metadata"] is JsonObject metadata)
            metadata.Remove("netpressPost");
        var legacy = new JsonObject();
        if (block.Type == "core/post-excerpt" && source["excerptLength"] is null)
        {
            // 原生词数与旧字符数不可假映射；保旧模式供未修改投影的本站回读。
            legacy["length"] = source["length"]?.DeepClone() ?? JsonValue.Create(120);
            legacy["excerptLength"] = null;
            result["excerptLength"] = 55;
        }
        if (block.Type == "core/post-author")
        {
            result["showAvatar"] = source["showAvatar"]?.DeepClone() ?? JsonValue.Create((block.Version ?? 1) >= 2);
            result["avatarSize"] = source["avatarSize"]?.DeepClone() ?? JsonValue.Create(48);
            if (source["byline"] is null && source["prefix"] is not null)
            {
                legacy["prefix"] = source["prefix"]!.DeepClone();
                legacy["byline"] = null;
                result["byline"] = source["prefix"]!.DeepClone();
            }
        }
        result.Remove("length");
        result.Remove("prefix");
        if (legacy.Count > 0)
        {
            if (result["metadata"] is not JsonObject)
                result["metadata"] = new JsonObject();
            result["metadata"]!["netpressPost"] = new JsonObject { ["version"] = 1, ["attributes"] = legacy, ["nativeState"] = State(block.Type, result) };
        }
        return result.ToJsonString();
    }

    private static JsonObject State(string type, JsonObject source)
    {
        var defaults = type == "core/post-excerpt"
            ? new JsonObject { ["excerptLength"] = 55, ["moreText"] = "", ["showMoreOnNewLine"] = true }
            : new JsonObject { ["byline"] = "", ["showAvatar"] = true, ["avatarSize"] = 48, ["showBio"] = false, ["isLink"] = false, ["linkTarget"] = "_self" };
        foreach (var field in defaults.ToArray())
        {
            if (source[field.Key] is { } value)
                defaults[field.Key] = value.DeepClone();
        }
        return defaults;
    }
}
