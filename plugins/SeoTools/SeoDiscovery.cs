using System.Globalization;
using System.Security;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

/// <summary>生成当前站点公开的站点地图、抓取规则和内容概要。</summary>
internal static class SeoDiscovery
{
    private const string IndexPath = "/sitemap_index.xml";
    private const string IndexAlias = "/sitemap.xml";
    private const string SitemapNamespace = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private const string ImageNamespace = "http://www.google.com/schemas/sitemap-image/1.1";
    private const string XmlStart = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n";
    private const int EntriesPerMap = 1000;
    private const int MaxMapPage = int.MaxValue / EntriesPerMap;
    private static readonly string[] FeedSuffixes = ["/feed/atom", "/feed/rss2", "/feed"];

    /// <summary>仅接管公开发现端点和已停用的订阅。</summary>
    public static async ValueTask<Takeover<IResult>> HandleAsync(RequestResolved resolved, HookContext ctx)
    {
        var services = ctx.Services;
        var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
        if (http is not null && !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
            return Takeover.Unhandled<IResult>();

        var path = resolved.Request.Route.Path;
        var robots = path == "/robots.txt";
        var llms = path == "/llms.txt";
        var index = path is IndexPath or IndexAlias;
        var schema = SeoSchemaIndex.Handles(path);
        var builtInChild = path.StartsWith("/sitemap-", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal);
        var maybeChild = path.EndsWith(".xml", StringComparison.Ordinal)
            && (builtInChild && path.AsSpan(1).Count('/') <= 1
                || path.Contains("-sitemap", StringComparison.Ordinal) && !path.AsSpan(1).Contains('/'));
        var feedPrefix = FeedPrefix(path);
        if (!robots && !llms && !index && !schema && !maybeChild && feedPrefix is null)
            return Takeover.Unhandled<IResult>();

        var router = services.GetRequiredService<IPermalinkRouter>();
        var token = ctx.CancellationToken;
        var settings = await services.GetRequiredService<SeoStore>().GetAsync(token);
        if (!robots && !llms && !index && !schema && !maybeChild)
        {
            var parent = router.Match(feedPrefix!, http?.Request.Query);
            if (!FeedAvailable(parent, settings))
            {
                return NotFound();
            }

            return Takeover.Unhandled<IResult>();
        }

        var reading = services.GetService<ISiteOptions>() is { } options ? await options.ReadingAsync(token) : new ReadingSettings();
        var site = services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var cache = services.GetService<IObjectCache>();
        var cachePrefix = FormattableString.Invariant($"seo:discovery:v1:{site.Url}|{settings.Version}|{reading.SearchEngineVisible}|{reading.FrontPage}|{reading.FrontPageId}|");
        if (schema)
        {
            if (!reading.SearchEngineVisible || !SchemaEnabled(settings))
                return NotFound();

            var schemaIndex = new SeoSchemaIndex(services, site, router, settings, reading, token);
            if (path == SeoSchemaIndex.IndexPath)
            {
                var body = await CachedAsync(cache, cachePrefix + path, async _ => await schemaIndex.IndexAsync(), token);
                return Text(body ?? "", "application/xml", "noindex, follow");
            }

            return await CachedAsync(cache, cachePrefix + path, async _ => await schemaIndex.DataAsync(path), token) is { } data
                ? Text(data, "application/json", "noindex") : NotFound();
        }

        if (robots)
            return Text(Robots(site, settings, reading.SearchEngineVisible), "text/plain");

        if (llms)
        {
            if (!reading.SearchEngineVisible)
                return NotFound();
            if (settings.LlmsMode is not ("auto" or "manual"))
                return Takeover.Unhandled<IResult>();

            var discovery = new DiscoverySite(services, site, router, settings, reading, cache, cachePrefix, token);
            var body = await CachedAsync(cache, cachePrefix + path, async _ => await discovery.LlmsAsync(), token);
            return Text(body ?? "", "text/plain", "noindex");
        }

        var maps = new DiscoverySite(services, site, router, settings, reading, cache, cachePrefix, token);
        var route = maybeChild ? maps.MatchMap(path) : null;
        if (!index && route is null)
        {
            if (builtInChild && (!reading.SearchEngineVisible || !settings.Features.Sitemap))
                return NotFound();
            return Takeover.Unhandled<IResult>();
        }
        if (!reading.SearchEngineVisible || !settings.Features.Sitemap)
            return NotFound();

        var xml = index
            ? await CachedAsync(cache, cachePrefix + IndexPath, async _ => await maps.IndexAsync(), token)
            : await CachedAsync(cache, cachePrefix + path, async _ => await maps.MapAsync(route!), token);
        return xml is null ? NotFound() : Text(xml, "application/xml", "noindex");
    }

    private sealed record CachedDiscovery(string? Body);

    private static async Task<string?> CachedAsync(IObjectCache? cache, string key, Func<CancellationToken, ValueTask<string?>> build, CancellationToken token)
    {
        if (cache is null)
            return await build(token);
        var entry = await cache.GetOrCreateAsync(key, async ct => new CachedDiscovery(await build(ct)),
            [CacheTags.AnyType, CacheTags.Contents, CacheTags.Terms, SeoToolsPlugin.Id], TimeSpan.FromMinutes(5), token);
        return entry.Body;
    }

    /// <summary>根据站点可见性与已保存规则返回 robots.txt。</summary>
    public static string Robots(SiteInfo site, SeoSettings settings, bool visible)
    {
        if (!visible)
            return "User-agent: *\nDisallow: /\n";

        var robots = new StringBuilder("User-agent: *\nDisallow: /admin/\nDisallow: /api/\nDisallow: /account/\n");
        if (SchemaEnabled(settings))
            robots.Append("Allow: ").Append(SeoSchemaIndex.DataPrefix).Append('\n');
        if (!string.IsNullOrWhiteSpace(settings.RobotsRules))
            robots.Append('\n').Append(settings.RobotsRules.Trim().ReplaceLineEndings("\n")).Append('\n');
        if (settings.Features.Sitemap && SeoText.Url(site, IndexPath) is { } sitemap)
            robots.Append("\nSitemap: ").Append(sitemap).Append('\n');
        if (settings.BlockAdsBot)
            robots.Append("\nUser-agent: AdsBot-Google\nUser-agent: AdsBot-Google-Mobile\nDisallow: /\n");

        return robots.ToString();
    }

    private static bool SchemaEnabled(SeoSettings settings) => settings.Features.Schema && settings.Features.SchemaAggregation;

    internal static bool ArchiveUnavailable(RouteValues route, SeoSettings settings) =>
        route.Kind == RouteKind.AuthorArchive && !settings.AuthorArchive
        || route.Kind == RouteKind.DateArchive && !settings.DateArchive
        || route is { Kind: RouteKind.TermArchive, Taxonomy: PostFormats.Taxonomy } && !settings.FormatArchive;

    internal static bool FeedAvailable(RouteValues route, SeoSettings settings) =>
        !(settings.DisableSearchFeeds && route.Kind == RouteKind.Search) && !ArchiveUnavailable(route, settings);

    internal static string? IndexableContentUrl(Content content, SeoSettings settings, ReadingSettings reading, SiteInfo site, IPermalinkRouter router)
    {
        if (!content.IsPublished || content.IsProtected || !SeoFields.Indexable(content.Fields, settings.ForType(content.Type)))
            return null;
        var path = content.Type == "page" && reading.FrontPage == FrontPageMode.Page && reading.FrontPageId == content.Id
            ? router.FrontPage()
            : router.PermalinkFor(content);
        return CanonicalUrl(site, path, content.Fields.GetText(SeoFields.Canonical));
    }

    private static string? CanonicalUrl(SiteInfo site, string? path, string? canonical)
    {
        if (path is null || !path.StartsWith('/') || SeoText.Url(site, path, canonical: true) is not { } url)
            return null;
        var overrideUrl = SeoText.Url(site, canonical, canonical: true);
        return overrideUrl is null || string.Equals(url, overrideUrl, StringComparison.Ordinal) ? url : null;
    }

    private static string? FeedPrefix(string path)
    {
        var trimmed = path.TrimEnd('/');
        foreach (var suffix in FeedSuffixes)
        {
            if (trimmed.EndsWith(suffix, StringComparison.Ordinal))
                return trimmed.Length == suffix.Length ? "/" : trimmed[..^suffix.Length];
        }
        return null;
    }

    private static Takeover<IResult> Text(string body, string contentType, string? robots = null)
        => Takeover.Handled<IResult>(new DiscoveryResult(StatusCodes.Status200OK, body, contentType + "; charset=utf-8", robots));

    private static Takeover<IResult> NotFound()
        => Takeover.Handled<IResult>(new DiscoveryResult(StatusCodes.Status404NotFound, "", "text/plain; charset=utf-8", "noindex"));

    private sealed class DiscoveryResult(int status, string body, string contentType, string? robots) : IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = contentType;
            context.Response.ContentLength = Encoding.UTF8.GetByteCount(body);
            context.Response.Headers.CacheControl = "no-store";
            if (robots is not null)
                context.Response.Headers["X-Robots-Tag"] = robots;
            if (!HttpMethods.IsHead(context.Request.Method) && body.Length > 0)
                await context.Response.WriteAsync(body, Encoding.UTF8, context.RequestAborted);
        }
    }

    private enum MapKind
    {
        Content,
        Taxonomy,
        Author,
    }

    private sealed record MapGroup(MapKind Kind, string Name, string Slug, TaxonomyDefinition? Taxonomy = null)
    {
        public string PathFor(int page) => page == 1 ? $"/{Slug}-sitemap.xml" : FormattableString.Invariant($"/{Slug}-sitemap{page}.xml");

        public string? LegacyStem => Kind switch
        {
            MapKind.Content => "/sitemap-" + Name,
            MapKind.Taxonomy => "/sitemap-tax-" + Name,
            _ => null,
        };
    }

    private sealed record MapRoute(MapGroup Group, int Page);

    private sealed record MapEntry(string Url, DateTimeOffset? LastModified = null, long? FeaturedMediaId = null, string? SocialImage = null, BlockTree? Body = null, Content? Content = null);

    private sealed record ContentShard(int Page, DateTimeOffset? LastModified, ContentCursor? StartAfterCursor, int SkipLeading);

    private sealed record ContentShardDirectory(IReadOnlyList<ContentShard> Shards);

    private sealed class DiscoverySite
    {
        private readonly IServiceProvider _services;
        private readonly SiteInfo _site;
        private readonly IPermalinkRouter _router;
        private readonly SeoSettings _settings;
        private readonly ReadingSettings _reading;
        private readonly IObjectCache? _cache;
        private readonly string _cachePrefix;
        private readonly CancellationToken _token;
        private readonly ContentTypeDefinition[] _types;

        public DiscoverySite(IServiceProvider services, SiteInfo site, IPermalinkRouter router, SeoSettings settings, ReadingSettings reading, IObjectCache? cache, string cachePrefix, CancellationToken token)
        {
            _services = services;
            _site = site;
            _router = router;
            _settings = settings;
            _reading = reading;
            _cache = cache;
            _cachePrefix = cachePrefix;
            _token = token;
            _types = [.. services.GetRequiredService<IContentTypeRegistry>().All
                .Where(static type => type.IsPublic && type.Permalink is not null && type.Name != MediaContentType.Name)
                .OrderBy(static type => type.MenuOrder).ThenBy(static type => type.Name, StringComparer.Ordinal)];
        }

        public MapRoute? MatchMap(string path)
        {
            // 旧分类地址优先，以免与同名的内容类型冲突。
            var groups = Groups().OrderByDescending(static group => group.Kind == MapKind.Taxonomy).ToArray();
            foreach (var group in groups)
            {
                if (path == group.PathFor(1) || group.LegacyStem is { } legacy && path == legacy + ".xml")
                    return new MapRoute(group, 1);
            }
            foreach (var group in groups)
            {
                if (TryPage(path, $"/{group.Slug}-sitemap", out var page)
                    || group.LegacyStem is { } legacy && (TryPage(path, legacy + "-", out page) || TryPage(path, legacy + "/", out page)))
                {
                    return new MapRoute(group, page);
                }
            }
            return null;
        }

        public async Task<string> IndexAsync()
        {
            var xml = new StringBuilder(XmlStart).Append("<sitemapindex xmlns=\"").Append(SitemapNamespace).Append("\">\n");
            var includeTaxonomies = await IncludeTaxonomiesAsync();
            foreach (var group in Groups())
            {
                if (group.Kind == MapKind.Taxonomy && !includeTaxonomies)
                    continue;

                if (group.Kind == MapKind.Content)
                {
                    var directory = await GetContentShardsAsync(group.Name);
                    foreach (var shard in directory.Shards)
                        AppendMap(xml, group, shard.Page, shard.LastModified);
                    continue;
                }

                var count = 0;
                var page = 1;
                DateTimeOffset? lastModified = null;
                await foreach (var entry in EntriesAsync(group))
                {
                    if (entry.LastModified is { } modified && (lastModified is null || modified > lastModified))
                        lastModified = modified;
                    count++;
                    if (count != EntriesPerMap)
                        continue;

                    AppendMap(xml, group, page++, lastModified);
                    count = 0;
                    lastModified = null;
                }
                if (count > 0)
                    AppendMap(xml, group, page, lastModified);
            }

            return xml.Append("</sitemapindex>\n").ToString();
        }

        public async Task<string?> MapAsync(MapRoute route)
        {
            if (route.Page < 1 || route.Page > MaxMapPage
                || route.Group.Kind == MapKind.Taxonomy && !await IncludeTaxonomiesAsync())
            {
                return null;
            }

            var entries = new List<MapEntry>(EntriesPerMap);
            if (route.Group.Kind == MapKind.Content)
            {
                var directory = await GetContentShardsAsync(route.Group.Name);
                if (route.Page > directory.Shards.Count)
                    return null;
                var shard = directory.Shards[route.Page - 1];
                if (shard.SkipLeading == 0)
                {
                    foreach (var leading in LeadingContentEntries(route.Group.Name))
                    {
                        entries.Add(leading);
                        if (entries.Count == EntriesPerMap)
                            break;
                    }
                }
                if (entries.Count < EntriesPerMap)
                {
                    await foreach (var batch in ReadContentCursorBatchesAsync(route.Group.Name, shard.StartAfterCursor))
                    {
                        var urls = await ResolveIndexableUrlsAsync(batch);
                        for (var i = 0; i < batch.Count; i++)
                        {
                            if (urls[i] is not { } url)
                                continue;
                            var content = batch[i];
                            entries.Add(new MapEntry(url, content.UpdatedAt, content.FeaturedMediaId, content.Fields.GetText(SeoFields.OpenGraphImage), content.Body, content));
                            if (entries.Count == EntriesPerMap)
                                break;
                        }
                        if (entries.Count == EntriesPerMap)
                            break;
                    }
                }
            }
            else
            {
                var skip = (long)(route.Page - 1) * EntriesPerMap;
                var remaining = skip;
                await foreach (var entry in EntriesAsync(route.Group, skip))
                {
                    if (remaining > 0)
                    {
                        remaining--;
                        continue;
                    }

                    entries.Add(entry);
                    if (entries.Count == EntriesPerMap)
                        break;
                }
            }
            if (entries.Count == 0)
                return null;

            var resolver = _services.GetService<IFeaturedImageResolver>();
            var media = _services.GetService<IMediaLibrary>();
            var featuredByIndex = new FeaturedImage?[entries.Count];
            if (resolver is not null)
            {
                var contentIndices = new List<int>();
                var contentsToResolve = new List<Content>();
                for (var i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Content is { } content)
                    {
                        contentIndices.Add(i);
                        contentsToResolve.Add(content);
                    }
                }
                if (contentsToResolve.Count > 0)
                {
                    var resolved = await resolver.ResolveManyAsync(contentsToResolve, new FeaturedImageResolveOptions { RequireImageMedia = true }, _token);
                    for (var i = 0; i < contentIndices.Count; i++)
                        featuredByIndex[contentIndices[i]] = resolved[i];
                }
            }
            else
            {
                var mediaIds = entries.Select(static entry => entry.FeaturedMediaId).OfType<long>().Distinct().ToArray();
                var images = media is not null && mediaIds.Length > 0 ? await media.ForIdsAsync(mediaIds, _token) : null;
                for (var i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Content is { } content)
                    {
                        var loaded = content.FeaturedMediaId is { } id ? images?.GetValueOrDefault(id) : null;
                        featuredByIndex[i] = FeaturedImage.From(content, loaded, media is null ? null : media.UrlFor, requireImageMedia: true);
                    }
                }
            }
            var xml = new StringBuilder(XmlStart).Append("<urlset xmlns=\"").Append(SitemapNamespace)
                .Append("\" xmlns:image=\"").Append(ImageNamespace).Append("\">\n");
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                xml.Append("  <url><loc>").Append(SecurityElement.Escape(entry.Url)).Append("</loc>");
                AppendLastModified(xml, entry.LastModified);
                var featured = featuredByIndex[i] is { } resolvedImage ? SeoText.Url(_site, resolvedImage.Url) : null;
                var imageUrls = new[] { SeoText.Url(_site, entry.SocialImage), featured }.OfType<string>()
                    .Concat(SeoText.BodyImages(entry.Body?.Blocks ?? [], _site)).Distinct(StringComparer.Ordinal).Take(1000);
                foreach (var imageUrl in imageUrls)
                    xml.Append("<image:image><image:loc>").Append(SecurityElement.Escape(imageUrl)).Append("</image:loc></image:image>");
                xml.Append("</url>\n");
            }
            return xml.Append("</urlset>\n").ToString();
        }

        public async Task<string> LlmsAsync()
        {
            var markdown = new StringBuilder("# ").Append(Markdown(SeoText.Plain(_settings.SiteName) ?? SeoText.Plain(_site.Name) ?? "Site")).Append('\n');
            if (SeoText.Plain(_site.Description) is { } description)
                markdown.Append("\n> ").Append(Markdown(description)).Append('\n');

            if (_types.Any(static type => type.Name == "page"))
            {
                var pages = new List<(string Title, string Url)>();
                if (_settings.LlmsMode == "manual")
                {
                    var contents = _services.GetRequiredService<IContentStore>();
                    foreach (var id in _settings.LlmsPages.Distinct().Take(100))
                    {
                        if (await contents.GetAsync(id, _token) is { Type: "page" } content && ContentUrl(content) is { } url)
                            pages.Add((LinkTitle(content), url));
                    }
                }
                else
                {
                    pages = await RecentLinksAsync("page", 15);
                }

                AppendLinks(markdown, "Pages", pages);
            }
            foreach (var type in _types.Where(static type => type.Name != "page"))
                AppendLinks(markdown, type.Name == "post" ? "Posts" : SeoText.Plain(type.Label) ?? type.Name, await RecentLinksAsync(type.Name, 20));

            if (_settings.Features.Sitemap && SeoText.Url(_site, IndexPath) is { } sitemap)
                AppendLinks(markdown, "Sitemaps", [("XML sitemap", sitemap)]);

            return markdown.ToString();
        }

        private IEnumerable<MapGroup> Groups()
        {
            var taxonomies = _services.GetRequiredService<ITaxonomyRegistry>().All
                .Where(static taxonomy => taxonomy.IsPublic && taxonomy.Archive is not null)
                .OrderBy(static taxonomy => taxonomy.Name, StringComparer.Ordinal).ToArray();
            var used = new HashSet<string>(StringComparer.Ordinal) { "author" };
            var originals = new HashSet<string>(_types.Select(static type => type.Name).Concat(taxonomies.Select(static taxonomy => taxonomy.Name)), StringComparer.Ordinal);
            foreach (var type in _types)
                yield return new MapGroup(MapKind.Content, type.Name, ClaimName(type.Name, "type-", used, originals));
            foreach (var taxonomy in taxonomies)
                yield return new MapGroup(MapKind.Taxonomy, taxonomy.Name, ClaimName(taxonomy.Name, "tax-", used, originals), taxonomy);
            yield return new MapGroup(MapKind.Author, "author", "author");
        }

        private static string ClaimName(string name, string prefix, HashSet<string> used, HashSet<string> originals)
        {
            if (used.Add(name))
                return name;

            do
            {
                name = prefix + name;
            }
            while (originals.Contains(name) || !used.Add(name));
            return name;
        }

        private static bool TryPage(string path, string stem, out int page)
        {
            page = 0;
            if (!path.StartsWith(stem, StringComparison.Ordinal) || path.Length <= stem.Length + 4)
                return false;

            var suffix = path.AsSpan(stem.Length, path.Length - stem.Length - 4);
            if (suffix[0] is < '1' or > '9')
                return false;
            foreach (var digit in suffix)
            {
                if (digit is < '0' or > '9')
                    return false;
            }

            // 识别超范围页码后直接 404，避免无意义地遍历站点。
            return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out page) || suffix.Length > 9;
        }

        private ValueTask<bool> IncludeTaxonomiesAsync()
            => _services.GetRequiredService<IHooks>().ApplyAsync(SitemapHooks.IncludeTaxonomies, true, _site, _token);

        private IAsyncEnumerable<MapEntry> EntriesAsync(MapGroup group, long skip = 0) => group.Kind switch
        {
            MapKind.Content => ContentEntriesAsync(group.Name, skip),
            MapKind.Taxonomy => TermEntriesAsync(group.Taxonomy!, skip),
            _ => AuthorEntriesAsync(),
        };

        private List<MapEntry> LeadingContentEntries(string type)
        {
            var leading = new List<MapEntry>(2);
            var firstType = _types.FirstOrDefault(static item => item.ShowOnFrontPage) ?? _types.FirstOrDefault();
            if ((_reading.FrontPage != FrontPageMode.Page || _reading.FrontPageId is null) && _settings.Home.Index
                && firstType?.Name == type && SeoText.Url(_site, _router.FrontPage()) is { } home)
            {
                leading.Add(new MapEntry(home));
            }
            if (_settings.ForType(type).Index && SeoText.Url(_site, _router.ArchiveFor(type), canonical: true) is { } archive)
            {
                leading.Add(new MapEntry(archive));
            }
            return leading;
        }

        private async Task<ContentShardDirectory> GetContentShardsAsync(string type)
        {
            if (_cache is null)
                return await BuildContentShardsAsync(type, _token);
            var key = _cachePrefix + "shards:content:" + type;
            return await _cache.GetOrCreateAsync(key, ct => new ValueTask<ContentShardDirectory>(BuildContentShardsAsync(type, ct)),
                [CacheTags.AnyType, CacheTags.Contents, CacheTags.Terms, SeoToolsPlugin.Id], TimeSpan.FromMinutes(5), _token);
        }

        private async Task<ContentShardDirectory> BuildContentShardsAsync(string type, CancellationToken ct)
        {
            var leading = LeadingContentEntries(type);
            var shards = new List<ContentShard>();
            var page = 1;
            var count = leading.Count;
            DateTimeOffset? lastModified = null;
            ContentCursor? shardStartCursor = null;
            var shardSkipLeading = 0;
            ContentCursor? lastSeenCursor = null;

            await foreach (var batch in ReadContentCursorBatchesAsync(type, startAfter: null, ct))
            {
                var urls = await ResolveIndexableUrlsAsync(batch, ct);
                for (var i = 0; i < batch.Count; i++)
                {
                    var content = batch[i];
                    if (urls[i] is not null)
                    {
                        if (count == 0)
                        {
                            shardStartCursor = lastSeenCursor;
                            shardSkipLeading = leading.Count;
                        }
                        if (lastModified is null || content.UpdatedAt > lastModified)
                            lastModified = content.UpdatedAt;
                        count++;
                        if (count == EntriesPerMap)
                        {
                            shards.Add(new ContentShard(page++, lastModified, shardStartCursor, shardSkipLeading));
                            count = 0;
                            lastModified = null;
                        }
                    }
                    lastSeenCursor = new ContentCursor(content.PublishedAt ?? content.CreatedAt, content.Id);
                }
            }
            if (count > 0)
                shards.Add(new ContentShard(page, lastModified, shardStartCursor, shardSkipLeading));
            return new ContentShardDirectory(shards);
        }

        private async IAsyncEnumerable<IReadOnlyList<Content>> ReadContentCursorBatchesAsync(string type, ContentCursor? startAfter, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var token = ct == default ? _token : ct;
            var store = _services.GetRequiredService<IContentStore>();
            var baseQuery = ContentQuery.For(type).WithStatus(ContentStatus.Published).OrderBy(ContentOrder.PublishedAscending) with
            {
                NoCache = true,
                Page = 1,
                PageSize = ContentQuery.MaxPageSize,
            };
            var cursor = startAfter;
            while (true)
            {
                var result = await store.QueryAsync(baseQuery with { PublishedAfterCursor = cursor }, token);
                if (result.Items.Count == 0)
                    yield break;
                yield return result.Items;
                if (result.Items.Count < ContentQuery.MaxPageSize)
                    yield break;
                var last = result.Items[^1];
                cursor = new ContentCursor(last.PublishedAt ?? last.CreatedAt, last.Id);
            }
        }

        private async Task<string?[]> ResolveIndexableUrlsAsync(IReadOnlyList<Content> batch, CancellationToken ct = default)
        {
            var token = ct == default ? _token : ct;
            var urls = new string?[batch.Count];
            if (_router is not IBatchPermalinkRouter batchRouter)
            {
                for (var i = 0; i < batch.Count; i++)
                    urls[i] = ContentUrl(batch[i]);
                return urls;
            }

            var needRouter = new List<Content>(batch.Count);
            var needIndices = new List<int>(batch.Count);
            for (var i = 0; i < batch.Count; i++)
            {
                var content = batch[i];
                if (!content.IsPublished || content.IsProtected || !SeoFields.Indexable(content.Fields, _settings.ForType(content.Type)))
                    continue;
                if (content.Type == "page" && _reading.FrontPage == FrontPageMode.Page && _reading.FrontPageId == content.Id)
                {
                    urls[i] = CanonicalUrl(_site, _router.FrontPage(), content.Fields.GetText(SeoFields.Canonical));
                    continue;
                }
                needRouter.Add(content);
                needIndices.Add(i);
            }
            if (needRouter.Count > 0)
            {
                var links = await batchRouter.PermalinkForBatchAsync(needRouter, token);
                for (var i = 0; i < needRouter.Count; i++)
                    urls[needIndices[i]] = CanonicalUrl(_site, links[i], needRouter[i].Fields.GetText(SeoFields.Canonical));
            }
            return urls;
        }

        private async IAsyncEnumerable<MapEntry> ContentEntriesAsync(string type, long skip = 0)
        {
            var leading = LeadingContentEntries(type);
            foreach (var entry in leading)
                yield return entry;

            var minContentCount = skip > leading.Count ? skip - leading.Count + 1 : 0;
            await foreach (var content in ReadContentAsync(ContentQuery.For(type).OrderBy(ContentOrder.PublishedAscending), minTotal: minContentCount))
            {
                if (content.Type == type && ContentUrl(content) is { } url)
                    yield return new MapEntry(url, content.UpdatedAt, content.FeaturedMediaId, content.Fields.GetText(SeoFields.OpenGraphImage), content.Body, content);
            }
        }

        private async IAsyncEnumerable<MapEntry> TermEntriesAsync(TaxonomyDefinition taxonomy, long skip = 0)
        {
            if (taxonomy.Name == PostFormats.Taxonomy && !_settings.FormatArchive)
                yield break;
            var rule = _settings.ForTaxonomy(taxonomy.Name);
            var types = _types.Where(taxonomy.AppliesTo).Select(static type => type.Name).ToArray();
            if (types.Length == 0)
                yield break;

            var store = _services.GetRequiredService<ITermStore>();
            var query = TermQuery.For(taxonomy.Name) with
            {
                HideEmpty = true,
                IncludeEmptyAncestors = taxonomy.Hierarchical,
                Order = TermOrder.Id,
            };
            for (var page = 1; ; page++)
            {
                var result = await store.QueryAsync(query.Paged(page), _token);
                if (page == 1 && result.Total <= skip)
                    yield break;
                foreach (var term in result.Items)
                {
                    if (SeoFields.Indexable(term.Fields, rule)
                        && CanonicalUrl(_site, _router.TermArchiveFor(taxonomy.Name, term.Slug), term.Fields.GetText(SeoFields.Canonical)) is { } url
                        && await HasIndexableContentAsync(ContentQuery.For(types).InTermIds(taxonomy.Name, term.Id)))
                    {
                        yield return new MapEntry(url, term.UpdatedAt);
                    }
                }

                if (result.Items.Count == 0 || (long)page * result.PageSize >= result.Total)
                    yield break;
            }
        }

        private async IAsyncEnumerable<MapEntry> AuthorEntriesAsync()
        {
            var types = _types.Where(static type => type.ShowOnFrontPage).Select(static type => type.Name).ToArray();
            if (!_settings.AuthorArchive || !_settings.Author.Index || types.Length == 0)
                yield break;

            var directory = _services.GetRequiredService<IUserDirectory>();
            var accounts = _services.GetRequiredService<SeoAccounts>();
            long? authorId = null;
            DateTimeOffset? latest = null;
            await foreach (var content in ReadContentAsync(ContentQuery.For(types).OrderBy(ContentOrder.AuthorAscending)))
            {
                if (content.AuthorId is not { } id || !types.Contains(content.Type, StringComparer.Ordinal) || ContentUrl(content) is null)
                    continue;

                if (authorId != id)
                {
                    if (authorId is { } previous && await AuthorEntryAsync(previous, latest, directory, accounts) is { } entry)
                        yield return entry;

                    authorId = id;
                    latest = null;
                }
                if (latest is null || content.UpdatedAt > latest)
                    latest = content.UpdatedAt;
            }

            if (authorId is { } last && await AuthorEntryAsync(last, latest, directory, accounts) is { } final)
                yield return final;
        }

        private async ValueTask<MapEntry?> AuthorEntryAsync(long id, DateTimeOffset? latest, IUserDirectory directory, SeoAccounts accounts)
        {
            if (await directory.GetAsync(id, _token) is not { Slug.Length: > 0 } author
                || SeoText.Url(_site, _router.AuthorArchiveFor(author.Slug)) is not { } url)
            {
                return null;
            }
            var profile = (await accounts.ReadAsync(id, _token)).Author;
            if (profile.NoIndex)
                return null;

            var modified = profile.UpdatedAt is { } profileTime && profileTime > author.UpdatedAt ? profileTime : author.UpdatedAt;
            return new MapEntry(url, latest is { } contentTime && contentTime > modified ? contentTime : modified);
        }

        private async Task<bool> HasIndexableContentAsync(ContentQuery query)
        {
            await foreach (var content in ReadContentAsync(query))
            {
                if (query.Types.Contains(content.Type, StringComparer.Ordinal) && ContentUrl(content) is not null)
                    return true;
            }
            return false;
        }

        private async IAsyncEnumerable<Content> ReadContentAsync(ContentQuery query, int maxBatches = int.MaxValue, long minTotal = 0)
        {
            var store = _services.GetRequiredService<IContentStore>();
            var published = query.WithStatus(ContentStatus.Published) with { NoCache = true };
            for (var page = 1; page <= maxBatches; page++)
            {
                var result = await store.QueryAsync(published.Paged(page, ContentQuery.MaxPageSize), _token);
                if (page == 1 && minTotal > 0 && result.Total < minTotal)
                    yield break;
                foreach (var content in result.Items)
                    yield return content;

                if (!result.HasNext || result.Items.Count == 0)
                    yield break;
            }
        }

        private string? ContentUrl(Content content) => IndexableContentUrl(content, _settings, _reading, _site, _router);

        private async Task<List<(string Title, string Url)>> RecentLinksAsync(string type, int limit)
        {
            var links = new List<(string Title, string Url)>(limit);
            await foreach (var content in ReadContentAsync(ContentQuery.For(type).OrderBy(ContentOrder.UpdatedDescending), maxBatches: 2))
            {
                if (content.Type != type || ContentUrl(content) is not { } url)
                    continue;

                links.Add((LinkTitle(content), url));
                if (links.Count == limit)
                    break;
            }
            return links;
        }

        private void AppendMap(StringBuilder xml, MapGroup group, int page, DateTimeOffset? lastModified)
        {
            if (SeoText.Url(_site, group.PathFor(page)) is not { } url)
                return;

            xml.Append("  <sitemap><loc>").Append(SecurityElement.Escape(url)).Append("</loc>");
            AppendLastModified(xml, lastModified);
            xml.Append("</sitemap>\n");
        }

        private static string LinkTitle(Content content) => SeoText.Plain(content.Title) ?? content.Slug;
    }

    private static void AppendLastModified(StringBuilder xml, DateTimeOffset? lastModified)
    {
        if (lastModified is { } modified)
            xml.Append("<lastmod>").Append(modified.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)).Append("</lastmod>");
    }

    private static void AppendLinks(StringBuilder markdown, string heading, IReadOnlyList<(string Title, string Url)> links)
    {
        if (links.Count == 0)
            return;

        markdown.Append("\n## ").Append(heading).Append("\n\n");
        foreach (var (title, url) in links)
        {
            markdown.Append("- [").Append(Markdown(title)).Append("](")
                .Append(url.Replace("&", "&amp;", StringComparison.Ordinal)
                    .Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal)).Append(")\n");
        }
    }

    private static string Markdown(string source)
    {
        var safe = new StringBuilder();
        foreach (var character in source)
        {
            if (char.IsControl(character))
                continue;
            if ("\\`*_{}[]<>()#+-.!|~&".Contains(character))
                safe.Append('\\');
            safe.Append(character);
        }
        return safe.ToString();
    }
}
