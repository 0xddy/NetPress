using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Rendering;
using NetPress.Routing;

namespace NetPress.Theming;

/// <summary>
/// 阶段 2 第 3 周的占位渲染器：没有模板层级与主题，只把请求上下文写成最简 HTML——单页输出标题（经 <c>Content.Title</c>）
/// 与正文（区块渲染后经 <c>Content.Body</c>），列表页输出链接列表与分页，404 输出提示。第 4 周由 Liquid 渲染器取代。
/// </summary>
public sealed class PlaceholderPageRenderer : IPageRenderer
{
    private readonly IHooks _hooks;
    private readonly IBlockRenderer _blocks;
    private readonly IPermalinkRouter _router;

    /// <summary>创建渲染器。</summary>
    /// <param name="hooks">钩子。</param>
    /// <param name="blocks">区块渲染器。</param>
    /// <param name="router">固定链接路由器。</param>
    public PlaceholderPageRenderer(IHooks hooks, IBlockRenderer blocks, IPermalinkRouter router)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(router);
        _hooks = hooks;
        _blocks = blocks;
        _router = router;
    }

    /// <inheritdoc />
    public Task RenderAsync(HttpContext http, IRequestContext request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(request);
        var html = new StringBuilder(2048);
        string title;
        if (request.Is404)
        {
            title = "未找到";
            html.Append("<h1>未找到</h1>\n<p>这个地址没有内容。</p>\n");
        }
        else if (request.Content is { } content)
        {
            title = _hooks.Apply(ContentHooks.Title.For(content.Type), content.Title, content.Ref);
            var body = _hooks.Apply(ContentHooks.Body.For(content.Type), _blocks.Render(content.Body), content.Ref);
            html.Append("<article>\n<h1>").Append(WebUtility.HtmlEncode(title)).Append("</h1>\n");
            if (content.PublishedAt is { } published)
            {
                html.Append("<p class=\"meta\"><time datetime=\"").Append(published.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)).Append("\">")
                    .Append(published.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append("</time></p>\n");
            }

            html.Append(body.Value).Append("</article>\n");
        }
        else
        {
            title = request.Route.Kind switch
            {
                RouteKind.Search => $"搜索：{request.Route.Search}",
                RouteKind.Archive => request.Route.Type ?? "归档",
                _ => "首页",
            };
            html.Append("<h1>").Append(WebUtility.HtmlEncode(title)).Append("</h1>\n<ul class=\"contents\">\n");
            foreach (var item in request.Contents.Items)
            {
                var itemTitle = _hooks.Apply(ContentHooks.Title.For(item.Type), item.Title, item.Ref);
                var url = _router.PermalinkFor(item) ?? "#";
                html.Append("<li><a href=\"").Append(WebUtility.HtmlEncode(url)).Append("\">").Append(WebUtility.HtmlEncode(itemTitle)).Append("</a>");
                if (!string.IsNullOrEmpty(item.Excerpt))
                {
                    html.Append(" <span class=\"excerpt\">").Append(WebUtility.HtmlEncode(_hooks.Apply(ContentHooks.Excerpt.For(item.Type), item.Excerpt, item.Ref))).Append("</span>");
                }

                html.Append("</li>\n");
            }

            html.Append("</ul>\n");
            AppendPagination(html, request);
        }

        http.Response.StatusCode = request.Is404 ? StatusCodes.Status404NotFound : StatusCodes.Status200OK;
        http.Response.ContentType = "text/html; charset=utf-8";
        var document = $"<!doctype html>\n<html lang=\"zh-CN\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>{WebUtility.HtmlEncode(title)}</title>\n</head>\n<body>\n<main>\n{html}</main>\n</body>\n</html>\n";
        return http.Response.WriteAsync(document, cancellationToken);
    }

    private void AppendPagination(StringBuilder html, IRequestContext request)
    {
        var page = request.Contents;
        if (page.TotalPages <= 1)
        {
            return;
        }

        html.Append("<nav class=\"pagination\">");
        if (page.HasPrevious)
        {
            html.Append("<a rel=\"prev\" href=\"").Append(WebUtility.HtmlEncode(PageUrl(request, page.Page - 1))).Append("\">上一页</a> ");
        }

        html.Append("<span>第 ").Append(page.Page.ToString(CultureInfo.InvariantCulture)).Append(" / ").Append(page.TotalPages.ToString(CultureInfo.InvariantCulture)).Append(" 页</span>");
        if (page.HasNext)
        {
            html.Append(" <a rel=\"next\" href=\"").Append(WebUtility.HtmlEncode(PageUrl(request, page.Page + 1))).Append("\">下一页</a>");
        }

        html.Append("</nav>\n");
    }

    private string PageUrl(IRequestContext request, int page)
    {
        var route = request.Route;
        return route.Kind switch
        {
            RouteKind.Archive when route.Type is { } type => _router.ArchiveFor(type, page) ?? "/",
            RouteKind.Search => string.Create(CultureInfo.InvariantCulture, $"/search/page/{page}?q={Uri.EscapeDataString(route.Search ?? "")}"),
            _ => _router.FrontPage(page),
        };
    }
}
