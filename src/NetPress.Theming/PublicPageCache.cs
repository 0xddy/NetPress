using System.Buffers.Binary;
using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using NetPress.Caching;
using NetPress.Data;
using NetPress.Kernel.Http;
using NetPress.Kernel.Shells;
using NetPress.Plugins;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>只复用站点明确列出的匿名页面。路由、内容访问检查、拦截器和请求结束钩子仍按次执行。</summary>
internal sealed class PublicPageCachePipeline(IEnumerable<string> paths) : IShellPipelineContributor
{
    private readonly HashSet<string> _paths = new(paths, StringComparer.Ordinal);

    // 认证、主题预览及其它资源端点在前；随后由前端控制器决定是否确实渲染公开内容。
    public int Order => int.MaxValue - 2;

    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        var available = app.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
        var pagesInstalled = available.IsService(typeof(IPublicPageCachePolicy));
        var readsInstalled = available.IsService(typeof(IPublicReadCachePolicy));
        if (_paths.Count == 0 && !pagesInstalled && !readsInstalled)
            return;
        var legacyShellKey = Guid.NewGuid().ToString("N");
        var logger = app.ApplicationServices.GetRequiredService<ILogger<PublicPageCachePipeline>>();
        app.Use(async (http, next) =>
        {
            var req = http.Request;
            var listed = _paths.Contains(req.Path.Value ?? "");
            if (!PublicReadCache.AllowsRequest(http, allowRevalidation: true) || !listed && !pagesInstalled && !readsInstalled)
            {
                await next(http);
                return;
            }

            var services = http.RequestServices;
            var rule = !req.QueryString.HasValue && (listed || pagesInstalled) ? await SelectAsync(http, listed) : null;
            if (rule is not null && !PublicReadCache.AllowsCookies(req, rule.PublicCookies))
                rule = null;
            var reads = readsInstalled ? services.GetService<PublicReadCache>() : null;
            var shared = services.GetKeyedService<DatabaseCacheRevision>(typeof(IPublicPageRevisionProvider));
            var database = shared ?? (listed ? services.GetService<DatabaseCacheRevision>() : null);
            var retain = rule?.KeepDuringEditorialChanges == true && shared is not null;
            var revalidate = PublicReadCache.IsRevalidation(req);
            if (revalidate && !retain)
            {
                await next(http);
                return;
            }
            if (database is null || rule is null && (shared is null || reads is null ||
                (await reads.SelectRuleAsync(PublicReadAreas.Fragment, http, http.RequestAborted)).Rule is null))
            {
                await next(http);
                return;
            }
            var version = retain ? await database.ReadPageVersionAsync(http.RequestAborted) : default;
            var generation = retain ? version.Revision : await database.ReadAsync(http.RequestAborted);
            await services.GetRequiredService<PublicPageCacheState>().RefreshAsync(http, generation, shared is not null);
            if (shared is not null)
                reads?.BeginRender(generation);
            if (rule is null)
            {
                await next(http);
                return;
            }
            var store = rule.StoreKey is { } storeKey
                ? services.GetKeyedService<IOutputCacheStore>(storeKey)
                : services.GetRequiredService<IOutputCacheStore>();
            if (store is null)
            {
                http.Response.Headers.Append("Cache-Status", "NetPress; fwd=bypass; detail=store-unavailable");
                await next(http);
                return;
            }
            var fromHost = services.GetRequiredService<IOptions<SiteOptions>>().Value.UrlFromRequest;
            var site = services.GetRequiredService<SiteSnapshotProvider>().Current;
            if (shared is not null && site.Uid == Guid.Empty)
            {
                await next(http);
                return;
            }
            var mode = retain ? "page:v3" : "page:v2";
            var scope = shared is null ? legacyShellKey : FormattableString.Invariant($"{mode}|{site.Uid:N}|{context.Descriptor.Version}");
            var versionKey = string.Concat(scope, "|", (retain ? version.ImmediateRevision : generation).ToString(CultureInfo.InvariantCulture));
            var versionTag = "netpress.page-version:" + versionKey;
            var fastCache = services.GetService<IFastPageCache>();
            var entryOrigin = fromHost ? $"{req.Scheme}://{req.Host}" : "";
            var entryPathBase = req.PathBase.ToString();
            var entryPath = req.Path.ToString();
            var entryCulture = CultureInfo.CurrentUICulture.Name;
            var key = string.Join('|', versionKey, rule.Partition,
                Uri.EscapeDataString(entryPathBase), Uri.EscapeDataString(entryPath),
                entryOrigin, entryCulture);
            var page = new PublicPageCacheRequest(store, key, rule, logger, retain ? generation : null, revalidate, generation);
            page.AddTag(versionTag);
            http.Features.Set<IPageCacheFeature>(page);
            try
            {
                await next(http);
                if (page.HasCandidate && page.CanShare(http))
                {
                    try
                    {
                        if (retain)
                        {
                            // 同一保留槽位的并发写入有序。获取锁后再采样，旧请求不能覆盖新版。
                            await using var lease = await services.GetRequiredService<IDistributedLock>().AcquireAsync("netpress:page-write:" + key, http.RequestAborted);
                            if (generation == await database.ReadAsync(http.RequestAborted))
                            {
                                await page.StoreAsync(http.Response, http.RequestAborted);
                                if (fastCache is not null && page.TryBuildFastEntry(entryPath, entryPathBase, entryOrigin, entryCulture, out var fastEntry))
                                {
                                    await fastCache.StoreAsync(fastEntry, http.RequestAborted);
                                }
                            }
                        }
                        else if (generation == await database.ReadAsync(http.RequestAborted))
                        {
                            await page.StoreAsync(http.Response, http.RequestAborted);
                            if (generation != await database.ReadAsync(http.RequestAborted))
                            {
                                await store.EvictByTagAsync(versionTag, http.RequestAborted);
                            }
                            else if (fastCache is not null && page.TryBuildFastEntry(entryPath, entryPathBase, entryOrigin, entryCulture, out var fastEntry))
                            {
                                await fastCache.StoreAsync(fastEntry, http.RequestAborted);
                            }
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or DbException)
                    {
                        PageOutputCacheLog.StoreFailed(logger, "写入或回收", error);
                    }
                }
                else if (fastCache is not null && page.HasHitWarmCandidate && page.CanShare(http)
                    && page.TryBuildFastEntry(entryPath, entryPathBase, entryOrigin, entryCulture, out var warmEntry))
                {
                    await fastCache.StoreAsync(warmEntry, http.RequestAborted);
                }
            }
            finally
            {
                http.Features.Set<IPageCacheFeature>(null);
            }
        });
    }

