using System.Globalization;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Rendering;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Routing;

/// <summary>用当前主题的公开页面渲染器获取正文和模板实际输出的图片。</summary>
internal sealed class ContentImageRenderer(IServiceScopeFactory scopes) : IContentImageRenderer
{
    public ValueTask<ContentImageOutput> RenderAsync(Content content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        // 请求访问器使用 AsyncLocal。隔离访客的匿名身份、请求作用域和主题资源队列。
        if (ExecutionContext.IsFlowSuppressed())
            return new(Task.Run(() => CaptureAsync(content, cancellationToken), cancellationToken));
        using (ExecutionContext.SuppressFlow())
        {
            return new(Task.Run(() => CaptureAsync(content, cancellationToken), cancellationToken));
        }
    }

    private async Task<ContentImageOutput> CaptureAsync(Content content, CancellationToken cancellationToken)
    {
        await using var setup = scopes.CreateAsyncScope();
        var site = setup.ServiceProvider.GetRequiredService<ISiteInfo>().Current;
        var router = setup.ServiceProvider.GetRequiredService<IPermalinkRouter>();
        var reading = await setup.ServiceProvider.GetRequiredService<ISiteOptions>().ReadingAsync(cancellationToken);
        var staticPage = content.Type == "page" && content.Id > 0 && reading.FrontPage == FrontPageMode.Page;
        if (staticPage && reading.PostsPageId == content.Id)
            return new ContentImageOutput([], [CacheTags.Content(content.Id)]);

        var staticFront = staticPage && reading.FrontPageId == content.Id;
        var permalink = staticFront ? "/" : router.PermalinkFor(content) ?? "/";
        var url = new Uri(site.Absolute(permalink));
        var pages = BlockContentPagination.CountPages(content.Body);
        var culture = CultureInfo.GetCultureInfo(site.Locale);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        var images = new List<ContentImage>();
        var dependencies = new ImageDependencies();
        if (content.Id > 0)
            dependencies.AddTag(CacheTags.Content(content.Id));
        var parser = new HtmlParser();
        for (var page = 1; page <= pages; page++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var http = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken };
            http.Request.Method = HttpMethods.Get;
            http.Request.Scheme = url.Scheme;
            http.Request.Host = HostString.FromUriComponent(url);
            http.Request.Path = PathString.FromUriComponent(url);
            http.Request.QueryString = QueryString.FromUriComponent(url.Query);
            if (page > 1)
                http.Request.QueryString = http.Request.QueryString.Add("page", page.ToString(CultureInfo.InvariantCulture));
            http.Features.Set<IPageCacheFeature>(dependencies);
            using var stream = new MemoryStream();
            http.Response.Body = stream;
            var route = new RouteValues
            {
                Kind = RouteKind.Singular,
                Path = http.Request.Path.Value ?? "/",
                Types = [content.Type],
                Slug = content.Slug,
                ContentId = content.Id > 0 ? content.Id : null,
                StaticFrontPage = staticFront,
                Page = page,
            };
            var request = services.GetRequiredService<RequestContext>();
            request.SetMain(route, new ContentPage([content], 1, 1, 1));
            var accessor = services.GetRequiredService<IHttpContextAccessor>();
            accessor.HttpContext = http;
            try
            {
                await services.GetRequiredService<IPageRenderer>().RenderAsync(http, request, cancellationToken);
            }
            finally
            {
                accessor.HttpContext = null;
            }

            if (http.Response.StatusCode != StatusCodes.Status200OK)
                throw new InvalidOperationException("内容图片检查未能渲染当前页面模板。"); // i18n: ignore

            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            using var document = await parser.ParseDocumentAsync(await reader.ReadToEndAsync(cancellationToken), cancellationToken);
            var region = document.QuerySelector("main, [role=main]") ?? document.QuerySelector("article") ?? document.Body;
            if (region is null)
                continue;
            var mediaIds = await MediaByUrlAsync(services.GetRequiredService<IMediaLibrary>(), url, dependencies.Tags, content.FeaturedMediaId, cancellationToken);
            foreach (var element in region.QuerySelectorAll("img"))
            {
                if (element.GetAttribute("src")?.Trim() is not { Length: > 0 } source || IsExcluded(element) ||
                    element.GetAttribute("role") is "presentation" or "none")
                {
                    continue;
                }
                var resolved = ComparableUrl(url, source);
                var mediaId = mediaIds.TryGetValue(resolved, out var id) ? (long?)id : null;
                if (mediaId is { } media)
                    dependencies.AddTag(FormattableString.Invariant($"media:{media}"));
                images.Add(new ContentImage(resolved, element.GetAttribute("alt"), mediaId));
            }
        }
        return new ContentImageOutput(images, [.. dependencies.Tags.Order(StringComparer.Ordinal)]);
    }

    private static bool IsExcluded(IElement element)
    {
        for (IElement? parent = element; parent is not null; parent = parent.ParentElement)
        {
            if (parent.LocalName is "nav" or "aside" or "footer" or "template" or "noscript" || parent.HasAttribute("hidden") ||
                string.Equals(parent.GetAttribute("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static async Task<Dictionary<string, long>> MediaByUrlAsync(IMediaLibrary media, Uri url, IEnumerable<string> tags, long? featuredMediaId,
        CancellationToken cancellationToken)
    {
        var ids = new HashSet<long>();
        if (featuredMediaId is { } featured)
            ids.Add(featured);
        foreach (var tag in tags)
        {
            if (tag.StartsWith("media:", StringComparison.Ordinal) &&
                long.TryParse(tag.AsSpan("media:".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                ids.Add(id);
            }
        }
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var item in (await media.ForIdsAsync([.. ids], cancellationToken)).Values)
        {
            result.TryAdd(ComparableUrl(url, item.Url), item.Id);
            foreach (var size in item.Variants.Keys)
                result.TryAdd(ComparableUrl(url, media.UrlFor(item, size)), item.Id);
        }
        return result;
    }

    private static string ComparableUrl(Uri page, string source) =>
        Uri.TryCreate(page, source, out var url) && url.Scheme is "http" or "https" ? url.AbsoluteUri : source;

    private sealed class ImageDependencies : IPageCacheFeature
    {
        public HashSet<string> Tags { get; } = new(StringComparer.Ordinal);

        public void Exclude() { }

        public void AddTag(string tag) => Tags.Add(tag);
    }
}
