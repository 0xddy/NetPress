using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Networking;
using NetPress.Kernel.Plugins;
using NetPress.Plugins;
using NuGet.Versioning;

namespace NetPress.Kernel.Packages;

/// <summary>静态应用市场索引拉取失败（网络、状态码或协议错误）；供更新器区分「源不可用」与「没有更新」。</summary>
internal sealed class MarketplaceFeedException(string message, Exception? inner = null, string errorCode = "source", string? sourceName = null) : Exception(message, inner)
{
    /// <summary>机器可读错误码（<c>source</c>、<c>url</c>、<c>private-address</c>）。</summary>
    public string ErrorCode { get; } = errorCode;

    /// <summary>发生错误的市场源名称。</summary>
    public string? SourceName { get; } = sourceName;
}

/// <summary>
/// 静态应用市场源适配器（<c>netpress-marketplace/v1</c>）：
/// 使用独立的公网 HTTPS 安全客户端（不服从全局 <c>AllowPrivatePackageUrls</c>），按 <c>(源配置, URI)</c> 做单飞 ETag 缓存与过期宽限降级，
/// 提供本地中英文搜索、宿主版本兼容选版、单包详情按需加载与强制 SHA-256 锁定下载。
/// </summary>
internal sealed class MarketplaceFeed(IOptions<PluginOptions> options, TimeProvider time, ILogger logger) : IDisposable
{
    private const string IndexSchema = "netpress-marketplace/v1";
    private const string DetailSchema = "netpress-marketplace-detail/v1";
    private const long MaxIndexBytes = 5 * 1024 * 1024;
    private const long MaxDetailBytes = 1 * 1024 * 1024;
    private const int MaxRedirects = 5;
    private static readonly TimeSpan DefaultMetadataTimeout = TimeSpan.FromSeconds(15);

    private readonly Lock _httpGate = new();
    private HttpClient? _http;
    private bool _disposed;

    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<CacheEntry>> _inflight = new(StringComparer.Ordinal);

    /// <summary>测试用：返回 <see langword="true"/> 的端点放行本机回环（与 <see cref="PackagePipeline.TreatAsPublic"/> 对齐）。</summary>
    internal Func<IPEndPoint, bool>? TreatAsPublic { get; set; }