    private static async ValueTask<PublicPageCacheRule?> SelectAsync(HttpContext http, bool listed)
    {
        var rules = new List<PublicPageCacheRule>();
        foreach (var policy in http.RequestServices.GetServices<IPublicPageCachePolicy>())
        {
            if (await policy.EvaluateAsync(http, http.RequestAborted) is { } rule)
                rules.Add(rule);
        }
        var explicitLifetime = TimeSpan.FromMinutes(1);
        if (listed && rules.Count == 0)
            return new PublicPageCacheRule(explicitLifetime);
        var selected = PublicReadCache.Combine(rules);
        return listed && selected is not null && selected.Lifetime > explicitLifetime ? selected with { Lifetime = explicitLifetime } : selected;
    }
}

/// <summary>整页重新渲染前，同步本 Shell 内长于请求寿命的站点快照、模板和主题设置。</summary>
internal sealed class PublicPageCacheState : IDisposable
{
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private long _generation;

    public async Task RefreshAsync(HttpContext http, long generation, bool refreshObjects)
    {
        if (Volatile.Read(ref _generation) >= generation)
            return;
        await _refresh.WaitAsync(http.RequestAborted);
        try
        {
            if (_generation >= generation)
                return;
            var services = http.RequestServices;
            if (refreshObjects)
                services.GetService<IObjectCache>()?.Clear();
            services.GetRequiredService<SiteSnapshotProvider>().Refresh();
            services.GetRequiredService<PermalinkSettingsProvider>().Refresh();
            var runtime = services.GetRequiredService<ThemeRuntime>();
            if (runtime.Theme is { } theme && services.GetService<ITemplateOverrideStore>() is TemplateOverrideStore templates)
                await templates.RefreshRuntimeAsync(theme.Id, http.RequestAborted);
            await runtime.RefreshStoredSettingsAsync(services.GetRequiredService<ISettingStore>());
            Volatile.Write(ref _generation, generation);
        }
        finally
        {
            _refresh.Release();
        }
    }

    public void Dispose() => _refresh.Dispose();
}

