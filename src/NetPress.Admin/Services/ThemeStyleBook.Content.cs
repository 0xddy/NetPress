using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;

namespace NetPress.Admin.Services;

internal static partial class ThemeStyleBook
{
    /// <summary>使用当前站点的标识、文章和术语构造主题区块样例。</summary>
    private static IEnumerable<BookSample> ContentSamples(IStringLocalizer translator)
    {
        yield return new("core/site-logo", Node("core/site-logo"), ".np-site-logo");
        yield return new("core/site-title", Node("core/site-title"), ".np-site-title");
        yield return new("core/site-tagline", Node("core/site-tagline"), ".np-site-tagline");
        yield return Post("core/avatar", ".np-block-avatar", new JsonObject { ["size"] = 48 });
        yield return Post("core/post-content", ".np-post-content");
        yield return Post("core/post-title", ".np-post-title", new JsonObject { ["level"] = 2, ["isLink"] = true });
        yield return Post("core/post-date", ".np-post-date");
        yield return Post("core/post-excerpt", ".np-post-excerpt");
        yield return Post("core/post-featured-image", ".np-post-featured-image", new JsonObject { ["size"] = "medium" });
        yield return Post("core/read-more", ".np-block-read-more");
        yield return Post("core/post-author", ".np-post-author", new JsonObject { ["showAvatar"] = true, ["showBio"] = true });
        yield return Post("core/post-author-name", ".np-post-author-name", new JsonObject { ["isLink"] = true });
        yield return Post("core/post-author-biography", ".np-post-author-biography");
        yield return Post("core/post-comments-count", ".np-post-comments-count");
        yield return Post("core/post-comments-link", ".np-post-comments-link");
        yield return Post("core/post-terms", ".np-post-terms", new JsonObject { ["term"] = "category" });
        yield return Post("core/post-navigation-link", ".np-block-post-navigation-link", new JsonObject { ["type"] = "previous", ["arrow"] = "arrow" });
        yield return Post("core/post-time-to-read", ".np-post-time-to-read");
        yield return new("core/post-template", Node("core/query", new JsonObject { ["perPage"] = 2 },
            Node("core/post-template", null,
                Node("core/post-title", new JsonObject { ["level"] = 3, ["isLink"] = true }))), ".np-post-template");

        yield return new("core/query-title", Node("core/query-title", new JsonObject { ["type"] = "archive", ["level"] = 3 }), ".np-block-query-title");
        yield return new("core/query-pagination-previous", Pagination("core/query-pagination-previous"), ".np-query-pagination-previous", PreviewPage: 2);
        yield return new("core/query-pagination-numbers", Pagination("core/query-pagination-numbers"), ".np-query-pagination-numbers");
        yield return new("core/query-pagination-next", Pagination("core/query-pagination-next"), ".np-query-pagination-next");
        yield return new("core/query-total", Query(Node("core/query-total")), ".np-block-query-total");
        // 跳过查询可返回的所有文章，让区块按真实的空结果呈现。
        yield return new("core/query-no-results", Node("core/query", new JsonObject { ["perPage"] = 1, ["offset"] = int.MaxValue },
            Node("core/query-no-results", null, BlockTree.Paragraph(WebUtility.HtmlEncode(translator["LatestPosts.NoPosts"].Value)))),
            ".np-query-no-results");

        yield return new("core/term-template", Terms(2,
            Node("core/term-name", new JsonObject { ["isLink"] = true })), ".np-term-template");
        yield return new("core/term-name", Terms(1,
            Node("core/term-name", new JsonObject { ["isLink"] = true })), ".np-term-name");
        yield return new("core/term-count", Terms(1, Node("core/term-count")), ".np-term-count");
        // 描述排序将有描述的分类放在前面，保留真实站点数据。
        yield return new("core/term-description", Node("core/terms-query", new JsonObject
        {
            ["termQuery"] = new JsonObject
            {
                ["perPage"] = 1,
                ["hideEmpty"] = false,
                ["showNested"] = true,
                ["orderBy"] = "description",
                ["order"] = "desc",
            },
        }, Node("core/term-template", null, Node("core/term-description"))), ".np-term-description",
            EmptyLabel: translator["TermsQuery.DescriptionPlaceholder"].Value);

        yield return new("core/loginout", Node("core/loginout"), ".np-block-loginout");
        yield return Post("core/breadcrumbs", ".np-block-breadcrumbs");

        static BookSample Post(string type, string target, JsonObject? attrs = null) =>
            new(type, Node(type, attrs), target, WithPost: true);

        static Block Pagination(string type) =>
            Query(Node("core/query-pagination", new JsonObject { ["paginationArrow"] = "arrow" }, Node(type)));

        static Block Terms(int count, Block child) =>
            Node("core/terms-query", new JsonObject
            {
                ["termQuery"] = new JsonObject { ["perPage"] = count, ["hideEmpty"] = false },
            }, Node("core/term-template", null, child));
    }
}
