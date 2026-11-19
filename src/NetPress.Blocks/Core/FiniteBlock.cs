using System.Globalization;
using System.Text;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Blocks;

/// <summary>折叠容器和标签页的服务端语义结构；打开状态与选中标签的访客操作不修改存储。</summary>
public sealed class FiniteBlock : BlockRenderer
{
    internal const string AccordionItemKey = "netpress.accordion-item";
    internal const string TabsKey = "netpress.tabs";
    private sealed record Item(string Id, bool Open);
    private sealed class Tabs(string id, string[] ids, int active)
    {
        internal string Id { get; } = id;
        internal string[] Ids { get; } = ids;
        internal int Active { get; } = active;
        internal int PanelIndex = -1;
    }

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var block = context.Block;
        switch (block.Type)
        {
            case "core/details":
                context.Services.GetService<FiniteAssets>()?.Enqueue();
                var summary = block.GetString("summary");
                var open = block.GetBoolean("showContent");
                var details = $"<details{context.Wrapper("wp-block-details")}{(open ? " open" : "")}{Attribute("name", block.GetString("name"))}><summary>{Inline(context, string.IsNullOrEmpty(summary) ? PostData.Translator(context.Services)[NetPress.Localization.I18n.Mark("Finite.Details")].Value : summary)}</summary>{context.ChildrenHtml.Value}</details>";
                return new Html((open ? details : LowerImagePriority(details)) + "\n");
            case "core/accordion":
                context.Services.GetService<FiniteAssets>()?.Enqueue();
                var children = await context.RenderChildrenAsync(new Dictionary<string, object?>
                {
                    ["core/accordion-icon-position"] = block.GetString("iconPosition") ?? "right",
                    ["core/accordion-show-icon"] = block.GetBoolean("showIcon", true),
                    ["core/accordion-heading-level"] = Math.Clamp(block.GetInt32("headingLevel", 3), 1, 6),
                }).ConfigureAwait(false);
                return new Html($"<div{context.Wrapper("wp-block-accordion")} role=\"group\" data-np-accordion-autoclose=\"{(block.GetBoolean("autoclose") ? "true" : "false")}\"{Attribute("aria-label", block.GetString("ariaLabel"))}>{children.Value}</div>\n");
            case "core/accordion-item":
                var item = new Item("accordion-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture), block.GetBoolean("openByDefault"));
                var body = await context.RenderChildrenAsync(new Dictionary<string, object?>
                {
                    [AccordionItemKey] = item,
                    ["core/accordion-open-by-default"] = item.Open,
                }).ConfigureAwait(false);
                return new Html($"<div{context.Wrapper("wp-block-accordion-item" + (item.Open ? " is-open" : ""))}>{body.Value}</div>\n");
            case "core/accordion-heading":
                return Heading(context);
            case "core/accordion-panel":
                var parent = context.Context.GetValueOrDefault(AccordionItemKey) as Item;
                return new Html($"<div{context.Wrapper("wp-block-accordion-panel")}{Attribute("id", parent?.Id + (parent is null ? "" : "-panel"))}{Attribute("aria-labelledby", parent?.Id)} role=\"region\"{(parent is { Open: false } ? " hidden=\"until-found\"" : "")}>{context.ChildrenHtml.Value}</div>\n");
            case "core/tabs":
                context.Services.GetService<FiniteAssets>()?.Enqueue();
                var id = context.WrapperAttributes.Id ?? "tabs_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
                var panels = block.Children.FirstOrDefault(static child => child.Type == "core/tab-panels")?.Children
                    .Where(static child => child.Type == "core/tab-panel").ToArray() ?? [];
                var ids = panels.Select((panel, index) => panel.GetString("anchor") is { Length: > 0 } anchor ? anchor : id + "-tab-" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
                var active = Math.Clamp(block.GetInt32("activeTabIndex"), 0, Math.Max(0, ids.Length - 1));
                var content = await context.RenderChildrenAsync(new Dictionary<string, object?> { [TabsKey] = new Tabs(id, ids, active) }).ConfigureAwait(false);
                return new Html($"<div{(context.WrapperAttributes with { Id = id }).ToAttributes("wp-block-tabs")} data-np-tabs=\"true\" data-np-active-tab=\"{active.ToString(CultureInfo.InvariantCulture)}\">{content.Value}</div>\n");
            case "core/tab-list":
                return TabList(context);
            case "core/tab-panels":
                return new Html($"<div{context.Wrapper("wp-block-tab-panels")}>{context.ChildrenHtml.Value}</div>\n");
            case "core/tab-panel":
                var tabs = context.Context.GetValueOrDefault(TabsKey) as Tabs;
                var index = tabs is null ? 0 : Interlocked.Increment(ref tabs.PanelIndex);
                var panelId = context.WrapperAttributes.Id ?? (tabs is null ? null : index < tabs.Ids.Length ? tabs.Ids[index] : tabs.Id + "-tab-" + index.ToString(CultureInfo.InvariantCulture));
                var wrapper = (context.WrapperAttributes with { Id = panelId }).ToAttributes("wp-block-tab-panel");
                return new Html($"<section{wrapper} role=\"tabpanel\" tabindex=\"0\"{Attribute("aria-labelledby", panelId is null ? null : "tab__" + panelId)}{(tabs is not null && index != tabs.Active ? " hidden" : "")}>{context.ChildrenHtml.Value}</section>\n");
            default:
                return Html.Empty;
        }
    }

