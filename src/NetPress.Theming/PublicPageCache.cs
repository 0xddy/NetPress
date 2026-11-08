using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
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
        var shellKey = Guid.NewGuid().ToString("N");
        app.Use(async (http, next) =>
        {
            var req = http.Request;
            if (!_paths.Contains(req.Path.Value ?? "") || !HttpMethods.IsGet(req.Method)
                || http.User.Identities.Any(static identity => identity.IsAuthenticated) || req.QueryString.HasValue
                || req.Headers.ContainsKey(HeaderNames.Cookie) || req.Headers.ContainsKey(HeaderNames.Authorization)
                || req.Headers.ContainsKey(HeaderNames.Range) || req.Headers.ContainsKey(HeaderNames.CacheControl)
                || req.Headers.ContainsKey(HeaderNames.Pragma)
                || req.Headers.Keys.Any(static key => key.StartsWith("If-", StringComparison.OrdinalIgnoreCase))
                || http.RequestServices.GetService<DatabaseCacheRevision>() is not { } database)
            {
                await next(http);
                return;
            }

            var store = http.RequestServices.GetRequiredService<IOutputCacheStore>();
            var fromHost = http.RequestServices.GetRequiredService<IOptions<SiteOptions>>().Value.UrlFromRequest;
            var generation = await database.ReadAsync(http.RequestAborted);
            await http.RequestServices.GetRequiredService<PublicPageCacheState>().RefreshAsync(http, generation);
            var key = string.Join('|', shellKey, generation.ToString(CultureInfo.InvariantCulture),
                Uri.EscapeDataString((req.PathBase + req.Path).ToString()), fromHost ? $"{req.Scheme}://{req.Host}" : "",
                CultureInfo.CurrentUICulture.Name);
            var page = new PublicPageCacheRequest(store, key);
            http.Features.Set<IPageCacheFeature>(page);
            try
            {
                await next(http);
                if (page.HasCandidate && PublicPageCacheRequest.CanShare(http) && generation == await database.ReadAsync(http.RequestAborted))
                    await page.StoreAsync(http.Response, http.RequestAborted);
            }
            finally
            {
                http.Features.Set<IPageCacheFeature>(null);
            }
        });
    }
}

/// <summary>整页重新渲染前，同步本 Shell 内长于请求寿命的站点快照、模板和主题设置。</summary>
internal sealed class PublicPageCacheState : IDisposable
{
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private long _generation;

    public async Task RefreshAsync(HttpContext http, long generation)
    {
        if (Volatile.Read(ref _generation) >= generation)
            return;
        await _refresh.WaitAsync(http.RequestAborted);
        try
        {
            if (_generation >= generation)
                return;
            var services = http.RequestServices;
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
internal sealed class PublicPageCacheRequest(IOutputCacheStore store, string pathKey) : IPageCacheFeature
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

    public static bool CanShare(HttpContext http)
    {
        var response = http.Response;
        var headers = response.Headers;
        return !http.User.Identities.Any(static identity => identity.IsAuthenticated) && !http.Request.Headers.ContainsKey(HeaderNames.Cookie)
            && !http.Request.Headers.ContainsKey(HeaderNames.Authorization) && response.StatusCode == StatusCodes.Status200OK && !headers.ContainsKey(HeaderNames.SetCookie)
            // 管线已经拒绝 Cookie 与 Authorization；这两项 Vary 仍允许在匿名分区内复用。
            && headers.GetCommaSeparatedValues(HeaderNames.Vary).All(static value =>
                string.Equals(value, HeaderNames.Cookie, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, HeaderNames.Authorization, StringComparison.OrdinalIgnoreCase))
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
        var bytes = await store.GetAsync(_key, cancellationToken);
        if (bytes is null || bytes.Length < NonceLength)
        {
            _headers = RenderHeaders(http.Response);
            return null;
        }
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
        var lifetime = TimeSpan.FromMinutes(1);
        var policy = response.GetTypedHeaders().CacheControl;
        if (policy?.MaxAge is { } maxAge && maxAge < lifetime)
            lifetime = maxAge;
        if (policy?.SharedMaxAge is { } sharedMaxAge && sharedMaxAge < lifetime)
            lifetime = sharedMaxAge;
        return store.SetAsync(_key!, _candidate!, tags, lifetime, cancellationToken);
    }
}
