using System.Text.Json;
using NetPress.Localization;

namespace NetPress.Blocks.Patterns;

/// <summary>WordPress 核心查询块的四个起始设计。</summary>
internal static class QueryDesignPatterns
{
    /// <summary>按查询块起始选择器的顺序登记设计。</summary>
    internal static IReadOnlyList<BlockPattern> All { get; } =
    [
        Create("query-standard-posts", I18n.Mark("QueryDesign.Standard"), 3, "", """
            { "type": "core/post-template", "children": [
              { "type": "core/post-title", "attrs": { "isLink": true } },
              { "type": "core/post-featured-image", "attrs": { "isLink": true, "align": "wide" } },
              { "type": "core/post-excerpt" },
              { "type": "core/separator" },
              { "type": "core/post-date" }
            ] }
            """),
        Create("query-medium-posts", I18n.Mark("QueryDesign.ImageAtLeft"), 3, "", """
            { "type": "core/post-template", "children": [
              { "type": "core/columns", "attrs": { "align": "wide" }, "children": [
                { "type": "core/column", "attrs": { "width": "66.66%" }, "children": [
                  { "type": "core/post-featured-image", "attrs": { "isLink": true } }
                ] },
                { "type": "core/column", "attrs": { "width": "33.33%" }, "children": [
                  { "type": "core/post-title", "attrs": { "isLink": true } },
                  { "type": "core/post-excerpt" }
                ] }
              ] }
            ] }
            """),
        Create("query-small-posts", I18n.Mark("QueryDesign.SmallImageAndTitle"), 3, "", """
            { "type": "core/post-template", "children": [
              { "type": "core/columns", "attrs": { "verticalAlign": "center" }, "children": [
                { "type": "core/column", "attrs": { "verticalAlign": "center", "width": "25%" }, "children": [
                  { "type": "core/post-featured-image", "attrs": { "isLink": true } }
                ] },
                { "type": "core/column", "attrs": { "verticalAlign": "center", "width": "75%" }, "children": [
                  { "type": "core/post-title", "attrs": { "isLink": true } }
                ] }
              ] }
            ] }
            """),
        // 原版的旧式 displayLayout 由文章模板的固定三列网格呈现。
        Create("query-grid-posts", I18n.Mark("QueryDesign.Grid"), 6, "exclude", """
            { "type": "core/post-template", "attrs": { "layout": { "type": "grid", "columnCount": 3 } }, "children": [
              { "type": "core/group", "attrs": { "layout": { "inherit": false }, "customPaddingTop": "30px", "customPaddingRight": "30px", "customPaddingBottom": "30px", "customPaddingLeft": "30px" }, "children": [
                { "type": "core/post-title", "attrs": { "isLink": true } },
                { "type": "core/post-excerpt" },
                { "type": "core/post-date" }
              ] }
            ] }
            """),
    ];

    private static BlockPattern Create(string name, string title, int perPage, string sticky, string template)
    {
        var query = new
        {
            perPage,
            pages = 0,
            offset = 0,
            postType = "post",
            order = "desc",
            orderBy = "date",
            author = "",
            search = "",
            exclude = Array.Empty<long>(),
            sticky,
            inherit = false,
        };
        return new BlockPattern
        {
            Name = "core/" + name,
            Title = title,
            Categories = ["posts"],
            BlockTypes = ["core/query"],
            Content = new BlockTree
            {
                Blocks = [new Block
                {
                    Type = "core/query",
                    // 保留原生 query，同时平铺渲染器和检查器使用的属性。原版的空作者表示无筛选。
                    Attrs = JsonSerializer.SerializeToElement(new
                    {
                        query.perPage, query.pages, query.offset, query.postType, query.order, query.orderBy,
                        query.search, query.exclude, query.sticky, query.inherit, query,
                    }),
                    Children = BlockTree.Parse("{\"v\":1,\"blocks\":[" + template + "]}").Blocks,
                }],
            },
        };
    }
}
