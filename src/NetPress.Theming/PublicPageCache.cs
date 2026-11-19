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
using NetPress.Kernel.Shells;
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
            if (!PublicReadCache.AllowsRequest(http) || !listed && !pagesInstalled && !readsInstalled)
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
            if (database is null || rule is null && (shared is null || reads is null ||
                (await reads.SelectRuleAsync(PublicReadAreas.Fragment, http, http.RequestAborted)).Rule is null))
            {
                await next(http);
                return;
            }
            var generation = await database.ReadAsync(http.RequestAborted);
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
            var scope = shared is null ? legacyShellKey : FormattableString.Invariant($"page:v2|{site.Uid:N}|{context.Descriptor.Version}");
            var versionKey = string.Concat(scope, "|", generation.ToString(CultureInfo.InvariantCulture));
            var versionTag = "netpress.page-version:" + versionKey;
            var key = string.Join('|', versionKey, rule.Partition,
                Uri.EscapeDataString(req.PathBase.ToString()), Uri.EscapeDataString(req.Path.ToString()),
                fromHost ? $"{req.Scheme}://{req.Host}" : "", CultureInfo.CurrentUICulture.Name);
            var page = new PublicPageCacheRequest(store, key, rule, logger);
            page.AddTag(versionTag);
            http.Features.Set<IPageCacheFeature>(page);
            try
            {
                await next(http);
                if (page.HasCandidate && page.CanShare(http) && generation == await database.ReadAsync(http.RequestAborted))
                {
                    try
                    {
                        await page.StoreAsync(http.Response, http.RequestAborted);
                        // 共享后端的写入可能跨越一次清理。仅回收写入时已经退役的那一代。
                        if (generation != await database.ReadAsync(http.RequestAborted))
                            await store.EvictByTagAsync(versionTag, http.RequestAborted);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        PageOutputCacheLog.StoreFailed(logger, "写入或回收", error);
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
internal sealed class PublicPageCacheRequest(IOutputCacheStore store, string pathKey, PublicPageCacheRule rule, ILogger logger) : IPageCacheFeature
{
    private const int NonceLength = 32;
    private const int MaximumBytes = 256 * 1024;
    private string? _key;
    private byte[]? _candidate;
    private readonly HashSet<string> _tags = new(StringComparer.Ordinal) { CacheTags.Contents, CacheTags.Shell, CacheTags.Theme };
    private volatile bool _excluded;
    private Dictionary<string, string>? _headers;

    public bool HasCandidate => !_excluded && _candidate is not null;

    public void Exclude() => _excluded = true;

    public void AddTag(string tag)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        lock (_tags)
            _tags.Add(tag);
    }

    public bool CanShare(HttpContext http)
    {
        var response = http.Response;
        var headers = response.Headers;
        return !http.User.Identities.Any(static identity => identity.IsAuthenticated) && PublicReadCache.AllowsCookies(http.Request, rule.PublicCookies)
            && !http.Request.Headers.ContainsKey(HeaderNames.Authorization) && response.StatusCode == StatusCodes.Status200OK && !headers.ContainsKey(HeaderNames.SetCookie)
            // 公开 Cookie 已进入分区，带授权的请求已回源。
            && headers.GetCommaSeparatedValues(HeaderNames.Vary).All(value =>
                string.Equals(value, HeaderNames.Cookie, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, HeaderNames.Authorization, StringComparison.OrdinalIgnoreCase) || rule.VaryByHeaders.Contains(value, StringComparer.OrdinalIgnoreCase))
            && !headers.ContainsKey(HeaderNames.ContentEncoding)
            && !headers.ContainsKey(HeaderNames.Pragma) && !headers.ContainsKey(HeaderNames.Expires)
            && (!headers.TryGetValue(HeaderNames.CacheControl, out var raw) || (CacheControlHeaderValue.TryParse(raw.ToString(), out var policy)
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
            string.Join(',', request.Contents.Items.Select(static item => $"{item.Id}.{item.Version}")));
        byte[]? bytes;
        try
        {
            bytes = await store.GetAsync(_key, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            http.Response.Headers.Append("Cache-Status", "NetPress; fwd=bypass; detail=store-unavailable");
            PageOutputCacheLog.StoreFailed(logger, "读取", error);
            return null;
        }
        if (bytes is null || bytes.Length < NonceLength)
        {
            http.Response.Headers.Append("Cache-Status", "NetPress; fwd=uri-miss");
            _headers = RenderHeaders(http.Response);
            return null;
        }
        http.Response.Headers.Append("Cache-Status", "NetPress; hit");
        var original = Encoding.ASCII.GetString(bytes, 0, NonceLength);
        return Encoding.UTF8.GetString(bytes, NonceLength, bytes.Length - NonceLength).Replace(original, nonce, StringComparison.Ordinal);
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
        _candidate = Encoding.UTF8.GetBytes(nonce + html);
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
        var policy = response.GetTypedHeaders().CacheControl;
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
