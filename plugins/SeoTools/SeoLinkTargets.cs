using System.Globalization;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Plugins.SeoTools;

/// <summary>正文中的同站链接总数和用于反查的地址。</summary>
internal sealed record SeoLinkScan(int Outgoing, IReadOnlyList<SeoLinkAnchor> Anchors);

/// <summary>一个规范化站内地址、它当前指向的内容和正文中的出现次数。</summary>
internal sealed record SeoLinkAnchor(string Address, long? TargetId, int Count);

/// <summary>扫描匿名正文，以站点固定链接和内置旧别名识别同站目标。</summary>
internal sealed class SeoLinkTargets(IServiceScopeFactory scopes, ISiteInfo site, ISiteOptions options, IPermalinkRouter router,
    IContentStore contents, IContentTypeRegistry types)
{
    private static readonly string[] RouteKeys = ["attachment_id", "p", "page_id", "page", "paged", "s", "q",
        "post_type", "post_format", "m", "year", "monthnum", "day", "w"];

    /// <summary>读取已发布公开正文中的站内锚点，按出现次数累加。</summary>
    public async Task<SeoLinkScan> ScanAsync(Content source, CancellationToken cancellationToken)
    {
        if (!IsPublicContent(source))
            return new SeoLinkScan(0, []);

        var reading = await options.ReadingAsync(cancellationToken);
        var path = SourcePath(source, reading);
        if (path is null)
            return new SeoLinkScan(0, []);

        var snapshot = site.Current;
        var siteUrl = new Uri(snapshot.Url);
        var sourceUrl = new Uri(snapshot.Absolute(path));
        var counts = await ReadInIsolationAsync(source, sourceUrl, siteUrl, snapshot.Locale, cancellationToken);

        var anchors = new List<SeoLinkAnchor>(counts.Count);
        foreach (var (address, count) in counts)
        {
            var target = await ResolveAsync(address, reading, cancellationToken);
            if (target != source.Id)
                anchors.Add(new SeoLinkAnchor(address, target, count));
        }

        return new SeoLinkScan(anchors.Sum(static anchor => anchor.Count), anchors);
    }

    /// <summary>以匿名站点路由解析规范相对地址，未匹配公开被管理内容时返回空值。</summary>
    public async Task<long?> ResolveAsync(string address, CancellationToken cancellationToken)
    {
        var reading = await options.ReadingAsync(cancellationToken);
        return await ResolveAsync(address, reading, cancellationToken);
    }

    /// <summary>列出当前公开单篇地址、有效短地址和原生正文分页地址。</summary>
    public async Task<IReadOnlyList<string>> AddressesAsync(Content source, CancellationToken cancellationToken)
    {
        if (!IsPublicContent(source))
            return [];

        var reading = await options.ReadingAsync(cancellationToken);
        var path = SourcePath(source, reading);
        if (path is null)
            return [];

        var addresses = new HashSet<string>(StringComparer.Ordinal);
        var maxPage = BlockContentPagination.CountPages(source.Body);
        if (router.PermalinkFor(source) is { } permalink)
            AddAddresses(addresses, permalink, maxPage);
        if (IsStaticFront(source, reading))
        {
            AddAddresses(addresses, path, maxPage);
            for (var page = 2; page <= maxPage; page++)
                addresses.Add(QueryHelpers.AddQueryString(path, "paged", page.ToString(CultureInfo.InvariantCulture)));
        }

        var shortAddress = source.Type switch
        {
            "page" => "/?page_id=" + source.Id.ToString(CultureInfo.InvariantCulture),
            "post" => "/?p=" + source.Id.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
        if (shortAddress is not null)
        {
            var route = Match(shortAddress);
            if (route.Kind == RouteKind.Singular && route.ContentId == source.Id && route.Types.Contains(source.Type, StringComparer.Ordinal))
                AddAddresses(addresses, shortAddress, maxPage);
        }

        return [.. addresses];
    }

    private Task<Dictionary<string, int>> ReadInIsolationAsync(Content source, Uri sourceUrl, Uri siteUrl, string locale,
        CancellationToken cancellationToken)
    {
        // 防止后台编辑请求的身份、特征和请求资源流入正文渲染。
        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(() => ReadAnchorsAsync(source, sourceUrl, siteUrl, locale, cancellationToken), cancellationToken);
        using (ExecutionContext.SuppressFlow())
            return Task.Run(() => ReadAnchorsAsync(source, sourceUrl, siteUrl, locale, cancellationToken), cancellationToken);
    }

    private async Task<Dictionary<string, int>> ReadAnchorsAsync(Content source, Uri sourceUrl, Uri siteUrl, string locale,
        CancellationToken cancellationToken)
    {
        var culture = CultureInfo.GetCultureInfo(locale);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;

        var pathBase = siteUrl.AbsolutePath.TrimEnd('/');
        var sourcePath = PathString.FromUriComponent(sourceUrl.AbsolutePath[pathBase.Length..]);
        var parser = new HtmlParser();
        var anchors = new Dictionary<string, int>(StringComparer.Ordinal);
        var context = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [BlockContextKeys.ContentId] = source.Id,
            [BlockContextKeys.ContentType] = source.Type,
            [BlockContextKeys.ContentRef] = source.Ref,
            [BlockContextKeys.Content] = source,
        };
        var renderOptions = new BlockRenderOptions { Context = context, HookAnchor = BlockHookAnchors.PostContent };
        var maxPage = BlockContentPagination.CountPages(source.Body);
        for (var page = 1; page <= maxPage; page++)
        {
            var pageUrl = page == 1 ? sourceUrl : new Uri(QueryHelpers.AddQueryString(sourceUrl.AbsoluteUri, "page",
                page.ToString(CultureInfo.InvariantCulture)));
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var http = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken };
            http.Request.Method = HttpMethods.Get;
            http.Request.Scheme = sourceUrl.Scheme;
            http.Request.Host = HostString.FromUriComponent(sourceUrl);
            http.Request.PathBase = PathString.FromUriComponent(pathBase);
            http.Request.Path = sourcePath;
            http.Request.QueryString = QueryString.FromUriComponent(pageUrl.Query);

            var accessor = services.GetRequiredService<IHttpContextAccessor>();
            accessor.HttpContext = http;
            try
            {
                var body = BodyPage(source.Body, page);
                var output = await services.GetRequiredService<IBlockRenderer>().RenderDocumentAsync(body, renderOptions, cancellationToken);
                var html = new Html(output.Html.Value.Replace("]]>", "]]&gt;", StringComparison.Ordinal));
                html = services.GetRequiredService<IHooks>().Apply(ContentHooks.Body.For(source.Type), html, source.Ref);
                using var document = await parser.ParseDocumentAsync(html.Value, cancellationToken);
                foreach (var element in document.QuerySelectorAll("a[href]"))
                {
                    if (element.Closest("nav.page-links, template, noscript, [hidden], [aria-hidden=true]") is not null
                        || Normalize(pageUrl, siteUrl, element.GetAttribute("href")) is not { } address)
                    {
                        continue;
                    }
                    anchors[address] = anchors.GetValueOrDefault(address) + 1;
                }
            }
            finally
            {
                accessor.HttpContext = null;
            }
        }

        return anchors;
    }

    private static BlockTree BodyPage(BlockTree body, int page)
    {
        var selected = BlockContentPagination.GetPage(body, page);
        // 正文自己分好页，避免缺少宿主前台主查询时由区块管线再投影为摘要。
        var more = selected.Blocks.ToList().FindIndex(static block => block.Type == "core/more");
        if (more >= 0)
        {
            var start = page == 1 && body.Blocks.Any(static block => block.Type == "core/more" && block.GetBoolean("noTeaser") == true)
                ? more + 1 : 0;
            selected.Blocks = [.. selected.Blocks.Skip(start).Where(static block => block.Type != "core/more")];
        }

        return selected;
    }

    private async Task<long?> ResolveAsync(string address, ReadingSettings reading, CancellationToken cancellationToken)
    {
        if (!address.StartsWith('/') || address.StartsWith("//", StringComparison.Ordinal))
            return null;

        var route = Match(address);
        if (route.Kind == RouteKind.FrontPage && reading.FrontPage == FrontPageMode.Page && reading.FrontPageId is { } frontId)
        {
            // 静态首页正文页码超界时，前台也会重定向到该页首页。
            var front = await contents.GetAsync(frontId, cancellationToken);
            return front is { Type: "page" } && IsPublicContent(front) ? front.Id : null;
        }

        if (route.Kind != RouteKind.Singular || !route.Types.Any(IsManagedType))
            return null;

        var resolved = await contents.QueryAsync(ContentQuery.FromRoute(route) with { NoCache = true }, cancellationToken);
        if (resolved.Items.Count > 0)
        {
            var direct = resolved.Items[0];
            if (!IsPublicContent(direct) || IsPostsPage(direct, reading))
                return null;

            // 静态首页的旧单篇地址页码超界时，原生前台仍重定向到首页。
            return route.Page <= BlockContentPagination.CountPages(direct.Body) || IsStaticFront(direct, reading) ? direct.Id : null;
        }

        if (route.Slug is null)
            return null;
        var previous = await contents.FindBySlugHistoryAsync(route.Types, route.Slug, cancellationToken);
        return previous is not null && IsPublicContent(previous) && !IsPostsPage(previous, reading)
            && (route.ContentId is null || route.ContentId == previous.Id) ? previous.Id : null;
    }

    private RouteValues Match(string address)
    {
        var end = address.IndexOf('?', StringComparison.Ordinal);
        var escapedPath = end < 0 ? address : address[..end];
        return router.Match(PathString.FromUriComponent(escapedPath), new QueryCollection(ParseQuery(address)));
    }

    private static Dictionary<string, StringValues> ParseQuery(string address)
    {
        var end = address.IndexOf('?', StringComparison.Ordinal);
        return QueryHelpers.ParseQuery(end < 0 ? "" : address[end..]);
    }

    private bool IsPublicContent(Content content) => content is { Id: > 0, IsPublished: true, IsProtected: false } && IsManagedType(content.Type);

    private bool IsManagedType(string type) => types.Find(type) is { } definition && SeoToolsPlugin.IsManagedType(definition);

    private string? SourcePath(Content source, ReadingSettings reading) => IsStaticFront(source, reading) ? "/"
        : IsPostsPage(source, reading) ? null : router.PermalinkFor(source);

    private static bool IsStaticFront(Content content, ReadingSettings reading) =>
        content.Type == "page" && reading.FrontPage == FrontPageMode.Page && reading.FrontPageId == content.Id;

    private static bool IsPostsPage(Content content, ReadingSettings reading) =>
        content.Type == "page" && reading.FrontPage == FrontPageMode.Page && reading.PostsPageId == content.Id;

    private static void AddAddresses(HashSet<string> addresses, string path, int maxPage)
    {
        var separator = path.IndexOf('?', StringComparison.Ordinal);
        var basePath = separator < 0 ? path : path[..separator];
        basePath = basePath.TrimEnd('/');
        var query = separator < 0 ? "" : path[separator..];
        var address = (basePath.Length == 0 ? "/" : basePath) + query;
        addresses.Add(address);
        for (var page = 2; page <= maxPage; page++)
        {
            var number = page.ToString(CultureInfo.InvariantCulture);
            addresses.Add(QueryHelpers.AddQueryString(address, "page", number));
            if (query.Length == 0)
                addresses.Add(basePath + "/page/" + number);
        }
    }

    private static string? Normalize(Uri source, Uri siteUrl, string? href)
    {
        if (href?.Trim() is not { Length: > 0 } link || link.StartsWith('#') || link.Contains('\\', StringComparison.Ordinal)
            || link.Any(char.IsControl) || HasInvalidEscape(link) || !Uri.TryCreate(source, link, out var absolute) || absolute.Scheme is not ("http" or "https")
            || absolute.UserInfo.Length != 0 || !string.Equals(absolute.IdnHost, siteUrl.IdnHost, StringComparison.OrdinalIgnoreCase)
            || (absolute.Port != siteUrl.Port && !(absolute.IsDefaultPort && siteUrl.IsDefaultPort)))
        {
            return null;
        }

        var basePath = siteUrl.AbsolutePath.TrimEnd('/');
        var path = absolute.AbsolutePath.TrimEnd('/');
        if (basePath.Length != 0 && !string.Equals(path, basePath, StringComparison.Ordinal)
            && !path.StartsWith(basePath + "/", StringComparison.Ordinal))
        {
            return null;
        }

        path = path[basePath.Length..];
        if (path.Length == 0)
            path = "/";
        var parsed = QueryHelpers.ParseQuery(absolute.Query);
        return path + QueryString.Create(RouteKeys.Where(parsed.ContainsKey)
            .SelectMany(key => parsed[key].Select(value => new KeyValuePair<string, string?>(key, value)))).Value;
    }

    private static bool HasInvalidEscape(string url)
    {
        for (var index = url.IndexOf('%', StringComparison.Ordinal); index >= 0; index = url.IndexOf('%', index + 3))
        {
            if (!Uri.IsHexEncoding(url, index))
                return true;
        }
        return false;
    }
}