    /// <summary>搜索或浏览市场目录（空关键词返回精选优先列表）。</summary>
    public async Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(
        PluginSourceOptions source,
        string query,
        int take,
        string? packageType,
        string? tag,
        string? category,
        CancellationToken cancellationToken)
    {
        var loaded = await LoadIndexAsync(source, cancellationToken);
        var wantedKind = string.Equals(packageType, PackagePipeline.ThemePackageType, StringComparison.OrdinalIgnoreCase)
            || string.Equals(tag, PackagePipeline.ThemeTag, StringComparison.OrdinalIgnoreCase)
            ? "theme"
            : "plugin";

        var tokens = (query ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var limit = Math.Clamp(take, 1, 100);
        var scored = new List<(int Score, bool Featured, DateTimeOffset UpdatedAt, string Id, PluginPackageInfo Info)>();

        foreach (var pkg in loaded.Index.Packages)
        {
            if (!string.Equals(pkg.Kind, wantedKind, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(category) && !string.Equals(pkg.Category, category.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var score = ScorePackage(pkg, tokens);
            if (tokens.Length > 0 && score <= 0)
            {
                continue;
            }

            var displayVersion = SelectDisplayVersion(pkg.Versions);
            if (displayVersion is null)
            {
                continue;
            }

            var info = ToPackageInfo(source.Name, loaded.BaseUri, pkg, displayVersion);
            scored.Add((score, pkg.Featured, pkg.UpdatedAt ?? displayVersion.PublishedAt ?? DateTimeOffset.MinValue, pkg.Id, info));
        }

        return tokens.Length > 0
            ? [.. scored.OrderByDescending(static x => x.Score).ThenByDescending(static x => x.Featured).ThenByDescending(static x => x.UpdatedAt).ThenBy(static x => x.Id, StringComparer.Ordinal).Take(limit).Select(static x => x.Info)]
            : [.. scored.OrderByDescending(static x => x.Featured).ThenByDescending(static x => x.UpdatedAt).ThenBy(static x => x.Id, StringComparer.Ordinal).Take(limit).Select(static x => x.Info)];
    }

    /// <summary>获取市场索引声明的分类清单。</summary>
    public async Task<IReadOnlyList<MarketplaceCategoryInfo>> GetCategoriesAsync(PluginSourceOptions source, CancellationToken cancellationToken)
    {
        var loaded = await LoadIndexAsync(source, cancellationToken);
        return [.. loaded.Index.Categories.Select(static c => new MarketplaceCategoryInfo(c.Id, c.Name, c.NameEn))];
    }

    /// <summary>列出指定包在市场索引中的全部版本摘要（含宿主兼容约束与校验摘要）。</summary>
    public async Task<IReadOnlyList<PluginPackageInfo>> VersionsAsync(PluginSourceOptions source, string packageId, CancellationToken cancellationToken)
    {
        var loaded = await LoadIndexAsync(source, cancellationToken);
        var pkg = loaded.Index.Packages.FirstOrDefault(p => string.Equals(p.Id, packageId, StringComparison.OrdinalIgnoreCase));
        if (pkg is null)
        {
            return [];
        }

        return [.. pkg.Versions.Select(v => ToPackageInfo(source.Name, loaded.BaseUri, pkg, v))];
    }

    /// <summary>获取单个插件在市场中的完整详情（按版本隔离权限、依赖与更新日志）。</summary>
    public async Task<MarketplacePluginDetail?> GetDetailAsync(PluginSourceOptions source, string packageId, CancellationToken cancellationToken)
    {
        var loaded = await LoadIndexAsync(source, cancellationToken);
        var pkg = loaded.Index.Packages.FirstOrDefault(p => string.Equals(p.Id, packageId, StringComparison.OrdinalIgnoreCase));
        if (pkg is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(pkg.DetailUrl))
        {
            return BuildDetailFromIndex(source.Name, loaded.BaseUri, pkg);
        }

        if (!TryResolveScopedUri(loaded.BaseUri, pkg.DetailUrl, out var detailUri))
        {
            throw new MarketplaceFeedException($"市场索引中 {pkg.Id} 的详情地址越出可信根路径：{pkg.DetailUrl}", sourceName: source.Name);
        }

        var raw = await FetchMetadataAsync(source, detailUri, loaded.BaseUri, MaxDetailBytes, pkg.DetailSha256, cancellationToken);
        var detail = ParseAndValidateDetail(raw, pkg.Id, pkg.Kind, options.Value.MaxPackageSize);
        return ToDetailModel(source.Name, loaded.BaseUri, detail);
    }

    /// <summary>按选定版本（或当前宿主兼容的最高版本）安全下载并校验 SHA-256，一次构造带完整身份约束的 <see cref="SpooledPackage"/>。</summary>
    public async Task<SpooledPackage?> FetchAsync(
        PluginSourceOptions source,
        string packageId,
        string? version,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        var loaded = await LoadIndexAsync(source, cancellationToken);
        var pkg = loaded.Index.Packages.FirstOrDefault(p => string.Equals(p.Id, packageId, StringComparison.OrdinalIgnoreCase));
        if (pkg is null)
        {
            return null;
        }

        MarketplaceVersionDocument? chosen;
        if (!string.IsNullOrWhiteSpace(version))
        {
            if (!SemanticVersion.TryParse(version.Trim(), out var wanted))
            {
                return null;
            }

            chosen = pkg.Versions.FirstOrDefault(v => SemanticVersion.TryParse(v.Version, out var parsed) && parsed == wanted);
            if (chosen is null)
            {
                return null;
            }
        }
        else
        {
            var compatible = pkg.Versions.Where(IsHostCompatible).ToList();
            if (compatible.Count == 0)
            {
                var latest = pkg.Versions.OrderByDescending(static v => SemanticVersion.Parse(v.Version)).First();
                return SpooledPackage.Failed(
                    "host-version",
                    $"市场中的 {pkg.Id} 没有兼容当前 NetPress {NetPressVersion.Current.ToNormalizedString()} 的版本（最新 {latest.Version} 要求 {latest.RequiresNetPress ?? "未知"}）",
                    source.Name);
            }

            chosen = PickBestVersion(compatible);
        }

        var indexSha = chosen!.Sha256.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(expectedSha256)
            && !string.Equals(expectedSha256.Trim(), indexSha, StringComparison.OrdinalIgnoreCase))
        {
            return SpooledPackage.Failed(
                "hash",
                $"期望哈希 {expectedSha256.Trim()} 与市场索引记录的 {indexSha} 不一致，已拒绝下载",
                source.Name);
        }

        if (!TryBuildDownloadUri(source, chosen, out var downloadUri, out var urlError))
        {
            return SpooledPackage.Failed("url", urlError ?? "市场包下载地址不合法", source.Name);
        }

        return await DownloadMarketPackageAsync(
            downloadUri,
            source.Name,
            pkg.Id,
            SemanticVersion.Parse(chosen.Version).ToNormalizedString(),
            chosen.Size,
            indexSha,
            cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_httpGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _http?.Dispose();
            _http = null;
        }
    }

    internal static bool IsHostCompatible(MarketplaceVersionDocument version) =>
        IsHostCompatible(version.RequiresNetPress);

    internal static bool IsHostCompatible(string? requiresNetPress) =>
        string.IsNullOrWhiteSpace(requiresNetPress)
        || (VersionConstraint.TryParse(requiresNetPress, out var range) && range is not null && VersionConstraint.Satisfies(range, NetPressVersion.Current));

    private async Task<LoadedIndex> LoadIndexAsync(PluginSourceOptions source, CancellationToken cancellationToken)
    {
        if (!TryParseIndexUri(source.Url, out var indexUri))
        {
            throw new MarketplaceFeedException($"市场源 {source.Name} 的索引地址不合法（要求完整 HTTPS 地址）：{source.Url}", errorCode: "url", sourceName: source.Name);
        }

        var baseUri = DirectoryBaseUri(indexUri);
        var raw = await FetchMetadataAsync(source, indexUri, baseUri, MaxIndexBytes, expectedSha256: null, cancellationToken);
        var index = ParseAndValidateIndex(raw, options.Value.MaxPackageSize);
        return new LoadedIndex(index, indexUri, baseUri);
    }

    private async Task<byte[]> FetchMetadataAsync(
        PluginSourceOptions source,
        Uri targetUri,
        Uri trustedBaseUri,
        long maxBytes,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"{source.Name.Trim().ToLowerInvariant()}|{source.Url.Trim()}|{targetUri.AbsoluteUri}";
        var now = time.GetUtcNow();
        var ttl = options.Value.SourceIndexCacheDuration;

        if (_cache.TryGetValue(cacheKey, out var cached) && ttl > TimeSpan.Zero && now - cached.FetchedAt < ttl)
        {
            VerifyOptionalMetadataSha(cached.Bytes, expectedSha256, targetUri);
            return cached.Bytes;
        }

        var refreshTask = _inflight.GetOrAdd(cacheKey, _ => RefreshMetadataCoreAsync(cacheKey, source.Name, targetUri, trustedBaseUri, maxBytes, expectedSha256, cached));
        try
        {
            var fresh = await refreshTask.WaitAsync(cancellationToken);
            VerifyOptionalMetadataSha(fresh.Bytes, expectedSha256, targetUri);
            return fresh.Bytes;
        }
        finally
        {
            if (refreshTask.IsCompleted)
            {
                _inflight.TryRemove(new KeyValuePair<string, Task<CacheEntry>>(cacheKey, refreshTask));
            }
        }
    }

    private async Task<CacheEntry> RefreshMetadataCoreAsync(
        string cacheKey,
        string sourceName,
        Uri targetUri,
        Uri trustedBaseUri,
        long maxBytes,
        string? expectedSha256,
        CacheEntry? previous)
    {
        using var cts = new CancellationTokenSource(DefaultMetadataTimeout);
        try
        {
            var (status, etag, bytes) = await SendScopedGetAsync(targetUri, trustedBaseUri, maxBytes, previous?.ETag, cts.Token);
            var now = time.GetUtcNow();
            if (status == HttpStatusCode.NotModified)
            {
                if (previous is null)
                {
                    throw new MarketplaceFeedException($"市场源 {sourceName} 返回 304 Not Modified，但本地无对应有效缓存", sourceName: sourceName);
                }

                var renewed = previous with { FetchedAt = now };
                _cache[cacheKey] = renewed;
                return renewed;
            }

            VerifyOptionalMetadataSha(bytes, expectedSha256, targetUri);
            var entry = new CacheEntry(bytes, etag ?? previous?.ETag, now);
            _cache[cacheKey] = entry;
            return entry;
        }
        catch (AddressRefusedException ex)
        {
            throw new MarketplaceFeedException($"市场源 {sourceName} 拒绝连接本机或内网地址：{ex.Host}", ex, errorCode: "private-address", sourceName: sourceName);
        }
        catch (HttpRequestException ex) when (FindRefused(ex) is { } refused)
        {
            throw new MarketplaceFeedException($"市场源 {sourceName} 拒绝连接本机或内网地址：{refused.Host}", ex, errorCode: "private-address", sourceName: sourceName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || cts.IsCancellationRequested)
        {
            var grace = options.Value.SourceIndexStaleGracePeriod;
            if (previous is not null && grace > TimeSpan.Zero && time.GetUtcNow() - previous.FetchedAt <= grace)
            {
                PluginLog.PluginSourceFailed(logger, sourceName, $"刷新索引失败，降级使用缓存：{ex.Message}");
                return previous;
            }

            throw ex is MarketplaceFeedException mfe
                ? mfe
                : new MarketplaceFeedException($"读取市场源 {sourceName} 失败：{ex.Message}", ex, sourceName: sourceName);
        }
    }

    private async Task<(HttpStatusCode Status, string? ETag, byte[] Bytes)> SendScopedGetAsync(
        Uri startUri,
        Uri trustedBaseUri,
        long maxBytes,
        string? etag,
        CancellationToken cancellationToken)
    {
        var current = startUri;
        var redirects = 0;
        while (true)
        {
            EnsureTrustedOriginAndBase(current, trustedBaseUri);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            if (!string.IsNullOrWhiteSpace(etag) && redirects == 0)
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            }

            using var response = await Http().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (IsRedirect(response.StatusCode))
            {
                var location = response.Headers.Location ?? throw new MarketplaceFeedException($"{current} 返回跳转但缺少 Location");
                if (++redirects > MaxRedirects)
                {
                    throw new MarketplaceFeedException($"市场索引跳转超过 {MaxRedirects} 次");
                }

                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (current.Scheme == Uri.UriSchemeHttps && next.Scheme == Uri.UriSchemeHttp)
                {
                    throw new MarketplaceFeedException("市场索引不允许从 HTTPS 降级跳转到 HTTP");
                }

                current = next;
                continue;
            }

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return (HttpStatusCode.NotModified, response.Headers.ETag?.Tag, []);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new MarketplaceFeedException($"服务器返回 {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd());
            }

            if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes)
            {
                throw new MarketplaceFeedException($"市场元数据超过大小上限（{maxBytes} 字节）");
            }

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            long total = 0;
            int read;
            while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new MarketplaceFeedException($"市场元数据实际体积超过大小上限（{maxBytes} 字节）");
                }

                buffer.Write(chunk, 0, read);
            }

            return (response.StatusCode, response.Headers.ETag?.Tag, buffer.ToArray());
        }
    }

