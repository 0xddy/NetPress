using System.Text.Json;
using NetPress.Localization;

namespace NetPress.Blocks.Patterns;

/// <summary>WordPress 核心导航覆盖层设计；导航内容在渲染时读取当前站点，不固定菜单或页面链接。</summary>
internal static class NavigationOverlayPatterns
{
    internal static IReadOnlyList<BlockPattern> All { get; } =
    [
        Create("navigation-overlay", I18n.Mark("BlockPatternRegistry.NavigationOverlay"), "white", "black", """
            [
              { "type": "core/group", "attrs": { "align": "wide", "layout": { "type": "flex", "flexWrap": "nowrap", "justifyContent": "right" } }, "children": [
                { "type": "core/navigation-overlay-close" }
              ] },
              { "type": "core/navigation", "attrs": { "layout": { "type": "flex", "orientation": "vertical" }, "showSubmenuIcon": false, "submenuVisibility": "always" } }
            ]
            """),
        Create("navigation-overlay-black-bg", I18n.Mark("BlockPatternRegistry.NavigationOverlayBlackBackground"), "#000000", "white", """
            [
              { "type": "core/group", "attrs": { "align": "wide", "padding": "30", "layout": { "type": "flex", "flexWrap": "nowrap", "justifyContent": "space-between", "verticalAlignment": "top" } }, "children": [
                { "type": "core/navigation", "attrs": { "lineHeight": "1", "fontSize": "xx-large", "layout": { "type": "flex", "orientation": "vertical" } } },
                { "type": "core/navigation-overlay-close", "attrs": { "displayMode": "text", "textColor": "white", "customPaddingTop": "0", "customPaddingBottom": "0", "customPaddingLeft": "0", "customPaddingRight": "0", "elements": { "link": { "color": { "text": "var:preset|color|white" } } } } }
              ] }
            ]
            """),
        Create("navigation-overlay-centered", I18n.Mark("BlockPatternRegistry.NavigationOverlayCentered"), "#eeeeee", "black", """
            [
              { "type": "core/group", "attrs": { "align": "wide", "layout": { "type": "flex", "flexWrap": "nowrap", "justifyContent": "right" } }, "children": [
                { "type": "core/navigation-overlay-close" }
              ] },
              { "type": "core/group", "attrs": { "align": "wide", "minHeight": "90vh", "layout": { "type": "flex", "orientation": "vertical", "justifyContent": "center", "verticalAlignment": "center" } }, "children": [
                { "type": "core/navigation", "attrs": { "layout": { "type": "flex", "orientation": "vertical", "justifyContent": "center" } } }
              ] }
            ]
            """),
    ];

    private static BlockPattern Create(string name, string title, string background, string foreground, string children)
    {
        // WordPress 的 style.spacing / dimensions / color 映射为本站 supports 属性。
        var attrs = new Dictionary<string, object>
        {
            [background.StartsWith('#') ? "customBackgroundColor" : "backgroundColor"] = background,
            ["textColor"] = foreground,
            ["padding"] = "40",
            ["minHeight"] = "100vh",
            ["layout"] = new { type = "default" },
            ["elements"] = new { link = new { color = new { text = "var:preset|color|" + foreground } } },
        };
        return new BlockPattern
        {
            Name = "core/" + name,
            Title = title,
            Categories = ["navigation"],
            BlockTypes = ["core/template-part/navigation-overlay"],
            Content = new BlockTree
            {
                Blocks = [new Block { Type = "core/group", Attrs = JsonSerializer.SerializeToElement(attrs), Children = BlockTree.Parse("{\"v\":1,\"blocks\":" + children + "}").Blocks }],
            },
        };
    }
}
