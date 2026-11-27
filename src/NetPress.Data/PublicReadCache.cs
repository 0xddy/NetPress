using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using NetPress.Caching;
using NetPress.Kernel.Shells;
using NetPress.Plugins;

namespace NetPress.Data;

/// <summary>将公开读取绑定到站点的已提交版本，沿用匿名页面的存储和分区契约。</summary>
public sealed class PublicReadCache(IServiceProvider services, IEnumerable<IPublicReadCachePolicy> policies) : IPublicReadCache
{
    private readonly IPublicReadCachePolicy[] _policies = [.. policies];
    private long? _renderGeneration;

    /// <summary>在前台路由读取页面数据之前记录公开版本。片段不能用旧的页面数据回填在途提交产生的新版本。</summary>
    public void BeginRender(long generation) => _renderGeneration = generation;

    /// <summary>按可选策略打开一次读取。条目保留读取前的版本，失效中的结果不能回填新版本。</summary>
    public ValueTask<Entry?> OpenAsync(string area, string key, CancellationToken cancellationToken) => OpenAsync(area, key, null, cancellationToken);

    async ValueTask<IPublicReadEntry?> IPublicReadCache.OpenAsync(string area, string key, string? group, CancellationToken cancellationToken) =>
        await OpenAsync(area, key, group, cancellationToken);

    /// <summary>在指定的组内打开条目。组版本与数据采用同一存储。</summary>
    public async ValueTask<Entry?> OpenAsync(string area, string key, string? group, CancellationToken cancellationToken) =>
        (await SelectAsync(area, key, group, cancellationToken)).Entry;

