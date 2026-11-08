using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;

namespace NetPress.Admin.Services;

internal static partial class ThemeStyleBook
{
    /// <summary>构造折叠、导航和评论区块的样例，保留渲染所需的父子关系。</summary>
    private static IEnumerable<BookSample> StructureSamples(IStringLocalizer translator)
    {
        var heading = Text("Examples.SectionHeading");
        var paragraph = BlockTree.Paragraph(Text("Examples.WriteYourFirstParagraphHereParagraphsAreTheBasicBuilding"));
        var accordion = Node("core/accordion", null,
            Node("core/accordion-item", new JsonObject { ["openByDefault"] = true },
                Node("core/accordion-heading", new JsonObject { ["title"] = heading }),
                Node("core/accordion-panel", null, paragraph)));
        yield return new("core/accordion", accordion, ".wp-block-accordion");
        yield return new("core/accordion-item", accordion, ".wp-block-accordion-item");
        yield return new("core/accordion-heading", accordion, ".wp-block-accordion-heading");
        yield return new("core/accordion-panel", accordion, ".wp-block-accordion-panel");

        var firstPanel = Node("core/tab-panel", new JsonObject { ["label"] = translator["Examples.SectionHeading"].Value }, paragraph);
        var secondPanel = Node("core/tab-panel", new JsonObject { ["label"] = translator["Examples.ListTheMainPoints"].Value },
            Node("core/list", null,
                ListItem(translator["Examples.OneItemPerLine"].Value),
                ListItem(translator["Examples.TheOrderCanBeChanged"].Value)));
        var tabs = Tabs(firstPanel, secondPanel);
        var singleTab = Tabs(firstPanel);
        yield return new("core/tabs", tabs, ".wp-block-tabs");
        yield return new("core/tab-list", tabs, ".wp-block-tab-list");
        yield return new("core/tab-panels", singleTab, ".wp-block-tab-panels");
        yield return new("core/tab-panel", singleTab, ".wp-block-tab-panel");
        yield return new("core/spacer", Node("core/spacer"), ".np-block-spacer");

        var navigation = Node("core/navigation", new JsonObject { ["overlayMenu"] = "never", ["submenuVisibility"] = "always" },
            Node("core/navigation-submenu", new JsonObject { ["label"] = Text("Navigation.Menu"), ["url"] = "/" },
                Node("core/navigation-link", new JsonObject { ["label"] = Text("ThemeDesign.Home"), ["url"] = "/" }),
                Node("core/navigation-link", new JsonObject { ["label"] = Text("Common.Search"), ["url"] = "/search" })));
        yield return new("core/navigation-submenu", navigation, ".np-navigation-submenu");
        yield return new("core/home-link", Node("core/navigation", new JsonObject { ["overlayMenu"] = "never" },
            Node("core/home-link", new JsonObject { ["label"] = Text("HomeLink.Title") })), ".np-block-home-link");
        yield return new("core/navigation-overlay-close",
            Node("core/navigation-overlay-close", new JsonObject { ["displayMode"] = "both" }), ".np-navigation__custom-close");

        // 使用渲染器内置的预览评论，让没有文章或评论的新站也能展示样例。
        var commentTemplate = Node("core/comment-template", null, Node("core/comment-author-name"), Node("core/comment-content"));
        yield return new("core/comments", Node("core/comments", null,
            Node("core/comments-title", new JsonObject { ["anchor"] = "style-book-comments-title" }), commentTemplate), ".wp-block-comments");
        yield return new("core/comment-template", Node("core/comments", null, commentTemplate), ".wp-block-comment-template");
        yield return new("core/comments-title", Node("core/comments", null, Node("core/comments-title")), ".wp-block-comments-title");
        foreach (var slug in new[] { "comment-author-name", "comment-content", "comment-date", "comment-edit-link", "comment-reply-link" })
        {
            var type = "core/" + slug;
            var tree = Node("core/comments", null, Node("core/comment-template", null, Node(type)));
            yield return new(type, tree, ".wp-block-" + slug);
        }

        var previous = Node("core/comments-pagination-previous");
        var numbers = Node("core/comments-pagination-numbers");
        var next = Node("core/comments-pagination-next");
        yield return new("core/comments-pagination", Pagination(previous, numbers, next), ".wp-block-comments-pagination");
        yield return new(previous.Type, Pagination(previous), ".wp-block-comments-pagination-previous");
        yield return new(numbers.Type, Pagination(numbers), ".wp-block-comments-pagination-numbers");
        yield return new(next.Type, Pagination(next), ".wp-block-comments-pagination-next");
        yield return new("core/post-comments-form", Node("core/post-comments-form"), ".np-post-comments-form", WithPost: true);

        string Text(string key) => WebUtility.HtmlEncode(translator[key].Value);

        static Block Tabs(params Block[] panels) => Node("core/tabs", null,
            Node("core/tab-list", new JsonObject
            {
                ["tabs"] = new JsonArray(panels.Select(panel => new JsonObject
                {
                    ["label"] = WebUtility.HtmlEncode(panel.GetString("label")),
                }).ToArray()),
            }),
            Node("core/tab-panels", null, panels));

        static Block Pagination(params Block[] children) =>
            Node("core/comments", null, Node("core/comments-pagination", null, children));
    }
}