    private static string LowerImagePriority(string html)
    {
        if (!html.Contains("<img", StringComparison.OrdinalIgnoreCase))
            return html;

        using var document = new HtmlParser().ParseDocument(html);
        var images = document.QuerySelectorAll("img");
        if (images.Length == 0)
            return html;

        foreach (var image in images)
            image.SetAttribute("fetchpriority", "low");
        return document.Body!.InnerHtml;
    }

    private static Html Heading(BlockRenderContext context)
    {
        var block = context.Block;
        var item = context.Context.GetValueOrDefault(AccordionItemKey) as Item;
        var level = Math.Clamp(block.GetInt32("level", context.Context.GetValueOrDefault("core/accordion-heading-level") is int inherited ? inherited : 3), 1, 6);
        var show = context.Context.GetValueOrDefault("core/accordion-show-icon") is bool visible ? visible : block.GetBoolean("showIcon", true);
        var position = context.Context.GetValueOrDefault("core/accordion-icon-position") as string ?? block.GetString("iconPosition");
        var icon = show ? "<span class=\"wp-block-accordion-heading__toggle-icon\" aria-hidden=\"true\">+</span>" : "";
        var classes = "wp-block-accordion-heading" + (show ? position == "left" ? " has-icon has-icon-left" : " has-icon has-icon-right" : "");
        var appearance = Appearance(context, tabList: false);
        return new Html($"<h{level}{appearance.Root.ToAttributes(classes)}><button{ButtonAttributes("wp-block-accordion-heading__toggle", appearance)} type=\"button\"{Attribute("id", item?.Id)}{Attribute("aria-controls", item is null ? null : item.Id + "-panel")} aria-expanded=\"{(item?.Open == true ? "true" : "false")}\">{(position == "left" ? icon : "")}<span class=\"wp-block-accordion-heading__toggle-title\"{Attribute("style", appearance.Title)}>{Inline(context, block.GetString("title"))}</span>{(position == "left" ? "" : icon)}</button></h{level}>\n");
    }

    private static Html TabList(BlockRenderContext context)
    {
        var tabs = context.Context.GetValueOrDefault(TabsKey) as Tabs;
        var appearance = Appearance(context, tabList: true);
        var output = new StringBuilder($"<div{appearance.Root.ToAttributes("wp-block-tab-list")} role=\"tablist\"{Attribute("aria-label", context.Block.GetString("ariaLabel") is { Length: > 0 } label ? label : PostData.Translator(context.Services)[NetPress.Localization.I18n.Mark("Finite.TabbedContent")].Value)}>");
        if (context.Block.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty("tabs", out var values) && values.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var value in values.EnumerateArray())
            {
                var selected = tabs is null ? index == 0 : index == tabs.Active;
                var id = tabs is not null && index < tabs.Ids.Length ? tabs.Ids[index] : null;
                var text = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("label", out var caption) && caption.ValueKind == JsonValueKind.String ? caption.GetString() : "";
                output.Append("<button").Append(ButtonAttributes(null, appearance)).Append(" type=\"button\" role=\"tab\" aria-selected=\"").Append(selected ? "true" : "false").Append("\" tabindex=\"").Append(selected ? "0" : "-1").Append('"')
                    .Append(Attribute("id", id is null ? null : "tab__" + id)).Append(Attribute("aria-controls", id)).Append('>').Append(Inline(context, text)).Append("</button>");
                index++;
            }
        }
        return new Html(output.Append("</div>\n").ToString());
    }

    private static string Inline(BlockRenderContext context, string? value) => value is null ? "" : AudioBlock.Caption(context, value);
    private static string Attribute(string name, string? value) => string.IsNullOrEmpty(value) ? "" : " " + name + "=\"" + Html.Escape(value) + "\"";

    private static (BlockWrapperAttributes Root, string Button, string ButtonClasses, string Title) Appearance(BlockRenderContext context, bool tabList)
    {
        var root = new List<string>();
        var button = new List<string>();
        var title = new List<string>();
        foreach (var declaration in (context.WrapperAttributes.Style ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = declaration.IndexOf(':');
            var property = colon > 0 ? declaration[..colon].Trim() : "";
            if (!tabList && property is "letter-spacing" or "text-decoration")
            {
                title.Add(declaration);
            }
            else if (property.StartsWith("padding", StringComparison.Ordinal) || property.StartsWith("border", StringComparison.Ordinal) || property == "box-shadow" ||
                tabList && (property == "color" || property.StartsWith("background", StringComparison.Ordinal)))
            {
                button.Add(declaration);
            }
            else
            {
                root.Add(declaration);
            }
        }
        var buttonClasses = context.WrapperAttributes.Classes.Where(token => token.StartsWith("has-", StringComparison.Ordinal) &&
            (token.EndsWith("-border-color", StringComparison.Ordinal) || token == "has-border-color" ||
                tabList && (token.EndsWith("-color", StringComparison.Ordinal) || token is "has-background" or "has-text-color"))).ToArray();
        return (context.WrapperAttributes with { Style = string.Join(';', root), Classes = context.WrapperAttributes.Classes.Except(buttonClasses, StringComparer.Ordinal).ToArray() },
            string.Join(';', button), string.Join(' ', buttonClasses), string.Join(';', title));
    }

    private static string ButtonAttributes(string? ownClass, (BlockWrapperAttributes Root, string Button, string ButtonClasses, string Title) appearance) =>
        Attribute("class", string.Join(' ', new[] { ownClass, appearance.ButtonClasses }.Where(static value => !string.IsNullOrEmpty(value)))) + Attribute("style", appearance.Button);
}