    /// <summary>区分未配置共享策略和策略要求回源，供已有进程内缓存的调用者保留原有行为。</summary>
    public async ValueTask<(bool Managed, Entry? Entry)> SelectAsync(string area, string key, string? group, CancellationToken cancellationToken)
    {
        if (services.GetService<IHttpContextAccessor>()?.HttpContext is not { } http)
            return (false, null);
        var (managed, selected) = await SelectRuleAsync(area, http, cancellationToken);
        if (selected is null)
            return (managed, null);

        var store = selected.StoreKey is { } name ? services.GetKeyedService<IOutputCacheStore>(name) : services.GetService<IOutputCacheStore>();
        var revision = services.GetKeyedService<DatabaseCacheRevision>(typeof(IPublicPageRevisionProvider));
        if (store is null || revision is null)
            return (true, null);
        var uid = services.GetRequiredService<SiteSnapshotProvider>().Current.Uid;
        if (uid == Guid.Empty)
            return (true, null);
        long generation;
        try
        {
            generation = area == PublicReadAreas.Fragment && _renderGeneration is { } rendering ? rendering : await revision.ReadAsync(cancellationToken);
        }
        catch (DbException) when (!cancellationToken.IsCancellationRequested)
        {
            return (true, null);
        }
        string? groupVersion = null;
        if (group is not null)
        {
            try
            {
                groupVersion = await GroupVersionAsync(store, uid, area, group, false, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is IOException or UnauthorizedAccessException)
            {
                return (true, null);
            }
        }
        var req = http.Request;
        string[] parts = [uid.ToString("N"), services.GetRequiredService<ShellBuildContext>().Descriptor.Version.ToString(CultureInfo.InvariantCulture),
            generation.ToString(CultureInfo.InvariantCulture), area, selected.Partition, req.Scheme, req.Host.Value ?? "", req.PathBase.Value ?? "",
            req.Path.Value ?? "", req.QueryString.Value ?? "", CultureInfo.CurrentUICulture.Name, group ?? "", groupVersion ?? "", key];
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));
        return (true, new Entry(store, "netpress:public-read:v1:" + hash, selected, revision, generation, http));
    }

    /// <summary>选择区域策略，区分未参与和要求回源。主题可在读取页面数据前确定是否需要同步路由与模板。</summary>
    public async ValueTask<(bool Managed, PublicPageCacheRule? Rule)> SelectRuleAsync(string area, HttpContext http, CancellationToken cancellationToken)
    {
        if (_policies.Length == 0)
            return (false, null);
        var rules = new List<PublicPageCacheRule>();
        foreach (var policy in _policies)
        {
            if (await policy.EvaluateAsync(area, http, cancellationToken) is { } rule)
                rules.Add(rule);
        }
        if (rules.Count == 0)
            return (false, null);
        if (area == PublicReadAreas.Query && (System.Transactions.Transaction.Current is not null || services.GetService<NetPressDbContext>()?.Database.CurrentTransaction is not null)
            || !AllowsRequest(http, area == PublicReadAreas.Rest) || !AllowsResponse(http.Response)
            || Combine(rules) is not { } selected || !AllowsCookies(http.Request, selected.PublicCookies))
        {
            return (true, null);
        }
        return (true, selected);
    }

    /// <summary>合并公开读取规则。分区组合，期限取最短，存储选择须一致。</summary>
    public static PublicPageCacheRule? Combine(IReadOnlyList<PublicPageCacheRule> rules)
    {
        if (rules.Count == 0 || rules.Any(static r => r.Lifetime <= TimeSpan.Zero))
            return null;
        var stores = rules.Select(static r => r.StoreKey).OfType<string>().Distinct(StringComparer.Ordinal).Take(2).ToArray();
        if (stores.Length > 1)
            return null;
        return new PublicPageCacheRule(rules.Min(static r => r.Lifetime), string.Join(',', rules.Select(static r => Uri.EscapeDataString(r.Partition))))
        {
            StoreKey = stores.FirstOrDefault(),
            PublicCookies = rules.Skip(1).Aggregate(rules[0].PublicCookies, static (names, r) => names.Intersect(r.PublicCookies, StringComparer.Ordinal).ToArray()),
            VaryByHeaders = rules.SelectMany(static r => r.VaryByHeaders).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            KeepDuringEditorialChanges = rules.All(static r => r.KeepDuringEditorialChanges),
            StaleWhileRevalidate = rules.All(static r => r.StaleWhileRevalidate > TimeSpan.Zero)
                ? rules.Min(static r => r.StaleWhileRevalidate)
                : TimeSpan.Zero,
            Tags = rules.SelectMany(static r => r.Tags).Distinct(StringComparer.Ordinal).ToArray(),
        };
    }

    /// <summary>只考虑无身份的常规 GET。条件请求交回正常端点处理。</summary>
    public static bool AllowsRequest(HttpContext http, bool allowHead = false, bool allowRevalidation = false)
    {
        var req = http.Request;
        return (HttpMethods.IsGet(req.Method) || allowHead && HttpMethods.IsHead(req.Method)) && !http.User.Identities.Any(static i => i.IsAuthenticated)
            && !req.Headers.ContainsKey(HeaderNames.Authorization) && !req.Headers.ContainsKey(HeaderNames.Range)
            && (!req.Headers.ContainsKey(HeaderNames.CacheControl) || allowRevalidation && IsRevalidation(req))
            && !req.Headers.ContainsKey(HeaderNames.Pragma)
            && !req.Headers.Keys.Any(static k => k.StartsWith("If-", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>整页重新验证使用普通的匿名 GET 及明确的 no-cache 指令。</summary>
    public static bool IsRevalidation(HttpRequest request) =>
        string.Equals(request.Headers.CacheControl.ToString().Trim(), "no-cache", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async ValueTask InvalidateGroupAsync(string area, string group, string? storeKey, CancellationToken cancellationToken = default)
    {
        var store = storeKey is null ? services.GetService<IOutputCacheStore>() : services.GetKeyedService<IOutputCacheStore>(storeKey);
        var uid = services.GetRequiredService<SiteSnapshotProvider>().Current.Uid;
        if (store is null || uid == Guid.Empty)
            throw new IOException("本站尚未配置此公开缓存存储。");
        await GroupVersionAsync(store, uid, area, group, true, cancellationToken);
    }

    private async ValueTask<string> GroupVersionAsync(IOutputCacheStore store, Guid uid, string area, string group, bool invalidate, CancellationToken ct)
    {
        var key = "np:read-group:" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { uid.ToString("N"), area, group })));
        if (!invalidate && await store.GetAsync(key, ct) is { Length: 16 } found)
            return Convert.ToHexStringLower(found);
        await using var lease = await services.GetRequiredService<IDistributedLock>().AcquireAsync(key, ct);
        if (!invalidate && await store.GetAsync(key, ct) is { Length: 16 } existing)
            return Convert.ToHexStringLower(existing);
        var version = Guid.NewGuid().ToByteArray();
        await store.SetAsync(key, version, null, TimeSpan.FromDays(7), ct);
        return Convert.ToHexStringLower(version);
    }

    /// <summary>带 Cookie 的请求须逐一在当前分区登记。平台身份、预览及密码 Cookie 始终交给源站。</summary>
    public static bool AllowsCookies(HttpRequest request, IReadOnlyList<string> names) =>
        !request.Headers.ContainsKey(HeaderNames.Cookie) || names.Count > 0 && request.Cookies.Count > 0
        && request.Cookies.Keys.All(name => names.Contains(name, StringComparer.Ordinal)
            && !name.StartsWith("np_", StringComparison.OrdinalIgnoreCase)
            && !name.StartsWith("np.", StringComparison.OrdinalIgnoreCase)
            && !name.StartsWith(".AspNetCore", StringComparison.OrdinalIgnoreCase)
            && !name.StartsWith("netpress", StringComparison.OrdinalIgnoreCase));

    /// <summary>检查公开读取的响应可见性。</summary>
    public static bool AllowsResponse(HttpResponse response) =>
        response.StatusCode == StatusCodes.Status200OK && !response.Headers.ContainsKey(HeaderNames.SetCookie)
        && (!response.Headers.TryGetValue(HeaderNames.CacheControl, out var raw) || (CacheControlHeaderValue.TryParse(raw.ToString(), out var policy)
            && !policy.NoStore && !policy.Private && !policy.NoCache && policy.MaxAge != TimeSpan.Zero && policy.SharedMaxAge != TimeSpan.Zero));

    /// <summary>单次公开读取的字节条目。</summary>
    public sealed class Entry : IPublicReadEntry
    {
        private readonly IOutputCacheStore _store;
        private readonly string _key;
        private readonly PublicPageCacheRule _rule;
        private readonly DatabaseCacheRevision _revision;
        private readonly long _generation;
        private readonly HttpContext _http;

        internal Entry(IOutputCacheStore store, string key, PublicPageCacheRule rule, DatabaseCacheRevision revision, long generation, HttpContext http) =>
            (_store, _key, _rule, _revision, _generation, _http) = (store, key, rule, revision, generation, http);

        /// <summary>已经纳入所选分区的请求头。</summary>
        public IReadOnlyList<string> VaryByHeaders => _rule.VaryByHeaders;

        /// <summary>后端不可用时返回未命中，调用方继续正常读取。</summary>
        public async ValueTask<byte[]?> ReadAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await _store.GetAsync(_key, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>写入仍然公开且来源版本一致的结果。存储故障不影响原响应。</summary>
        public async ValueTask WriteAsync(byte[] value, CancellationToken cancellationToken)
        {
            if (value.Length > 512 * 1024 || !AllowsResponse(_http.Response) || !AllowsCookies(_http.Request, _rule.PublicCookies)
                || _http.User.Identities.Any(static i => i.IsAuthenticated))
            {
                return;
            }

            try
            {
                if (_generation == await _revision.ReadAsync(cancellationToken))
                {
                    var ttl = _rule.Lifetime;
                    if (_http.Response.GetTypedHeaders().CacheControl is { } control)
                    {
                        if (control.MaxAge is { } max && max < ttl)
                            ttl = max;
                        if (control.SharedMaxAge is { } shared && shared < ttl)
                            ttl = shared;
                    }
                    await _store.SetAsync(_key, value, null, ttl, cancellationToken);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is IOException or UnauthorizedAccessException or DbException)
            {
                // 派生结果可重算，原读取已经成功。
            }
        }
    }
}
