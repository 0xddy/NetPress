using System.Globalization;
using System.Text;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using NetPress.Contents;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>本循环的分页结果和地址；每个循环覆盖上下文，嵌套时不借用父循环的状态。</summary>
internal sealed record QueryPaginationState(ContentPage Result, Func<int, string> Url, int Maximum = 0, bool WordPress = false)
{
    internal const string ContextKey = "netpress.queryPagination";

    internal int TotalPages => Maximum > 0 ? Math.Min(Maximum, Result.TotalPages) : Result.TotalPages;

    internal static QueryPaginationState? From(BlockRenderContext context)
        => context.Context.GetValueOrDefault(ContextKey) as QueryPaginationState;

    internal static bool IsPatternThumbnail(BlockRenderContext context)
        => context.Options.Preview && context.Context.GetValueOrDefault(BlockContextKeys.PatternThumbnail) is true;

    internal static string InstanceKey(BlockRenderContext context)
    {
        var path = context.Context.GetValueOrDefault(CoreBlockRenderer.RenderPathKey) as string ?? "0";
        var id = string.IsNullOrEmpty(context.Block.Id) ? path : context.Block.Id + "-" + path;
        var content = PostData.ContentId(context.Context)?.ToString(CultureInfo.InvariantCulture) ?? "0";
        return "query-" + content + "-" + id + "-page";
    }

    internal static string? WordPressKey(Block block)
    {
        if (!WordPressQueryPagination.UsesWordPressPagination(block))
        {
            return null;
        }

        return WordPressQueryPagination.SavedId(block) is { } id
            ? "query-" + id.ToString(CultureInfo.InvariantCulture) + "-page"
            : "query-page";
    }

    internal static int RequestedPage(BlockRenderContext context, string parameter, string instance)
    {
        if (context.Options.Preview)
            return context.Context.GetValueOrDefault(BlockContextKeys.QueryPreviewPage) is int previewPage and > 0 ? previewPage : 1;
        var query = Http(context)?.Query;
        var value = query?.TryGetValue(parameter, out var canonical) == true ? canonical : query?[instance];
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page > 0 ? page : 1;
    }

    internal static QueryPaginationState Independent(BlockRenderContext context, ContentPage result, string parameter, string instance, int maximum)
    {
        var http = Http(context);
        var path = http is null ? "/" : (http.PathBase + http.Path).ToString();
        var wordpress = parameter != instance;
        var query = http?.Query.Where(pair => !string.Equals(pair.Key, parameter, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(pair.Key, instance, StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
        return new(result, page => context.Options.Preview ? "#" : path + QueryString.Create(page > 1 || wordpress
            ? [.. query, new KeyValuePair<string, StringValues>(parameter, page.ToString(CultureInfo.InvariantCulture))]
            : query), maximum, wordpress);
    }

    internal static QueryPaginationState Inherited(BlockRenderContext context, IRequestContext request)
    {
        var router = context.Services.GetRequiredService<IPermalinkRouter>();
        var http = Http(context);
        var query = http?.Query ?? QueryCollection.Empty;
        return new(request.Contents, page =>
        {
            if (context.Options.Preview)
            {
                return "#";
            }

            var target = router.PageFor(request.Route, page);
            var separator = target.IndexOf('?', StringComparison.Ordinal);
            var path = separator < 0 ? target : target[..separator];
            var values = new Dictionary<string, StringValues>(query, StringComparer.OrdinalIgnoreCase);
            // 目标路由决定最终页码表示，移除已消费的旧 paged 参数避免拼出 /page/3?paged=2。
            values.Remove("paged");
            if (request.IsSearch)
            {
                // 搜索分页链接使用标准路径和 q；旧的 s 参数由目标路径替代。
                values.Remove("s");
            }
            if (separator >= 0)
            {
                foreach (var pair in QueryHelpers.ParseQuery(target[separator..]))
                {
                    values[pair.Key] = pair.Value;
                }
            }

            return (http?.PathBase.Value ?? "") + path + QueryString.Create(values);
        });
    }

    private static HttpRequest? Http(BlockRenderContext context) => context.Services.GetService<IHttpContextAccessor>()?.HttpContext?.Request;
}

/// <summary>分页容器：将箭头与标签选项传给上一页、下一页。</summary>
public sealed class QueryPaginationBlock : BlockRenderer
{
    internal const string ArrowKey = "netpress.paginationArrow";
    internal const string ShowLabelKey = "netpress.paginationShowLabel";

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Options.UseTemplateExamples && !QueryPaginationState.IsPatternThumbnail(context) &&
            QueryPaginationState.From(context) is not { TotalPages: > 1 })
        {
            return Html.Empty;
        }

        var arrow = context.Block.GetString("paginationArrow");
        var showLabel = context.Block.GetBoolean("showLabel", true);
        var children = await context.RenderChildrenAsync(new Dictionary<string, object?>
        {
            [ArrowKey] = arrow,
            [ShowLabelKey] = showLabel,
        }).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(children.Value))
        {
            return Html.Empty;
        }

        var translator = PostData.Translator(context.Services);
        return new Html($"<nav{context.Wrapper("np-query-pagination")} aria-label=\"{Html.Escape(translator["Querypagination.Pagination"].Value)}\">{children.Value}</nav>\n");
    }
}

