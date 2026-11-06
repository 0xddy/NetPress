using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>内联导航与共享菜单的 WordPress 保存属性；导航的数字目标与本站区块的稳定 ID 分开。</summary>
internal static class NavigationTransfer
{
    private static readonly string[] ItemAttributes = ["label", "url", "opensInNewTab", "description", "title", "rel", "kind", "anchor", "className"];

    internal static JsonObject? Import(string type, JsonObject? attributes, HtmlConvertOptions options)
    {
        if (attributes is null)
            return null;
        var parent = type == "core/navigation";
        var result = parent ? ContextualBlockTransfer.Import(attributes, navigation: false, regularAlign: true) : Copy(attributes);
        if (!parent)
        {
            if (attributes["id"] is JsonValue id && id.TryGetValue<long>(out var number))
                result["targetId"] = number;
            if (QuoteTransfer.Text(attributes, "type") is { } entityType)
                result["entityType"] = entityType;
            if (QuoteTransfer.Text(attributes, "url") is { } url && options.RewriteUrl is { } rewrite)
                result["url"] = rewrite(url);
        }
        return result.Count > 0 ? result : null;
    }

    internal static string? Export(Block block, bool topLevel)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attrs)
            return null;
        var source = JsonNode.Parse(attrs.GetRawText())!.AsObject();
        var parent = block.Type == "core/navigation";
        var result = parent ? JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject() : Copy(source);
        if (!parent)
        {
            result[block.Type == "core/navigation-submenu" ? "isTopLevelItem" : "isTopLevelLink"] = topLevel;
            if (source["targetId"] is { } id)
                result["id"] = id.DeepClone();
            if (source["entityType"] is { } type)
                result["type"] = type.DeepClone();
        }
        return result.Count > 0 ? result.ToJsonString() : null;
    }

    private static JsonObject Copy(JsonObject source)
    {
        var result = new JsonObject();
        foreach (var name in ItemAttributes)
        {
            if (source[name] is { } value)
                result[name] = value.DeepClone();
        }
        return result;
    }
}
