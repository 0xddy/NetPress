using System.Buffers.Binary;
using System.Data.Common;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
            var site = services.GetRequiredService<SiteSnapshotProvider>().Current;
            var fromHost = site.UrlFromRequest;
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
            var tagTracker = services.GetService<PageTagInvalidationTracker>();
            var tagSequenceAtStart = tagTracker?.CurrentSequence ?? 0;
            var initialHeaders = PublicPageCacheRequest.SnapshotHeaders(http.Response);
            var page = new PublicPageCacheRequest(store, key, rule, logger, retain ? generation : null, revalidate, generation, initialHeaders);
            page.AddTag(versionTag);
            foreach (var ruleTag in rule.Tags)
            {
                if (!string.IsNullOrWhiteSpace(ruleTag))
                    page.AddTag(ruleTag);
            }
            http.Features.Set<IPageCacheFeature>(page);
            try
            {
                await next(http);
                var tagsStillFresh = tagTracker is null || !page.HasInvalidatedTags(tagTracker, tagSequenceAtStart);
                if (page.HasCandidate && page.CanShare(http) && tagsStillFresh)
                {
                    try
                    {
                        if (retain)
                        {
                            // 同一保留槽位的并发写入有序。获取锁后再采样，旧请求不能覆盖新版。
                            await using var lease = await services.GetRequiredService<IDistributedLock>().AcquireAsync("netpress:page-write:" + key, http.RequestAborted);
                            if (generation == await database.ReadAsync(http.RequestAborted)
                                && (tagTracker is null || !page.HasInvalidatedTags(tagTracker, tagSequenceAtStart)))
                            {
                                await page.StoreAsync(http.Response, http.RequestAborted);
                                if (tagTracker is not null && page.TryGetInvalidatedTags(tagTracker, tagSequenceAtStart, out var invalidatedAfterStore))
                                {
                                    await EvictTagsAsync(store, invalidatedAfterStore, page.GetEvictableSpecificTags(), logger, http.RequestAborted);
                                }
                                else if (fastCache is not null && page.TryBuildFastEntry(http, entryPath, entryPathBase, entryOrigin, entryCulture, out var fastEntry))
                                {
                                    await fastCache.StoreAsync(fastEntry, http.RequestAborted);
                                    if (tagTracker is not null && page.TryGetInvalidatedTags(tagTracker, tagSequenceAtStart, out var invalidatedAfterFast))
                                    {
                                        var fallbackTags = page.GetEvictableSpecificTags();
                                        await EvictTagsAsync(store, invalidatedAfterFast, fallbackTags, logger, http.RequestAborted);
                                        await EvictFastTagsAsync(fastCache, invalidatedAfterFast, fallbackTags, http.RequestAborted);
                                    }
                                }
                            }
                        }
                        else if (generation == await database.ReadAsync(http.RequestAborted)
                            && (tagTracker is null || !page.HasInvalidatedTags(tagTracker, tagSequenceAtStart)))
                        {
                            await page.StoreAsync(http.Response, http.RequestAborted);
                            if (generation != await database.ReadAsync(http.RequestAborted))
                            {
                                await store.EvictByTagAsync(versionTag, http.RequestAborted);
                            }
                            else if (tagTracker is not null && page.TryGetInvalidatedTags(tagTracker, tagSequenceAtStart, out var invalidatedAfterStore))
                            {
                                await EvictTagsAsync(store, invalidatedAfterStore, page.GetEvictableSpecificTags(), logger, http.RequestAborted);
                            }
                            else if (fastCache is not null && page.TryBuildFastEntry(http, entryPath, entryPathBase, entryOrigin, entryCulture, out var fastEntry))
                            {
                                await fastCache.StoreAsync(fastEntry, http.RequestAborted);
                                if (tagTracker is not null && page.TryGetInvalidatedTags(tagTracker, tagSequenceAtStart, out var invalidatedAfterFast))
                                {
                                    var fallbackTags = page.GetEvictableSpecificTags();
                                    await EvictTagsAsync(store, invalidatedAfterFast, fallbackTags, logger, http.RequestAborted);
                                    await EvictFastTagsAsync(fastCache, invalidatedAfterFast, fallbackTags, http.RequestAborted);
                                }
                            }
                        }
                    }
                    catch (Exception error) when (!http.RequestAborted.IsCancellationRequested && error is IOException or UnauthorizedAccessException or DbException)
                    {
                        PageOutputCacheLog.LogFailure(logger, "写入或回收", error);
                    }
                }
                else if (fastCache is not null && page.HasHitWarmCandidate && page.CanShare(http) && tagsStillFresh
                    && page.TryBuildFastEntry(http, entryPath, entryPathBase, entryOrigin, entryCulture, out var warmEntry))
                {
                    await fastCache.StoreAsync(warmEntry, http.RequestAborted);
                    if (tagTracker is not null && page.TryGetInvalidatedTags(tagTracker, tagSequenceAtStart, out var invalidatedAfterWarm))
                    {
                        await EvictFastTagsAsync(fastCache, invalidatedAfterWarm, page.GetEvictableSpecificTags(), http.RequestAborted);
                    }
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

    private static async ValueTask EvictTagsAsync(IOutputCacheStore store, IReadOnlyList<string> invalidatedTags, IReadOnlyList<string> fallbackTags, ILogger logger, CancellationToken cancellationToken)
    {
        var targets = invalidatedTags.Count > 0 ? invalidatedTags : fallbackTags;
        foreach (var tag in targets)
        {
            try
            {
                await store.EvictByTagAsync(tag, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is not OperationCanceledException and not CacheStoreStrictException and not OutOfMemoryException)
            {
                PageOutputCacheLog.LogFailure(logger, "按标签回收", error);
            }
        }
    }

    private static async ValueTask EvictFastTagsAsync(IFastPageCache fastCache, IReadOnlyList<string> invalidatedTags, IReadOnlyList<string> fallbackTags, CancellationToken cancellationToken)
    {
        var targets = invalidatedTags.Count > 0 ? invalidatedTags : fallbackTags;
        foreach (var tag in targets)
            await fastCache.InvalidateByTagAsync(tag, cancellationToken);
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
            await services.GetRequiredService<SiteSnapshotProvider>().RefreshAsync(http.RequestAborted);
            await services.GetRequiredService<PermalinkSettingsProvider>().RefreshAsync(http.RequestAborted);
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
    long? editorialVersion, bool revalidate, long observedGeneration, Dictionary<string, string> initialHeaders) : IPageCacheFeature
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
    private readonly Dictionary<string, string> _initialHeaders = initialHeaders;
    private Dictionary<string, string>? _headers;

    public static Dictionary<string, string> SnapshotHeaders(HttpResponse response) => RenderHeaders(response);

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

    public bool TryBuildFastEntry(HttpContext http, string path, string pathBase, string origin, string culture, out FastPageCacheEntry entry)
    {
        var html = _stagedHtml ?? _hitHtml;
        if (_excluded || html is null)
        {
            entry = null!;
            return false;
        }

        var lifetime = EffectiveLifetime(http);
        if (lifetime <= TimeSpan.Zero)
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
            Lifetime = lifetime,
            StaleWhileRevalidate = editorialVersion.HasValue
                ? (rule.StaleWhileRevalidate > TimeSpan.Zero ? rule.StaleWhileRevalidate : lifetime)
                : TimeSpan.Zero,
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

    public bool HasInvalidatedTags(PageTagInvalidationTracker tracker, long sinceSequence)
    {
        lock (_tags)
        {
            return tracker.WasInvalidatedSince(_tags, sinceSequence);
        }
    }

    public bool TryGetInvalidatedTags(PageTagInvalidationTracker tracker, long sinceSequence, out IReadOnlyList<string> invalidated)
    {
        lock (_tags)
        {
            return tracker.TryGetInvalidatedTags(_tags, sinceSequence, out invalidated);
        }
    }

    public IReadOnlyList<string> GetEvictableSpecificTags()
    {
        lock (_tags)
        {
            return [.. _tags.Where(static tag =>
                tag != CacheTags.Contents
                && tag != CacheTags.Shell
                && tag != CacheTags.Theme
                && !tag.StartsWith("netpress.page-version:", StringComparison.Ordinal))];
        }
    }

    public async ValueTask<string?> ReadAsync(HttpContext http, IRequestContext request, string nonce, CancellationToken cancellationToken)
    {
        var custom = request as FluidPageRenderer.CustomRequest;
        var customCacheable = custom is { Cacheable: true };
        if (_excluded || http.Response.HasStarted || !CanShare(http) || request.Is404
            || (!customCacheable && request.Data.Count != 0)
            || (customCacheable && http.Request.QueryString.HasValue)
            || request.Contents.Items.Any(static item => item.IsProtected))
        {
            return null;
        }
        // 同一路径的查询钩子可能选出不同的内容。只共享相同的一页结果；自定义公开页按路径与模板隔离。
        _key = customCacheable
            ? string.Concat(pathKey, "|custom|", Uri.EscapeDataString(request.Route.Template ?? ""))
            : string.Concat(pathKey, "|", request.Contents.Total.ToString(CultureInfo.InvariantCulture), "|",
                editorialVersion.HasValue
                    ? string.Join(',', request.Contents.Items.Select(static item => item.Id.ToString(CultureInfo.InvariantCulture)))
                    : string.Join(',', request.Contents.Items.Select(static item => $"{item.Id}.{item.Version}")));
        byte[]? bytes = null;
        try
        {
            if (!revalidate)
                bytes = await store.GetAsync(_key, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is IOException or UnauthorizedAccessException)
        {
            http.Response.Headers.Append("Cache-Status", "NetPress; fwd=bypass; detail=store-unavailable");
            PageOutputCacheLog.LogFailure(logger, "读取", error);
            return null;
        }
        var offset = editorialVersion.HasValue ? sizeof(long) : 0;
        if (bytes is null || bytes.Length < NonceLength + offset
            || editorialVersion is { } current && BinaryPrimitives.ReadInt64LittleEndian(bytes) > current)
        {
            http.Response.Headers.Append("Cache-Status", "NetPress; fwd=uri-miss");
            if (customCacheable)
            {
                // 插件公开页在进入渲染器前若主动设置额外响应头（如 X-Robots-Tag），必须与管线入口快照比对，避免被 L2/L0 静默剥离。
                _headers = new Dictionary<string, string>(_initialHeaders, StringComparer.OrdinalIgnoreCase);
                if (http.Response.Headers.TryGetValue("Cache-Status", out var statusValue))
                    _headers["Cache-Status"] = statusValue.ToString();
                if (http.Response.Headers.TryGetValue(HeaderNames.Vary, out var varyValue))
                    _headers[HeaderNames.Vary] = varyValue.ToString();
            }
            else
            {
                _headers = RenderHeaders(http.Response);
            }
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
            if (custom is not null)
            {
                foreach (var customTag in custom.CacheTags)
                {
                    if (!string.IsNullOrWhiteSpace(customTag))
                        AddTag(customTag);
                }
            }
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
        var expiry = EffectiveLifetime(response.HttpContext);
        if (expiry <= TimeSpan.Zero)
            return ValueTask.CompletedTask;
        return store.SetAsync(_key!, _candidate!, tags, expiry, cancellationToken);
    }

    private TimeSpan EffectiveLifetime(HttpContext http)
    {
        var expiry = rule.Lifetime;
        var source = PublicResponseDelivery.ReadSourceCacheHeaders(http);
        var policy = CacheControlHeaderValue.TryParse(source.CacheControl, out var parsed) ? parsed : null;
        if (policy?.MaxAge is { } maxAge && maxAge < expiry)
            expiry = maxAge;
        if (policy?.SharedMaxAge is { } sharedMaxAge && sharedMaxAge < expiry)
            expiry = sharedMaxAge;
        return expiry;
    }
}

internal static partial class PageOutputCacheLog
{
    public static void LogFailure(ILogger logger, string operation, Exception error)
    {
        if (error is CacheStoreUnavailableException { IsCircuitOpen: true })
            StoreBypassed(logger, operation, error);
        else
            StoreFailed(logger, operation, error);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "页面输出缓存{Operation}遇到存储故障。")]
    public static partial void StoreFailed(ILogger logger, string operation, Exception error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "页面输出缓存{Operation}因后端熔断已旁路：{Message}")]
    private static partial void StoreBypassed(ILogger logger, string operation, string message);

    private static void StoreBypassed(ILogger logger, string operation, Exception error) =>
        StoreBypassed(logger, operation, error.Message);
}

/// <summary>记录当前 Shell 内每个页面标签最近一次主动失效的单调序号，防止在途旧渲染在失效后重新回填 L2 或 L0；超过容量上限时自动压缩并推进保底水位以防内存泄漏。</summary>
internal sealed class PageTagInvalidationTracker
{
    private const int MaxTrackedTags = 16384;
    private const int KeepRecentWindow = 8192;
    private readonly Lock _compactGate = new();
    private long _sequence;
    private long _floorSequence;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _tagSequences = new(StringComparer.Ordinal);

    public long CurrentSequence => Volatile.Read(ref _sequence);

    public long RecordInvalidation(string tag)
    {
        var next = Interlocked.Increment(ref _sequence);
        _tagSequences.AddOrUpdate(tag, static (_, value) => value, static (_, current, value) => Math.Max(current, value), next);
        if (_tagSequences.Count > MaxTrackedTags)
        {
            Compact(next);
        }

        return next;
    }

    public bool WasInvalidatedSince(IEnumerable<string> tags, long sinceSequence)
    {
        if (sinceSequence < Volatile.Read(ref _floorSequence))
            return true;
        if (Volatile.Read(ref _sequence) == sinceSequence)
            return false;
        foreach (var tag in tags)
        {
            if (_tagSequences.TryGetValue(tag, out var invalidatedAt) && invalidatedAt > sinceSequence)
                return true;
        }

        // 二次检查水位：防止压缩线程先提升水位并移除旧键与本次扫描并发交错。
        return sinceSequence < Volatile.Read(ref _floorSequence);
    }

    public bool TryGetInvalidatedTags(IEnumerable<string> tags, long sinceSequence, out IReadOnlyList<string> invalidated)
    {
        var floorExceeded = sinceSequence < Volatile.Read(ref _floorSequence);
        if (!floorExceeded && Volatile.Read(ref _sequence) == sinceSequence)
        {
            invalidated = [];
            return false;
        }

        List<string>? matches = null;
        foreach (var tag in tags)
        {
            if (_tagSequences.TryGetValue(tag, out var invalidatedAt) && invalidatedAt > sinceSequence)
            {
                matches ??= [];
                matches.Add(tag);
            }
        }

        if (matches is not null)
        {
            invalidated = matches;
            return true;
        }

        invalidated = [];
        return floorExceeded || sinceSequence < Volatile.Read(ref _floorSequence);
    }

    private void Compact(long latestSequence)
    {
        lock (_compactGate)
        {
            if (_tagSequences.Count <= MaxTrackedTags)
                return;

            var cutoff = Math.Max(Volatile.Read(ref _floorSequence), latestSequence - KeepRecentWindow);
            // 必须先公布新保底水位，再物理删除旧键，确保并发扫描绝不会同时漏读键与新水位。
            Volatile.Write(ref _floorSequence, cutoff);
            foreach (var pair in _tagSequences)
            {
                if (pair.Value <= cutoff)
                    _tagSequences.TryRemove(new KeyValuePair<string, long>(pair.Key, pair.Value));
            }
        }
    }
}

/// <summary>同步驱逐默认与激活的具名输出缓存存储（L2）以及入口极速缓存（L0），对单个存储故障做隔离，并以两段在途失效栅栏保证单节点线性一致。</summary>
internal sealed class PublicPageCacheInvalidator(
    IServiceProvider services,
    PageTagInvalidationTracker tracker,
    ILogger<PublicPageCacheInvalidator> logger) : IPublicPageCacheInvalidator
{
    public async ValueTask InvalidateByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        // 第 1 阶段栅栏：拦住在失效前已开始、尚未落盘 L2 的在途旧渲染。
        tracker.RecordInvalidation(tag);

        ExceptionDispatchInfo? strictError = null;
        try
        {
            if (services.GetService<IOutputCacheStore>() is { } defaultStore)
            {
                await TryEvictAsync(defaultStore, tag, err => strictError ??= err, cancellationToken);
            }

            var activeKeyedStores = await ResolveActiveKeyedStoresAsync();
            foreach (var registration in services.GetServices<CacheStoreRegistration<IOutputCacheStore>>())
            {
                await TryEvictRegistrationAsync(registration, activeKeyedStores, tag, err => strictError ??= err, cancellationToken);
            }
        }
        finally
        {
            // 第 2 阶段栅栏（位于 L2 物理驱逐完成后、L0 驱逐前）：拦住在 L2 物理删除前刚命中旧 L2 并企图回暖 L0 的并发读请求。
            tracker.RecordInvalidation(tag);

            if (!cancellationToken.IsCancellationRequested && services.GetService<IFastPageCache>() is { } fastCache)
            {
                try
                {
                    await fastCache.InvalidateByTagAsync(tag, cancellationToken);
                }
                catch (Exception error) when (ShouldIsolate(error, cancellationToken))
                {
                    PageOutputCacheLog.LogFailure(logger, "按标签驱逐入口缓存", error);
                }
            }
        }

        strictError?.Throw();
    }

    private async ValueTask<HashSet<string>?> ResolveActiveKeyedStoresAsync()
    {
        await using var scope = services.CreateAsyncScope();
        var policies = scope.ServiceProvider.GetServices<IPublicPageCachePolicy>().ToArray();
        if (policies.Length == 0)
            return null;

        HashSet<string> active = new(StringComparer.Ordinal);
        foreach (var policy in policies)
        {
            try
            {
                if (policy.GetActiveStoreKeys() is not { } declared)
                    return null;
                foreach (var key in declared)
                {
                    if (!string.IsNullOrWhiteSpace(key))
                        active.Add(key);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                return null;
            }
        }

        return active;
    }

    private async ValueTask TryEvictRegistrationAsync(
        CacheStoreRegistration<IOutputCacheStore> registration,
        HashSet<string>? activeKeyedStores,
        string tag,
        Action<ExceptionDispatchInfo> recordStrict,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!registration.IsConfigured)
                return;
            if (activeKeyedStores is not null && !activeKeyedStores.Contains(registration.Name))
                return;
            if (services.GetKeyedService<IOutputCacheStore>(registration.Name) is { } keyedStore)
            {
                await TryEvictAsync(keyedStore, tag, recordStrict, cancellationToken);
            }
        }
        catch (CacheStoreStrictException error)
        {
            recordStrict(ExceptionDispatchInfo.Capture(error));
        }
        catch (Exception error) when (ShouldIsolate(error, cancellationToken))
        {
            PageOutputCacheLog.LogFailure(logger, "按标签驱逐", error);
        }
    }

    private async ValueTask TryEvictAsync(
        IOutputCacheStore store,
        string tag,
        Action<ExceptionDispatchInfo> recordStrict,
        CancellationToken cancellationToken)
    {
        try
        {
            await store.EvictByTagAsync(tag, cancellationToken);
        }
        catch (CacheStoreStrictException error)
        {
            recordStrict(ExceptionDispatchInfo.Capture(error));
        }
        catch (Exception error) when (ShouldIsolate(error, cancellationToken))
        {
            PageOutputCacheLog.LogFailure(logger, "按标签驱逐", error);
        }
    }

    private static bool ShouldIsolate(Exception error, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && error is not OperationCanceledException
        && error is not CacheStoreStrictException
        && error is not OutOfMemoryException;
}