/// <summary>上一页或下一页链接，标签为保存时清洗后的行内富文本。</summary>
public sealed class QueryPaginationLinkBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var previous = context.Block.Type == "core/query-pagination-previous";
        var thumbnail = context.Options.UseTemplateExamples || QueryPaginationState.IsPatternThumbnail(context);
        string destination;
        if (thumbnail)
        {
            destination = " aria-hidden=\"true\"";
        }
        else
        {
            if (QueryPaginationState.From(context) is not { } state || state.TotalPages < 2 ||
                (previous ? !state.Result.HasPrevious || state.WordPress && state.Result.Page > state.TotalPages : state.Result.Page >= state.TotalPages))
            {
                return new(Html.Empty);
            }

            var number = previous ? Math.Min(state.Result.Page - 1, state.TotalPages) : state.Result.Page + 1;
            destination = $" href=\"{Html.Escape(state.Url(number))}\" rel=\"{(previous ? "prev" : "next")}\"";
        }

        var labelKey = previous ? "Querypagination.PreviousPage" : "Querypagination.NextPage";
        var text = context.Block.GetString("label");
        if (!thumbnail && string.IsNullOrEmpty(text))
        {
            text = Html.Escape(PostData.Translator(context.Services)[labelKey].Value);
        }

        var arrowType = context.Context.GetValueOrDefault(QueryPaginationBlock.ArrowKey) as string;
        var arrow = arrowType switch { "arrow" => previous ? "←" : "→", "chevron" => previous ? "«" : "»", _ => "" };
        var showLabel = context.Context.GetValueOrDefault(QueryPaginationBlock.ShowLabelKey) is not false || arrow.Length == 0;
        var arrowHtml = arrow.Length == 0 ? "" : $"<span class=\"np-query-pagination__arrow\" aria-hidden=\"true\">{arrow}</span>";
        var labelHtml = showLabel ? $"<span class=\"np-query-pagination__label\">{text}</span>" : "";
        if (thumbnail && showLabel && string.IsNullOrEmpty(text))
        {
            // 编辑态空标签占一个行盒，缩略图中不显示提示文案。
            labelHtml = """<span class="np-query-pagination__label" style="min-height:1lh"></span>""";
        }
        if (!thumbnail && !showLabel)
        {
            // 旧标签可含行内格式，链接的可访问名称只取文本。
            using var label = new HtmlParser().ParseDocument(text ?? "");
            var name = label.Body?.TextContent;
            if (string.IsNullOrWhiteSpace(name))
                name = PostData.Translator(context.Services)[labelKey].Value;
            destination += $" aria-label=\"{Html.Escape(name)}\"";
        }
        var kind = previous ? "previous" : "next";
        return new(new Html($"<a{context.Wrapper("np-query-pagination-" + kind)}{destination}>{(previous ? arrowHtml + labelHtml : labelHtml + arrowHtml)}</a>\n"));
    }
}

/// <summary>带当前页和省略号的页码导航。</summary>
public sealed class QueryPaginationNumbersBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var midSize = Math.Clamp(context.Block.GetInt32("midSize", 2), 0, 5);
        if (context.Options.UseTemplateExamples)
            return new(Example(context, midSize));
        if (QueryPaginationState.From(context) is not { TotalPages: > 1 } state)
        {
            return new(Html.Empty);
        }

        var result = state.Result;
        var current = Math.Clamp(result.Page, 1, state.TotalPages);
        var pages = new SortedSet<int> { 1, state.TotalPages };
        for (var page = Math.Max(1L, (long)current - midSize); page <= Math.Min(state.TotalPages, (long)current + midSize); page++)
        {
            pages.Add((int)page);
        }

        var html = new StringBuilder("<div" + context.Wrapper("np-query-pagination-numbers") + ">");
        var last = 0;
        foreach (var page in pages)
        {
            if (last > 0 && page - last > 1)
            {
                html.Append("<span class=\"page-numbers dots\">…</span>\n");
            }

            var text = page.ToString(CultureInfo.InvariantCulture);
            if (page == result.Page)
            {
                html.Append("<span class=\"page-numbers current\" aria-current=\"page\">").Append(text).Append("</span>\n");
            }
            else
            {
                html.Append("<a class=\"page-numbers\" href=\"").Append(Html.Escape(state.Url(page))).Append("\">").Append(text).Append("</a>\n");
            }

            last = page;
        }

        return new(new Html(html.Append("</div>\n").ToString()));
    }

    private static Html Example(BlockRenderContext context, int midSize)
    {
        var html = new StringBuilder("<div").Append(context.Wrapper("np-query-pagination-numbers")).Append('>');
        for (var page = 1; page <= midSize * 2 + 1; page++)
        {
            var opening = page == midSize + 1 ? "<span class=\"page-numbers current\" aria-current=\"page\">" : "<span class=\"page-numbers\">";
            html.Append(opening).Append(page.ToString(CultureInfo.InvariantCulture)).Append("</span>\n");
        }
        return new Html(html.Append("<span class=\"page-numbers dots\">...</span>\n<span class=\"page-numbers\">")
            .Append((midSize * 2 + 3).ToString(CultureInfo.InvariantCulture)).Append("</span></div>\n").ToString());
    }
}

/// <summary>仅在本循环没有结果时渲染子区块。</summary>
public sealed class QueryNoResultsBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Options.UseTemplateExamples && QueryPaginationState.From(context) is not { Result.Items.Count: 0 })
        {
            return Html.Empty;
        }

        var children = await context.RenderChildrenAsync().ConfigureAwait(false);
        return new Html($"<div{context.Wrapper("np-query-no-results")}>{children.Value}</div>\n");
    }
}