    private async Task<SpooledPackage> DownloadMarketPackageAsync(
        Uri url,
        string sourceName,
        string expectedId,
        string expectedVersion,
        long expectedSize,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        var maxPackageSize = options.Value.MaxPackageSize;
        if (expectedSize <= 0 || expectedSize > maxPackageSize)
        {
            return SpooledPackage.Failed("too-large", $"市场包声明的大小 {expectedSize} 字节超出上限 {maxPackageSize}", sourceName);
        }

        var configured = options.Value.PackageDownloadTimeout;
        var timeout = configured <= TimeSpan.Zero ? PackagePipeline.DefaultDownloadTimeout : configured;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);

        string? temp = null;
        try
        {
            var current = url;
            var redirects = 0;
            HttpResponseMessage? response = null;
            try
            {
                while (true)
                {
                    if (!IsAllowedDownloadUri(current))
                    {
                        return SpooledPackage.Failed("url", $"市场包下载地址必须为合法 HTTPS 地址：{PackagePipeline.UrlSource(current)}", sourceName);
                    }

                    using (var request = new HttpRequestMessage(HttpMethod.Get, current))
                    {
                        response = await Http().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                    }

                    if (!IsRedirect(response.StatusCode))
                    {
                        break;
                    }

                    var location = response.Headers.Location;
                    response.Dispose();
                    response = null;
                    if (location is null)
                    {
                        return SpooledPackage.Failed("download", $"从市场源 {sourceName} 下载时收到无 Location 的跳转", sourceName);
                    }

                    if (++redirects > MaxRedirects)
                    {
                        return SpooledPackage.Failed("download", $"从市场源 {sourceName} 下载时跳转超过 {MaxRedirects} 次", sourceName);
                    }

                    var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (current.Scheme == Uri.UriSchemeHttps && next.Scheme == Uri.UriSchemeHttp)
                    {
                        return SpooledPackage.Failed("download", "市场包下载不允许从 HTTPS 跳转到 HTTP", sourceName);
                    }

                    current = next;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return SpooledPackage.Failed("download", $"从市场源 {sourceName} 下载包失败：服务器返回 {(int)response.StatusCode}", sourceName);
                }

                if (response.Content.Headers.ContentLength is { } declared && declared > maxPackageSize)
                {
                    return SpooledPackage.Failed("too-large", $"包超过 {maxPackageSize / 1024 / 1024} MB", sourceName);
                }

                var directory = Path.Combine(Path.GetTempPath(), "netpress", "packages");
                Directory.CreateDirectory(directory);
                var safeId = string.Concat(expectedId.Select(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
                temp = Path.Combine(directory, $"market.{safeId}.{Guid.NewGuid():N}.nupkg");

                long total = 0;
                string sha256;
                await using (var body = await response.Content.ReadAsStreamAsync(limit.Token))
                await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await body.ReadAsync(buffer, limit.Token)) > 0)
                    {
                        total += read;
                        if (total > maxPackageSize)
                        {
                            return SpooledPackage.Failed("too-large", $"包超过 {maxPackageSize / 1024 / 1024} MB", sourceName);
                        }

                        hash.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read), limit.Token);
                    }

