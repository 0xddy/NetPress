using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>有限容器保留原生保存外壳与内部区块注释，不固化访客的关联 ID 和当前打开状态。</summary>
internal static class FiniteTransfer
{
    private static readonly IReadOnlyDictionary<string, string[]> Config = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["core/details"] = ["showContent", "placeholder", "allowedBlocks"],
        ["core/accordion"] = ["iconPosition", "showIcon", "autoclose", "headingLevel", "levelOptions", "ariaLabel"],
        ["core/accordion-item"] = ["openByDefault"],
        ["core/accordion-heading"] = ["level", "iconPosition", "showIcon", "openByDefault"],
        ["core/accordion-panel"] = ["templateLock", "allowedBlocks"],
        ["core/tabs"] = ["activeTabIndex"],
        ["core/tab-list"] = ["ariaLabel"],
        ["core/tab-panels"] = [],
        ["core/tab-panel"] = ["label"],
    };

    internal static bool Matches(string type) => Config.ContainsKey(type);
    internal static bool HasChildren(string type) => type is not ("core/accordion-heading" or "core/tab-list");
    internal static string? TypeOf(IElement element) => element.LocalName == "details" ? "core/details" :
        Config.Keys.FirstOrDefault(type => element.ClassList.Contains("wp-block-" + type[5..]));

    internal static Block ImportBlock(string type, JsonObject? source, IElement? element, HtmlConvertOptions options, List<Block> children)
    {
        var attrs = Import(type, source, element, options);
        var block = HtmlBlockConverter.Make(type, attrs, children);
        if (attrs["metadata"] is JsonObject metadata)
        {
            block.Name = QuoteTransfer.Text(metadata, "name");
            if (metadata["blockVisibility"] is { } visibility)
                block.Visibility = JsonSerializer.SerializeToElement(visibility);
            if (metadata["ignoredHookedBlocks"] is JsonArray ignored)
            {
                block.IgnoredHookedBlocks = ignored.OfType<JsonValue>().Select(static value => value.TryGetValue<string>(out var name) ? name : null)
                    .OfType<string>().ToArray();
            }
        }
        return block;
    }

    internal static JsonObject Import(string type, JsonObject? source, IElement? element, HtmlConvertOptions options)
    {
        var result = TextBlockTransfer.ImportGroup(source, element);
        if (QuoteTransfer.Text(result, "className") is { } classes)
        {
            var custom = string.Join(' ', classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(token => token != "wp-block-" + type[5..] && token != "np-block-" + type[5..]));
            if (custom.Length == 0)
                result.Remove("className");
            else
                result["className"] = custom;
        }
        if (source?["lock"] is JsonObject locked)
            result["lock"] = locked.DeepClone();
        var alignment = QuoteTransfer.Text(source, "align") ?? element?.ClassList.FirstOrDefault(static name => name is "alignleft" or "aligncenter" or "alignright" or "alignwide" or "alignfull")?[5..];
        if (Alignment(type, alignment))
            result["align"] = alignment;
        foreach (var key in Config[type])
        {
            if (source?[key] is { } value)
                result[key] = value.DeepClone();
        }
        if (type == "core/details")
        {
            result["summary"] = element?.Children.FirstOrDefault(static child => child.LocalName == "summary")?.InnerHtml ?? QuoteTransfer.Text(source, "summary") ?? "";
            result["name"] = element?.GetAttribute("name") ?? QuoteTransfer.Text(source, "name");
            if (source?["showContent"] is null)
                result["showContent"] = element?.HasAttribute("open") == true;
        }
        else if (type == "core/accordion-heading")
        {
            result["title"] = element?.QuerySelector(".wp-block-accordion-heading__toggle-title")?.InnerHtml ?? QuoteTransfer.Text(source, "title") ?? "";
            if (source?["level"] is null && element?.LocalName is { Length: 2 } tag && tag[0] == 'h' && tag[1] is >= '1' and <= '6')
                result["level"] = tag[1] - '0';
        }
        else if (type == "core/tab-list")
        {
            result["tabs"] = source?["tabs"] is JsonArray saved ? saved.DeepClone() : new JsonArray(element?.Children
                .Where(static child => child.LocalName == "button").Select(static child => (JsonNode)new JsonObject { ["label"] = child.InnerHtml }).ToArray() ?? []);
        }
        if (type is "core/accordion-heading" or "core/tab-list" && element?.QuerySelector("button") is { } button)
        {
            var target = TextBlockTransfer.ImportGroup(source, button);
            foreach (var (key, value) in target)
            {
                if (key.StartsWith("padding", StringComparison.Ordinal) || key.StartsWith("customPadding", StringComparison.Ordinal) ||
                    key.StartsWith("border", StringComparison.Ordinal) || key == "shadow" || type == "core/tab-list" &&
                    key is "textColor" or "customTextColor" or "backgroundColor" or "customBackgroundColor" or "gradient" or "customGradient")
                {
                    result[key] = value?.DeepClone();
                }
            }
            if (type == "core/accordion-heading" && element.QuerySelector(".wp-block-accordion-heading__toggle-title") is { } title)
            {
                var titleStyle = TextBlockTransfer.ImportGroup(source, title);
                foreach (var key in new[] { "textDecoration", "letterSpacing" })
                {
                    if (titleStyle[key] is { } value)
                        result[key] = value.DeepClone();
                }
            }
        }
        if (type == "core/accordion")
        {
            var background = QuoteTransfer.Import(source, element, options.RewriteUrl);
            foreach (var (key, _) in QuoteTransfer.BackgroundFields)
            {
                if (background[key] is { } value)
                    result[key] = value.DeepClone();
            }
        }
        return result;
    }

    /// <summary>父级图标与标题级别只投影到公共保存副本，不修改原文档或嵌套面板里的另一个折叠容器。</summary>
    internal static IReadOnlyList<Block> ChildrenForExport(Block block)
    {
        if (block.Type != "core/accordion")
            return block.Children;
        return block.Children.Select(item => item.Type != "core/accordion-item" ? item : Copy(item, item.Attrs, item.Children.Select(heading =>
        {
            if (heading.Type != "core/accordion-heading")
                return heading;
            var attrs = heading.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
            attrs["iconPosition"] = block.GetString("iconPosition") ?? "right";
            attrs["showIcon"] = block.GetBoolean("showIcon", true);
            if (heading.GetInt32("level") is not (>= 1 and <= 6))
                attrs["level"] = Math.Clamp(block.GetInt32("headingLevel", 3), 1, 6);
            return Copy(heading, JsonSerializer.SerializeToElement(attrs), heading.Children);
        }).ToArray())).ToArray();
    }

    internal static (string? Attributes, string Html) Export(Block block, string rendered, string children)
    {
        var group = new Block { Type = "core/group", Attrs = block.Attrs };
        var common = TextBlockTransfer.Export(group, groupContent: "");
        var attrs = common.Attributes is { Length: > 0 } json ? JsonNode.Parse(json)!.AsObject() : new JsonObject();
        attrs.Remove("tagName");
        var metadata = attrs["metadata"] as JsonObject ?? new JsonObject();
        if (block.Name is { } blockName)
            metadata["name"] = blockName;
        if (block.Visibility is { } visibility)
            metadata["blockVisibility"] = JsonNode.Parse(visibility.GetRawText());
        if (block.IgnoredHookedBlocks is { } ignored)
            metadata["ignoredHookedBlocks"] = new JsonArray(ignored.Select(static name => (JsonNode)JsonValue.Create(name)!).ToArray());
        if (metadata.Count > 0 && attrs["metadata"] is null)
            attrs["metadata"] = metadata;
        if (Alignment(block.Type, block.GetString("align")))
            attrs["align"] = block.GetString("align");
        var source = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        if (source["lock"] is JsonObject locked)
            attrs["lock"] = locked.DeepClone();
        foreach (var key in Config[block.Type])
        {
            if (source[key] is { } value)
                attrs[key] = value.DeepClone();
        }
        if (block.Type == "core/accordion")
        {
            var background = new JsonObject();
            foreach (var (key, _) in QuoteTransfer.BackgroundFields)
            {
                if (source[key] is { } value && BlockBackground.Read(key, JsonSerializer.SerializeToElement(value)) is { } safe)
                    background[key] = key == "backgroundImage" ? JsonNode.Parse(safe) : JsonValue.Create(safe);
            }
            if (background.Count > 0)
            {
                var style = attrs["style"] as JsonObject ?? new JsonObject();
                style["background"] = background;
                attrs["style"] = style;
            }
        }
        using var document = new HtmlParser().ParseDocument(string.IsNullOrEmpty(rendered) ? common.Html : rendered);
        var root = document.Body!.FirstElementChild!;
        var authoredClasses = (block.GetString("className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        foreach (var element in root.QuerySelectorAll("*").Prepend(root))
        {
            foreach (var attribute in element.Attributes.Where(static attribute => attribute.Name.StartsWith("data-np-", StringComparison.Ordinal) || attribute.Name.StartsWith("data-wp-", StringComparison.Ordinal)).ToArray())
                element.RemoveAttribute(attribute.Name);
            foreach (var token in element.ClassList.Where(token => BlockCss.IsScopeClass(token) || !authoredClasses.Contains(token) &&
                (token.StartsWith("is-layout-", StringComparison.Ordinal) || token.Contains("-is-layout-", StringComparison.Ordinal) || token.StartsWith("np-layout-", StringComparison.Ordinal))).ToArray())
            {
                element.ClassList.Remove(token);
            }
            element.RemoveAttribute("hidden");
        }
        if (string.IsNullOrEmpty(block.GetString("anchor")))
            root.RemoveAttribute("id");
        root.RemoveAttribute("aria-labelledby");
        if (string.IsNullOrEmpty(block.GetString("ariaLabel")))
            root.RemoveAttribute("aria-label");
        foreach (var button in root.QuerySelectorAll("button"))
        {
            foreach (var name in new[] { "aria-expanded", "aria-controls", "aria-selected", "tabindex", "id" })
                button.RemoveAttribute(name);
        }
        var prefix = block.Type == "core/details" ? root.Children.FirstOrDefault(static child => child.LocalName == "summary")?.OuterHtml ?? "" : "";
        if (HasChildren(block.Type))
            root.InnerHtml = "";
        var html = root.OuterHtml;
        if (HasChildren(block.Type))
        {
            var end = html.LastIndexOf("</", StringComparison.Ordinal);
            html = html[..end] + prefix + children + html[end..];
        }
        return (attrs.Count == 0 ? null : attrs.ToJsonString(), html);
    }

    private static Block Copy(Block block, JsonElement? attrs, IReadOnlyList<Block> children) => new()
    {
        Type = block.Type,
        Id = block.Id,
        Name = block.Name,
        Visibility = block.Visibility,
        Version = block.Version,
        Attrs = attrs,
        Children = children,
        Bindings = block.Bindings,
        IgnoredHookedBlocks = block.IgnoredHookedBlocks,
        NeedsReview = block.NeedsReview,
    };

    private static bool Alignment(string type, string? value) => value is "wide" or "full" && type is "core/details" or "core/accordion" or "core/tabs" ||
        type == "core/tabs" && value is "left" or "center" or "right";
}
