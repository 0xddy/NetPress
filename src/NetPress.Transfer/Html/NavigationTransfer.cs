using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>内联导航与共享菜单的 WordPress 保存属性；导航的数字目标与本站区块的稳定 ID 分开。</summary>
internal static class NavigationTransfer
{
    private static readonly string[] ItemAttributes = ["label", "url", "opensInNewTab", "description", "title", "rel", "kind", "anchor", "className"];
    private static readonly HashSet<string> HomeAppearanceFields = new(StringComparer.Ordinal)
    {
        "anchor", "className", "style", "fontSize", "customFontSize", "fontFamily", "fontWeight", "fontStyle",
        "lineHeight", "letterSpacing", "textDecoration", "textTransform",
    };

    internal static JsonObject? Import(string type, JsonObject? attributes, HtmlConvertOptions options)
    {
        if (attributes is null)
            return null;
        if (type == "core/home-link")
        {
            var home = HomeAppearance(attributes);
            CopyHomeContent(attributes, home);
            return home.Count > 0 ? home : null;
        }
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
        if (block.Type == "core/home-link")
        {
            var appearance = HomeAppearance(source);
            var saved = TextBlockTransfer.Export(HtmlBlockConverter.Make("core/group", appearance), groupContent: "");
            var home = saved.Attributes is null ? new JsonObject() : JsonNode.Parse(saved.Attributes)!.AsObject();
            if (appearance["anchor"] is { } anchor)
                home["anchor"] = anchor.DeepClone();
            CopyHomeContent(source, home);
            return home.Count > 0 ? home.ToJsonString() : null;
        }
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

    /// <summary>首页链接只承载已支持的外观，目标地址始终由站点解析。</summary>
    private static JsonObject HomeAppearance(JsonObject source)
    {
        var result = TextBlockTransfer.ImportGroup(source, null);
        foreach (var key in result.Select(static field => field.Key).Where(static key => !HomeAppearanceFields.Contains(key)).ToArray())
            result.Remove(key);
        return result;
    }

    /// <summary>保留显式的空标签与描述，省略缺省的值。</summary>
    private static void CopyHomeContent(JsonObject source, JsonObject target)
    {
        if (QuoteTransfer.Text(source, "label") is { } label)
            target["label"] = label;
        if (source["opensInNewTab"] is JsonValue flag && flag.TryGetValue<bool>(out var opensInNewTab) && opensInNewTab)
            target["opensInNewTab"] = true;
        if (QuoteTransfer.Text(source, "description") is { } description)
            target["description"] = description;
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