                    sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
                }

                if (!string.Equals(sha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return SpooledPackage.Failed("hash", $"包的 SHA-256 是 {sha256}，与市场索引声明的 {expectedSha256} 不一致", sourceName, sha256);
                }

                if (total != expectedSize)
                {
                    return SpooledPackage.Failed("package-mismatch", $"包的实际大小 {total} 字节与市场索引声明的 {expectedSize} 字节不一致", sourceName, sha256);
                }

                var spooled = new SpooledPackage(temp, sha256, total, sourceName, expectedVersion, null)
                {
                    ExpectedId = expectedId,
                    ExpectedVersion = expectedVersion,
                    ExpectedSize = expectedSize,
                    StrictIdentity = true,
                };
                temp = null;
                return spooled;
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (AddressRefusedException ex)
        {
            return SpooledPackage.Failed("private-address", $"市场源拒绝连接本机或内网地址：{ex.Host}", sourceName);
        }
        catch (HttpRequestException ex) when (FindRefused(ex) is { } refused)
        {
            return SpooledPackage.Failed("private-address", $"市场源拒绝连接本机或内网地址：{refused.Host}", sourceName);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return SpooledPackage.Failed("download", $"从市场源 {sourceName} 下载包失败：{ex.Message}", sourceName);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return SpooledPackage.Failed("download", $"从市场源 {sourceName} 下载超时", sourceName);
        }
        finally
        {
            if (temp is not null)
            {
                PackagePipeline.TryDeleteFile(temp);
            }
        }
    }

    private HttpClient Http()
    {
        lock (_httpGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_http is null)
            {
                var handler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseProxy = false,
                    UseCookies = false,
                    // 市场源永远不服从全局 AllowPrivatePackageUrls；仅放行测试钩子，以及透明代理 TUN Fake-IP（198.18.0.0/15）下的公网 HTTPS 域名（字面量 IP、本机、内网与云元数据一律拒绝）。
                    ConnectCallback = (context, ct) =>
                    {
                        var host = context.DnsEndPoint.Host.Trim('[', ']');
                        var allowFakeIpDomain = !IPAddress.TryParse(host, out _) && DownloadConnection.IsPublicHost(host);
                        Func<IPEndPoint, bool> allowEndpoint = ep =>
                            TreatAsPublic?.Invoke(ep) == true
                            || (allowFakeIpDomain && IsFakeIpProxyAddress(ep.Address));
                        return DownloadConnection.ConnectAsync(context, allowPrivate: false, allowEndpoint, rejectMixed: true, ct);
                    },
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                };
                var http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
                http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NetPress", NetPressVersion.Current.ToNormalizedString()));
                _http = http;
            }

            return _http;
        }
    }

    private bool TryParseIndexUri(string raw, out Uri uri)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out uri!))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        return IsAllowedDownloadUri(uri);
    }

    private bool IsAllowedDownloadUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.IdnHost.Length == 0 || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        // 非 HTTPS 仅允许在测试钩子显式启用时使用。
        return uri.Scheme == Uri.UriSchemeHttp && TreatAsPublic is not null;
    }

    private bool TryBuildDownloadUri(PluginSourceOptions source, MarketplaceVersionDocument version, out Uri uri, out string? error)
    {
        error = null;
        if (!Uri.TryCreate(version.DownloadUrl, UriKind.Absolute, out var original) || !IsAllowedDownloadUri(original))
        {
            uri = null!;
            error = $"市场索引给出的包下载地址不合法：{version.DownloadUrl}";
            return false;
        }

        if (string.IsNullOrWhiteSpace(source.DownloadMirrorBaseUrl))
        {
            uri = original;
            return true;
        }

        if (!Uri.TryCreate(source.DownloadMirrorBaseUrl.Trim(), UriKind.Absolute, out var mirrorBase)
            || !IsAllowedDownloadUri(mirrorBase)
            || !string.IsNullOrEmpty(mirrorBase.Query)
            || !string.IsNullOrEmpty(mirrorBase.Fragment))
        {
            uri = null!;
            error = $"下载镜像基址不合法（要求不含查询串的完整 HTTPS 地址）：{source.DownloadMirrorBaseUrl}";
            return false;
        }

        // 仅从可信 Release 资产名（及可选无斜线 Tag）派生受控路径，禁止任意拼接或路径穿越。
        var fileName = Path.GetFileName(Uri.UnescapeDataString(original.AbsolutePath));
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("..", StringComparison.Ordinal) || fileName.IndexOfAny(['/', '\\', ':', '?', '#']) >= 0)
        {
            uri = null!;
            error = $"无法从下载地址提取合法包文件名：{version.DownloadUrl}";
            return false;
        }

        var normalizedBase = mirrorBase.AbsoluteUri.EndsWith('/') ? mirrorBase.AbsoluteUri : mirrorBase.AbsoluteUri + "/";
        string relative;
        if (!string.IsNullOrWhiteSpace(version.Tag))
        {
            var tag = version.Tag.Trim();
            if (tag.Contains("..", StringComparison.Ordinal) || tag.IndexOfAny(['/', '\\', ':', '?', '#']) >= 0)
            {
                uri = null!;
                error = $"市场索引中的版本 Tag 不合法：{tag}";
                return false;
            }

            relative = $"{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(fileName)}";
        }
        else
        {
            relative = Uri.EscapeDataString(fileName);
        }

        uri = new Uri(new Uri(normalizedBase), relative);
        return true;
    }

    private static Uri DirectoryBaseUri(Uri uri)
    {
        var path = uri.AbsolutePath;
        var lastSlash = path.LastIndexOf('/');
        var dirPath = lastSlash >= 0 ? path[..(lastSlash + 1)] : "/";
        var builder = new UriBuilder(uri) { Path = dirPath, Query = "", Fragment = "" };
        return builder.Uri;
    }

    private static bool TryResolveScopedUri(Uri baseUri, string relativeOrAbsolute, out Uri resolved)
    {
        resolved = null!;
        if (string.IsNullOrWhiteSpace(relativeOrAbsolute))
        {
            return false;
        }

        if (!Uri.TryCreate(baseUri, relativeOrAbsolute.Trim(), out var candidate) || !candidate.IsAbsoluteUri)
        {
            return false;
        }

        if (!IsWithinTrustedBase(candidate, baseUri))
        {
            return false;
        }

        resolved = candidate;
        return true;
    }

    private static void EnsureTrustedOriginAndBase(Uri candidate, Uri trustedBaseUri)
    {
        if (!IsWithinTrustedBase(candidate, trustedBaseUri))
        {
            throw new MarketplaceFeedException($"拒绝访问超出市场索引可信来源或根路径的地址：{PackagePipeline.UrlSource(candidate)}");
        }
    }

    private static bool IsWithinTrustedBase(Uri candidate, Uri trustedBaseUri)
    {
        if (!string.Equals(candidate.Scheme, trustedBaseUri.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(candidate.IdnHost, trustedBaseUri.IdnHost, StringComparison.OrdinalIgnoreCase)
            || candidate.Port != trustedBaseUri.Port
            || !string.IsNullOrEmpty(candidate.UserInfo))
        {
            return false;
        }

        return candidate.AbsolutePath.StartsWith(trustedBaseUri.AbsolutePath, StringComparison.Ordinal);
    }

    private static void VerifyOptionalMetadataSha(byte[] bytes, string? expectedSha256, Uri uri)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            return;
        }

        var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new MarketplaceFeedException($"市场详情文件 {PackagePipeline.UrlSource(uri)} 的 SHA-256 校验失败");
        }
    }

    private MarketplaceIndexDocument ParseAndValidateIndex(byte[] raw, long maxPackageSize)
    {
        MarketplaceIndexDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize(raw, MarketplaceJsonContext.Default.MarketplaceIndexDocument);
        }
        catch (JsonException ex)
        {
            throw new MarketplaceFeedException($"市场索引不是合法 JSON：{ex.Message}", ex);
        }

        if (doc is null || !string.Equals(doc.Schema, IndexSchema, StringComparison.Ordinal))
        {
            throw new MarketplaceFeedException($"不支持的市场索引协议：{doc?.Schema ?? "（空）"}（期望 {IndexSchema}）");
        }

        var seenPackages = new HashSet<(string Kind, string Id)>();
        foreach (var pkg in doc.Packages)
        {
            ValidatePackageHeader(pkg.Kind, pkg.Id, pkg.Name);
            if (!seenPackages.Add((pkg.Kind.ToLowerInvariant(), pkg.Id.ToLowerInvariant())))
            {
                throw new MarketplaceFeedException($"市场索引存在重复包条目：{pkg.Kind}/{pkg.Id}");
            }

            if (!string.IsNullOrWhiteSpace(pkg.DetailSha256) && !IsSha256Hex(pkg.DetailSha256))
            {
                throw new MarketplaceFeedException($"市场索引中 {pkg.Id} 的 detailSha256 不合法");
            }

            if (pkg.Versions.Count == 0)
            {
                throw new MarketplaceFeedException($"市场索引中 {pkg.Id} 缺少版本条目");
            }

            ValidateVersions(pkg.Id, pkg.Versions, maxPackageSize);
        }

        return doc;
    }

    private MarketplaceDetailDocument ParseAndValidateDetail(byte[] raw, string expectedId, string expectedKind, long maxPackageSize)
    {
        MarketplaceDetailDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize(raw, MarketplaceJsonContext.Default.MarketplaceDetailDocument);
        }
        catch (JsonException ex)
        {
            throw new MarketplaceFeedException($"市场详情不是合法 JSON：{ex.Message}", ex);
        }

        if (doc is null || !string.Equals(doc.Schema, DetailSchema, StringComparison.Ordinal))
        {
            throw new MarketplaceFeedException($"不支持的市场详情协议：{doc?.Schema ?? "（空）"}（期望 {DetailSchema}）");
        }

        ValidatePackageHeader(doc.Kind, doc.Id, doc.Name);
        if (!string.Equals(doc.Id, expectedId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(doc.Kind, expectedKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new MarketplaceFeedException($"市场详情身份（{doc.Kind}/{doc.Id}）与索引条目（{expectedKind}/{expectedId}）不一致");
        }

        ValidateVersions(doc.Id, doc.Versions, maxPackageSize);
        return doc;
    }

    private void ValidateVersions(string packageId, List<MarketplaceVersionDocument> versions, long maxPackageSize)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in versions)
        {
            if (!SemanticVersion.TryParse(v.Version, out var parsed) || parsed is null)
            {
                throw new MarketplaceFeedException($"市场索引中 {packageId} 的版本号不合法：{v.Version}");
            }

            var norm = parsed.ToNormalizedString();
            if (!seen.Add(norm))
            {
                throw new MarketplaceFeedException($"市场索引中 {packageId} 存在重复版本：{norm}");
            }

            if (!string.IsNullOrWhiteSpace(v.RequiresNetPress) && !VersionConstraint.TryParse(v.RequiresNetPress, out _))
            {
                throw new MarketplaceFeedException($"市场索引中 {packageId} {norm} 的 requiresNetPress 不合法：{v.RequiresNetPress}");
            }

            if (!IsSha256Hex(v.Sha256))
            {
                throw new MarketplaceFeedException($"市场索引中 {packageId} {norm} 缺少合法的 64 位 SHA-256");
            }

            if (v.Size <= 0 || v.Size > maxPackageSize)
            {
                throw new MarketplaceFeedException($"市场索引中 {packageId} {norm} 的包体积 {v.Size} 超出允许范围");
            }

            if (!Uri.TryCreate(v.DownloadUrl, UriKind.Absolute, out var dl) || !IsAllowedDownloadUri(dl))
            {
                throw new MarketplaceFeedException($"市场索引中 {packageId} {norm} 的下载地址不合法：{v.DownloadUrl}");
            }
        }
    }

    private static void ValidatePackageHeader(string kind, string id, string name)
    {
        if (kind is not ("plugin" or "theme"))
        {
            throw new MarketplaceFeedException($"不支持的市场包类型：{kind}");
        }

        if (kind == "plugin" && !PluginId.IsValid(id))
        {
            throw new MarketplaceFeedException($"市场索引中的插件 ID 不合法：{id}");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new MarketplaceFeedException($"市场索引中 {id} 缺少名称");
        }
    }

    private static bool IsSha256Hex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length != 64)
        {
            return false;
        }

        foreach (var c in trimmed)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
            {
                return false;
            }
        }

        return true;
    }

    private static MarketplaceVersionDocument? SelectDisplayVersion(List<MarketplaceVersionDocument> versions)
    {
        if (versions.Count == 0)
        {
            return null;
        }

        var compatible = versions.Where(IsHostCompatible).ToList();
        return compatible.Count > 0 ? PickBestVersion(compatible) : PickBestVersion(versions);
    }

    private static MarketplaceVersionDocument PickBestVersion(List<MarketplaceVersionDocument> versions)
    {
        var ordered = versions
            .Select(static v => (Doc: v, SemVer: SemanticVersion.Parse(v.Version)))
            .OrderByDescending(static x => x.SemVer)
            .ToList();
        return (ordered.FirstOrDefault(static x => !x.SemVer.IsPrerelease).Doc ?? ordered[0].Doc);
    }

    private static int ScorePackage(MarketplacePackageDocument pkg, string[] tokens)
    {
        if (tokens.Length == 0)
        {
            return pkg.Featured ? 10 : 1;
        }

        var total = 0;
        var authors = string.Join(' ', pkg.Authors);
        foreach (var token in tokens)
        {
            var tokenScore = 0;
            if (string.Equals(pkg.Id, token, StringComparison.OrdinalIgnoreCase))
            {
                tokenScore = Math.Max(tokenScore, 100);
            }
            else if (pkg.Id.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                tokenScore = Math.Max(tokenScore, 60);
            }

            if (string.Equals(pkg.Name, token, StringComparison.OrdinalIgnoreCase))
            {
                tokenScore = Math.Max(tokenScore, 80);
            }
            else if (pkg.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                tokenScore = Math.Max(tokenScore, 45);
            }

            if (pkg.Tags.Any(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase)))
            {
                tokenScore = Math.Max(tokenScore, 35);
            }
            else if (pkg.Tags.Any(t => t.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                tokenScore = Math.Max(tokenScore, 20);
            }

            if (pkg.Category is { Length: > 0 } cat && cat.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                tokenScore = Math.Max(tokenScore, 15);
            }

            if ((pkg.Description?.Contains(token, StringComparison.OrdinalIgnoreCase) == true)
                || (pkg.DescriptionEn?.Contains(token, StringComparison.OrdinalIgnoreCase) == true)
                || authors.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                tokenScore = Math.Max(tokenScore, 10);
            }

            if (tokenScore == 0)
            {
                return 0;
            }

            total += tokenScore;
        }

        return total + (pkg.Featured ? 5 : 0);
    }

    private static PluginPackageInfo ToPackageInfo(string sourceName, Uri trustedBaseUri, MarketplacePackageDocument pkg, MarketplaceVersionDocument version)
    {
        var norm = SemanticVersion.Parse(version.Version).ToNormalizedString();
        return new PluginPackageInfo(
            pkg.Id,
            norm,
            pkg.Name,
            pkg.Description,
            pkg.Authors.Count > 0 ? string.Join(", ", pkg.Authors) : null,
            sourceName)
        {
            Kind = pkg.Kind,
            Category = pkg.Category,
            Tags = pkg.Tags,
            IconUrl = ResolveScopedIconUrl(trustedBaseUri, pkg.IconUrl),
            Homepage = SanitizeSafeHttpUrl(pkg.Homepage),
            License = pkg.License,
            Verified = pkg.Verified,
            Featured = pkg.Featured,
            RequiresNetPress = version.RequiresNetPress,
            HostCompatible = IsHostCompatible(version.RequiresNetPress),
            Sha256 = version.Sha256.ToLowerInvariant(),
            Size = version.Size,
            PublishedAt = version.PublishedAt,
            DetailUrl = pkg.DetailUrl,
            DescriptionEn = pkg.DescriptionEn,
        };
    }

    private static MarketplacePluginDetail BuildDetailFromIndex(string sourceName, Uri trustedBaseUri, MarketplacePackageDocument pkg) =>
        new()
        {
            Source = sourceName,
            Id = pkg.Id,
            Kind = pkg.Kind,
            Name = pkg.Name,
            Description = pkg.Description,
            DescriptionEn = pkg.DescriptionEn,
            Authors = pkg.Authors,
            License = pkg.License,
            Homepage = SanitizeSafeHttpUrl(pkg.Homepage),
            Category = pkg.Category,
            Tags = pkg.Tags,
            IconUrl = ResolveScopedIconUrl(trustedBaseUri, pkg.IconUrl),
            Verified = pkg.Verified,
            Featured = pkg.Featured,
            Versions = [.. pkg.Versions.OrderByDescending(static v => SemanticVersion.Parse(v.Version)).Select(ToVersionInfo)],
        };

    private static MarketplacePluginDetail ToDetailModel(string sourceName, Uri trustedBaseUri, MarketplaceDetailDocument doc) =>
        new()
        {
            Source = sourceName,
            Id = doc.Id,
            Kind = doc.Kind,
            Name = doc.Name,
            Description = doc.Description,
            DescriptionEn = doc.DescriptionEn,
            Authors = doc.Authors,
            License = doc.License,
            Homepage = SanitizeSafeHttpUrl(doc.Homepage),
            Repository = SanitizeSafeHttpUrl(doc.Repository),
            Category = doc.Category,
            Tags = doc.Tags,
            IconUrl = ResolveScopedIconUrl(trustedBaseUri, doc.IconUrl),
            Verified = doc.Verified,
            Featured = doc.Featured,
            Versions = [.. doc.Versions.OrderByDescending(static v => SemanticVersion.Parse(v.Version)).Select(ToVersionInfo)],
        };

    private static string? ResolveScopedIconUrl(Uri trustedBaseUri, string? rawIconUrl) =>
        TryResolveScopedUri(trustedBaseUri, rawIconUrl ?? "", out var resolved)
        && resolved.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? resolved.AbsoluteUri
            : null;

    private static MarketplacePluginVersionInfo ToVersionInfo(MarketplaceVersionDocument v) =>
        new()
        {
            Version = SemanticVersion.Parse(v.Version).ToNormalizedString(),
            PublishedAt = v.PublishedAt,
            RequiresNetPress = v.RequiresNetPress,
            HostCompatible = IsHostCompatible(v.RequiresNetPress),
            DownloadUrl = v.DownloadUrl,
            Sha256 = v.Sha256.ToLowerInvariant(),
            Size = v.Size,
            Description = v.Description,
            DescriptionEn = v.DescriptionEn,
            Authors = v.Authors ?? [],
            License = v.License,
            Homepage = SanitizeSafeHttpUrl(v.Homepage),
            Permissions = v.Permissions ?? [],
            Dependencies = v.Dependencies ?? new Dictionary<string, string>(StringComparer.Ordinal),
            OptionalDependencies = v.OptionalDependencies ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Conflicts = v.Conflicts ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Exports = v.Exports ?? [],
            Replaces = v.Replaces ?? [],
            ReleaseNotes = v.ReleaseNotes,
        };

    internal static string? SanitizeSafeHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp)
            && string.IsNullOrEmpty(parsed.UserInfo)
            ? parsed.AbsoluteUri
            : null;
    }

    private static bool IsFakeIpProxyAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        Span<byte> v4 = stackalloc byte[4];
        return address.TryWriteBytes(v4, out _) && v4[0] == 198 && v4[1] is 18 or 19;
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static AddressRefusedException? FindRefused(Exception exception)
    {
        for (var current = exception.InnerException; current is not null; current = current.InnerException)
        {
            if (current is AddressRefusedException refused)
            {
                return refused;
            }
        }

        return null;
    }

    private sealed record CacheEntry(byte[] Bytes, string? ETag, DateTimeOffset FetchedAt);

    private sealed record LoadedIndex(MarketplaceIndexDocument Index, Uri IndexUri, Uri BaseUri);
}