/// <summary>本次渲染的候选输出。存储中携带旧随机数，命中时替换为当次请求新生成的随机数。</summary>
internal sealed class PublicPageCacheRequest(IOutputCacheStore store, string pathKey, PublicPageCacheRule rule, ILogger logger,
    long? editorialVersion, bool revalidate, long observedGeneration) : IPageCacheFeature
{
    private const int NonceLength = 32;
    private const int MaximumBytes = 256 * 1024;
    private const int MaximumEarlyHints = 16;
    private string? _key;
    private byte[]? _candidate;
    private string? _stagedHtml;
    private string? _hitHtml;
    private string? _nonce;
    private string? _cspTemplate;
    private PublicResponseRule? _delivery;
    private readonly List<string> _earlyHints = [];
    private readonly HashSet<string> _tags = new(StringComparer.Ordinal) { CacheTags.Contents, CacheTags.Shell, CacheTags.Theme };
    private volatile bool _excluded;
    private Dictionary<string, string>? _headers;

    public bool HasCandidate => !_excluded && _candidate is not null;

    public bool HasHitWarmCandidate => !_excluded && _hitHtml is not null;

    public void Exclude() => _excluded = true;

    public void AddTag(string tag)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        lock (_tags)
            _tags.Add(tag);
    }

    public void AddEarlyHint(string linkHeader)
    {
        if (string.IsNullOrWhiteSpace(linkHeader))
            return;
        lock (_earlyHints)
        {
            if (_earlyHints.Count < MaximumEarlyHints && !_earlyHints.Contains(linkHeader, StringComparer.Ordinal))
                _earlyHints.Add(linkHeader);
        }
    }

    public void ApplyEarlyHints(HttpContext http)
    {
        if (http.Response.HasStarted)
            return;
        lock (_earlyHints)
        {
            foreach (var link in _earlyHints)
                http.Response.Headers.Append(HeaderNames.Link, link);
        }
    }

    public void CaptureDelivery(string? cspTemplate, string nonce, PublicResponseRule? delivery)
    {
        _cspTemplate = cspTemplate;
        _nonce = nonce;
        _delivery = delivery;
    }

    public bool TryBuildFastEntry(string path, string pathBase, string origin, string culture, out FastPageCacheEntry entry)
    {
        var html = _stagedHtml ?? _hitHtml;
        if (_excluded || html is null)
        {
            entry = null!;
            return false;
        }

        string[] tags;
        lock (_tags)
            tags = [.. _tags];

        string[] hints;
        lock (_earlyHints)
            hints = [.. _earlyHints];

        var hasCspNonce = _cspTemplate is { Length: > 0 } template && template.Contains("{nonce}", StringComparison.Ordinal);
        entry = new FastPageCacheEntry
        {
            Path = path,
            PathBase = pathBase,
            Origin = origin,
            Culture = culture,
            Partition = rule.Partition,
            PublicCookies = rule.PublicCookies,
            VaryByHeaders = rule.VaryByHeaders,
            Html = html,
            Nonce = hasCspNonce ? _nonce : null,
            ContentSecurityPolicyTemplate = _cspTemplate is { Length: > 0 } ? _cspTemplate : null,
            EarlyHints = hints,
            BrowserMaxAge = _delivery?.MaxAge,
            AllowBrotli = _delivery is null || _delivery.Brotli,
            AllowGzip = _delivery is null || _delivery.Gzip,
            AllowETag = _delivery is null || _delivery.ETag,
            Lifetime = rule.Lifetime,
            StaleWhileRevalidate = editorialVersion.HasValue ? rule.Lifetime : TimeSpan.Zero,
            Revision = observedGeneration,
            SharedStorage = rule.StoreKey is not null,
            Tags = tags,
        };
        return true;
    }

    public bool CanShare(HttpContext http)
    {
        var response = http.Response;
        var headers = response.Headers;
        var storage = PublicResponseDelivery.ReadSourceCacheHeaders(http);
        return !http.User.Identities.Any(static identity => identity.IsAuthenticated) && PublicReadCache.AllowsCookies(http.Request, rule.PublicCookies)
            && !http.Request.Headers.ContainsKey(HeaderNames.Authorization) && response.StatusCode == StatusCodes.Status200OK && !headers.ContainsKey(HeaderNames.SetCookie)
            // 公开 Cookie 已进入分区，带授权的请求已回源。
            && headers.GetCommaSeparatedValues(HeaderNames.Vary).All(value =>
                string.Equals(value, HeaderNames.Cookie, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, HeaderNames.Authorization, StringComparison.OrdinalIgnoreCase) || rule.VaryByHeaders.Contains(value, StringComparer.OrdinalIgnoreCase)
                || string.Equals(value, HeaderNames.AcceptEncoding, StringComparison.OrdinalIgnoreCase) && PublicResponseDelivery.HasEncodingVariation(http))
            && (!headers.ContainsKey(HeaderNames.ContentEncoding) || PublicResponseDelivery.HasTransportEncoding(http))
            && !headers.ContainsKey(HeaderNames.Pragma) && !storage.Expires
            && (storage.CacheControl is not { } raw || (CacheControlHeaderValue.TryParse(raw, out var policy)
                && !policy.NoStore && !policy.Private && !policy.NoCache && policy.MaxAge != TimeSpan.Zero && policy.SharedMaxAge != TimeSpan.Zero));
    }

    public async ValueTask<string?> ReadAsync(HttpContext http, IRequestContext request, string nonce, CancellationToken cancellationToken)
    {
        if (_excluded || http.Response.HasStarted || !CanShare(http) || request.Is404 || request.Data.Count != 0
            || request.Contents.Items.Any(static item => item.IsProtected))
        {
            return null;
        }
        // 同一路径的查询钩子可能选出不同的内容。只共享相同的一页结果。
        _key = string.Concat(pathKey, "|", request.Contents.Total.ToString(CultureInfo.InvariantCulture), "|",
            editorialVersion.HasValue
                ? string.Join(',', request.Contents.Items.Select(static item => item.Id.ToString(CultureInfo.InvariantCulture)))
                : string.Join(',', request.Contents.Items.Select(static item => $"{item.Id}.{item.Version}")));
        byte[]? bytes = null;
        try
        {
            if (!revalidate)
                bytes = await store.GetAsync(_key, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            http.Response.Headers.Append("Cache-Status", "NetPress; fwd=bypass; detail=store-unavailable");
            PageOutputCacheLog.StoreFailed(logger, "读取", error);
            return null;
        }
        var offset = editorialVersion.HasValue ? sizeof(long) : 0;
        if (bytes is null || bytes.Length < NonceLength + offset
            || editorialVersion is { } current && BinaryPrimitives.ReadInt64LittleEndian(bytes) > current)
        {
            http.Response.Headers.Append("Cache-Status", "NetPress; fwd=uri-miss");
            _headers = RenderHeaders(http.Response);
            return null;
        }
        var stale = editorialVersion is { } latest && BinaryPrimitives.ReadInt64LittleEndian(bytes) < latest;
        http.Response.Headers.Append("Cache-Status", stale ? "NetPress; hit; detail=editorial-stale" : "NetPress; hit");
        if (stale)
            http.Response.Headers.CacheControl = "no-store";
        var original = Encoding.ASCII.GetString(bytes, offset, NonceLength);
        offset += NonceLength;
        var resolved = Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset).Replace(original, nonce, StringComparison.Ordinal);
        if (!stale)
        {
            _hitHtml = resolved;
            foreach (var item in request.Contents.Items)
            {
                AddTag(CacheTags.Content(item.Id));
                AddTag(CacheTags.Type(item.Type));
            }
            if (request.Term is { } term)
                AddTag(CacheTags.Term(term.Id));
            if (request.Author is { } author)
                AddTag(CacheTags.Author(author.Id));
        }
        return resolved;
    }

    public void Stage(HttpContext http, IRequestContext request, string nonce, string html)
    {
        if (_excluded || _key is null || _headers is null || nonce.Length != NonceLength || http.Response.HasStarted || !CanShare(http)
            || Encoding.UTF8.GetByteCount(html) > MaximumBytes)
        {
            return;
        }
        // 钩子加过额外响应头的页面保留逐请求渲染；复用 HTML 时不能丢掉这些副作用。
        var after = RenderHeaders(http.Response);
        if (after.Count != _headers.Count || after.Any(pair => !_headers.TryGetValue(pair.Key, out var value) || pair.Value != value))
        {
            return;
        }
        var body = nonce + html;
        var offset = editorialVersion.HasValue ? sizeof(long) : 0;
        _candidate = new byte[Encoding.UTF8.GetByteCount(body) + offset];
        _stagedHtml = html;
        if (editorialVersion is { } revision)
            BinaryPrimitives.WriteInt64LittleEndian(_candidate, revision);
        Encoding.UTF8.GetBytes(body, _candidate.AsSpan(offset));
        foreach (var item in request.Contents.Items)
        {
            AddTag(CacheTags.Content(item.Id));
            AddTag(CacheTags.Type(item.Type));
        }
        if (request.Term is { } term)
            AddTag(CacheTags.Term(term.Id));
        if (request.Author is { } author)
            AddTag(CacheTags.Author(author.Id));
    }

    private static Dictionary<string, string> RenderHeaders(HttpResponse response) =>
        response.Headers.ToDictionary(static pair => pair.Key, static pair => pair.Value.ToString(), StringComparer.OrdinalIgnoreCase);

    public ValueTask StoreAsync(HttpResponse response, CancellationToken cancellationToken)
    {
        string[] tags;
        lock (_tags)
            tags = [.. _tags];
        var expiry = rule.Lifetime;
        var source = PublicResponseDelivery.ReadSourceCacheHeaders(response.HttpContext);
        var policy = CacheControlHeaderValue.TryParse(source.CacheControl, out var parsed) ? parsed : null;
        if (policy?.MaxAge is { } maxAge && maxAge < expiry)
            expiry = maxAge;
        if (policy?.SharedMaxAge is { } sharedMaxAge && sharedMaxAge < expiry)
            expiry = sharedMaxAge;
        return store.SetAsync(_key!, _candidate!, tags, expiry, cancellationToken);
    }
}

internal static partial class PageOutputCacheLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "页面输出缓存{Operation}遇到存储故障。")]
    public static partial void StoreFailed(ILogger logger, string operation, Exception error);
}
