using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using NetPress.Caching;
using NetPress.Sites;

namespace NetPress.Plugins.TurboCache;

/// <summary>
/// 挂在 Shell 入口之前的极速页面缓存引擎：
/// L0 预压缩零拷贝直出 + Single-Flight 防击穿 + 进程内零查库新鲜度校准 + 真 SWR 后台静默刷新 + O(1) 倒排标签失效。
/// </summary>
internal sealed partial class TurboEdgeEngine : IFastPageCache, IDisposable
{
    private const int MinimumCompressBytes = 256;
    private const int LatencyWindowSize = 256;
    private const int MaxInvalidationLog = 24;
    private static readonly long ExternalSyncIntervalTicks = Stopwatch.Frequency; // 每秒最多同步一次外部库写入

    private readonly TurboSettingsSnapshot _snapshot;
    private readonly IPublicOutputRevision _revision;
    private readonly IPublicPageWarmer _warmer;
    private readonly ISiteInfo? _siteInfo;
    private readonly TimeProvider _clock;
    private readonly ILogger<TurboEdgeEngine> _logger;

    private readonly ConcurrentDictionary<string, TurboSlot> _slots = new(StringComparer.Ordinal);
    private readonly Lock _tagGate = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _tagIndex = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _pendingRefreshes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<FlightKey, InflightGate> _inflight = new();
    private readonly ConcurrentQueue<TurboInvalidationEvent> _invalidationLog = new();
    private readonly SemaphoreSlim _revisionGate = new(1, 1);
    private readonly SemaphoreSlim _refreshConcurrency = new(2, 2);
    private readonly CancellationTokenSource _shutdown = new();

    private readonly long[] _latencyMicros = new long[LatencyWindowSize];
    private long _latencyWriteIndex;

    private long _epoch = 1;
    private long _totalBytes;
    private long _verifiedWriteSequence = -1;
    private long _lastRevisionCheckTimestamp;
    private PublicOutputRevisionSnapshot _observedRevision;
    private int _disposed;

    // 无锁遥测计数器
    private long _l0Hits;
    private long _hits304;
    private long _swrHits;
    private long _coalescedFlights;
    private long _misses;
    private long _bypasses;
    private long _bandwidthSavedBytes;

    public TurboEdgeEngine(
        TurboSettingsSnapshot snapshot,
        IPublicOutputRevision revision,
        IPublicPageWarmer warmer,
        TimeProvider clock,
        ILogger<TurboEdgeEngine> logger,
        ISiteInfo? siteInfo = null)
    {
        _snapshot = snapshot;
        _revision = revision;
        _warmer = warmer;
        _siteInfo = siteInfo;
        _clock = clock;
        _logger = logger;
    }

    public void Configure(TurboConfiguration config) => _snapshot.Current = config;

    public async ValueTask<bool> TryServeAsync(HttpContext http, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return false;

        var startTs = Stopwatch.GetTimestamp();
        var config = _snapshot.Current;
        if (!IsEligibleRequest(http, config, allowRevalidation: false, out var key, out _))
        {
            if (config.Enabled && (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)))
                Interlocked.Increment(ref _bypasses);
            return false;
        }

        if (!_slots.TryGetValue(key, out var slot))
        {
            Interlocked.Increment(ref _misses);
            return false;
        }

        var nowUtcTicks = _clock.GetUtcNow().UtcTicks;
        var revisionState = await EvaluateSlotStateAsync(slot, config, nowUtcTicks, cancellationToken);
        if (revisionState == SlotFreshness.Invalid)
        {
            EvictSlot(key, slot, "revision-invalidated");
            Interlocked.Increment(ref _misses);
            return false;
        }

        slot.Touch(nowUtcTicks);
        var stale = revisionState is SlotFreshness.EditorialStale or SlotFreshness.ExpiredSwr;
        if (stale)
        {
            TriggerBackgroundRefresh(slot.Path, key);
        }

        var headers = http.Response.Headers;
        if (!stale && slot.ETag is { } etag && MatchesIfNoneMatch(http.Request, etag))
        {
            ApplyCommonHeaders(headers, slot, config, stale: false, detail: "304");
            headers.ETag = etag;
            http.Response.StatusCode = StatusCodes.Status304NotModified;
            Interlocked.Increment(ref _l0Hits);
            Interlocked.Increment(ref _hits304);
            RecordLatency(startTs);
            return true;
        }

        var encoding = NegotiateEncoding(http.Request.Headers.AcceptEncoding, config, slot);
        ApplyCommonHeaders(headers, slot, config, stale, detail: encoding.Tag);
        if (slot.ETag is { } tagValue && !stale)
        {
            headers.ETag = tagValue;
        }

        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "text/html; charset=utf-8";

        if (slot.StaticSegments is { Length: > 0 } segments && slot.CachedNonceBytes is { Length: > 0 })
        {
            // 带严格 CSP Nonce：零 string.Replace，分片零拷贝并注入本次安全随机数
            var requestNonce = GenerateHexNonce();
            if (!string.IsNullOrEmpty(slot.ContentSecurityPolicyTemplate))
            {
                headers.ContentSecurityPolicy = slot.ContentSecurityPolicyTemplate.Replace("{nonce}", requestNonce, StringComparison.Ordinal);
            }

            if (!HttpMethods.IsHead(http.Request.Method))
            {
                var nonceBytes = Encoding.ASCII.GetBytes(requestNonce);
                var writer = http.Response.BodyWriter;
                for (var i = 0; i < segments.Length; i++)
                {
                    if (!segments[i].IsEmpty)
                        writer.Write(segments[i].Span);
                    if (i + 1 < segments.Length)
                        writer.Write(nonceBytes);
                }
                await writer.FlushAsync(cancellationToken);
            }
        }
        else
        {
            if (!string.IsNullOrEmpty(slot.StaticCspHeader))
            {
                headers.ContentSecurityPolicy = slot.StaticCspHeader;
            }

            var payload = encoding.Payload;
            if (encoding.HeaderValue is { } contentEncoding)
            {
                headers.ContentEncoding = contentEncoding;
                var saved = slot.RawBytes.Length - payload.Length;
                if (saved > 0)
                    Interlocked.Add(ref _bandwidthSavedBytes, saved);
            }
            headers.ContentLength = payload.Length;

            if (!HttpMethods.IsHead(http.Request.Method) && !payload.IsEmpty)
            {
                await http.Response.BodyWriter.WriteAsync(payload, cancellationToken);
            }
        }

        Interlocked.Increment(ref _l0Hits);
        if (stale)
            Interlocked.Increment(ref _swrHits);
        RecordLatency(startTs);
        return true;
    }

    public async ValueTask<FastPageRenderSlot> AcquireRenderSlotAsync(HttpContext http, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return default;

        var config = _snapshot.Current;
        if (!IsEligibleRequest(http, config, allowRevalidation: false, out var key, out _))
            return default;

        var epoch = Volatile.Read(ref _epoch);
        var flightKey = new FlightKey(epoch, key);
        var newGate = new InflightGate();
        var active = _inflight.GetOrAdd(flightKey, newGate);
        if (ReferenceEquals(active, newGate))
        {
            return new FastPageRenderSlot { Lease = new FlightLease(this, flightKey, active) };
        }

        // Concurrent request on the same cold key waits briefly for the leader to populate L0.
        try
        {
            await active.WaitAsync(cancellationToken);
            Interlocked.Increment(ref _coalescedFlights);
            return new FastPageRenderSlot { RetryServe = true };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return default;
        }
    }

    public async ValueTask StoreAsync(FastPageCacheEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (Volatile.Read(ref _disposed) != 0 || entry.Lifetime <= TimeSpan.Zero)
            return;

        var config = _snapshot.Current;
        if (!config.Enabled)
            return;

        if (entry.Revision < _observedRevision.ImmediateRevision)
            return;

        var rawBytes = Encoding.UTF8.GetBytes(entry.Html);
        var budgetBytes = Math.Clamp(config.MaxMemoryMb, 8, 1024) * 1024L * 1024L;
        if (rawBytes.Length > budgetBytes / 2)
            return;

        var now = _clock.GetUtcNow();
        var freshUntil = now.Add(entry.Lifetime).UtcTicks;
        var staleUntil = entry.StaleWhileRevalidate > TimeSpan.Zero
            ? now.Add(entry.Lifetime + entry.StaleWhileRevalidate).UtcTicks
            : freshUntil;

        ReadOnlyMemory<byte> brBytes = default;
        ReadOnlyMemory<byte> gzBytes = default;
        ReadOnlyMemory<byte>[]? segments = null;
        byte[]? cachedNonceBytes = null;
        string? etag = null;
        string? staticCsp = null;

        if (!string.IsNullOrEmpty(entry.Nonce) && !string.IsNullOrEmpty(entry.ContentSecurityPolicyTemplate)
            && entry.ContentSecurityPolicyTemplate.Contains("{nonce}", StringComparison.Ordinal))
        {
            cachedNonceBytes = Encoding.ASCII.GetBytes(entry.Nonce);
            segments = SplitBytesByNonce(rawBytes, cachedNonceBytes);
        }
        else
        {
            if (entry.AllowETag)
            {
                etag = $"W/\"{Convert.ToHexStringLower(SHA256.HashData(rawBytes).AsSpan(0, 8))}\"";
            }

            staticCsp = entry.ContentSecurityPolicyTemplate;
            if (rawBytes.Length >= MinimumCompressBytes)
            {
                if (config.PrecompressBrotli && entry.AllowBrotli)
                    brBytes = CompressBrotli(rawBytes);
                if (config.PrecompressGzip && entry.AllowGzip)
                    gzBytes = CompressGzip(rawBytes);
            }
        }

        var key = BuildKey(entry.Partition, entry.PathBase, entry.Path, entry.Origin, entry.Culture);
        var slot = new TurboSlot(
            key,
            entry.Path,
            entry.Partition,
            rawBytes,
            brBytes,
            gzBytes,
            segments,
            cachedNonceBytes,
            entry.ContentSecurityPolicyTemplate,
            staticCsp,
            etag,
            entry.EarlyHints.ToArray(),
            entry.BrowserMaxAge,
            BuildVaryHeader(entry.VaryByHeaders, entry.AllowBrotli || entry.AllowGzip),
            now.UtcTicks,
            freshUntil,
            staleUntil,
            entry.Revision,
            entry.SharedStorage,
            entry.Tags.ToArray(),
            entry.PublicCookies.ToArray());

        lock (_tagGate)
        {
            _slots.AddOrUpdate(key,
                _ =>
                {
                    Interlocked.Add(ref _totalBytes, slot.ApproxBytes);
                    return slot;
                },
                (_, old) =>
                {
                    RemoveSlotTagsLocked(key, old.Tags);
                    Interlocked.Add(ref _totalBytes, slot.ApproxBytes - old.ApproxBytes);
                    return slot;
                });

            foreach (var tag in slot.Tags)
            {
                var bucket = _tagIndex.GetOrAdd(tag, static _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal));
                bucket[key] = 0;
            }
        }

        // 严禁在此更新 _verifiedWriteSequence 或 _lastRevisionCheckTimestamp：
        // 并发冷回源写入的旧快照不得掩盖期间发生的 ImmediateRevision 递增，仍由下次读取核对立即失效版本。
        if (entry.Revision > _observedRevision.Revision)
        {
            _observedRevision = new PublicOutputRevisionSnapshot(entry.Revision, _observedRevision.ImmediateRevision);
        }

        EnforceBudget(budgetBytes);
        await Task.CompletedTask;
    }

    public ValueTask InvalidateByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return ValueTask.CompletedTask;

        var removed = 0;
        lock (_tagGate)
        {
            if (_tagIndex.TryRemove(tag, out var keys))
            {
                foreach (var key in keys.Keys)
                {
                    if (_slots.TryRemove(key, out var slot))
                    {
                        removed++;
                        Interlocked.Add(ref _totalBytes, -slot.ApproxBytes);
                        RemoveSlotTagsLocked(key, slot.Tags, skipTag: tag);
                    }
                }
            }
        }

        if (removed > 0)
        {
            RecordInvalidation(tag, removed, "tag-invalidation");
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask ClearAsync(CancellationToken cancellationToken = default) =>
        ClearAsync("api-purge", cancellationToken);

    public ValueTask ClearAsync(string reason, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _epoch);
        int count;
        lock (_tagGate)
        {
            count = _slots.Count;
            _slots.Clear();
            _tagIndex.Clear();
            Interlocked.Exchange(ref _totalBytes, 0);
        }

        foreach (var pair in _inflight)
        {
            if (_inflight.TryRemove(pair.Key, out var gate))
                gate.Release();
        }

        if (count > 0)
        {
            RecordInvalidation("*", count, reason);
        }

        return ValueTask.CompletedTask;
    }

    public TurboOverviewView GetOverview(TurboConfiguration config)
    {
        var l0 = Volatile.Read(ref _l0Hits);
        var misses = Volatile.Read(ref _misses);
        var bypasses = Volatile.Read(ref _bypasses);
        var eligible = l0 + misses;
        var hitRate = eligible == 0 ? 0d : Math.Round(l0 * 100d / eligible, 2);
        var (p50, p95, p99) = ComputeLatencyPercentiles();

        return new TurboOverviewView
        {
            Enabled = config.Enabled,
            Preset = config.Preset,
            Storage = config.Storage,
            Slots = _slots.Count,
            MemoryUsedBytes = Math.Max(0, Volatile.Read(ref _totalBytes)),
            MemoryBudgetBytes = Math.Clamp(config.MaxMemoryMb, 8, 1024) * 1024L * 1024L,
            L0Hits = l0,
            NotModified304 = Volatile.Read(ref _hits304),
            SwrHits = Volatile.Read(ref _swrHits),
            CoalescedFlights = Volatile.Read(ref _coalescedFlights),
            Misses = misses,
            Bypasses = bypasses,
            HitRatePercent = hitRate,
            BandwidthSavedBytes = Volatile.Read(ref _bandwidthSavedBytes),
            P50Micros = p50,
            P95Micros = p95,
            P99Micros = p99,
            TotalRequests = l0 + misses + bypasses,
            RecentInvalidations = _invalidationLog.Reverse().ToArray(),
        };
    }

    public TurboUrlInspectView Inspect(string path, TurboConfiguration config)
    {
        var canonical = TurboPathRules.CanonicalizePath(path);
        var candidate = _slots.Values
            .Where(s => string.Equals(s.Path, canonical, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(static s => s.CreatedAtUtcTicks)
            .FirstOrDefault();

        if (candidate is null)
        {
            return new TurboUrlInspectView
            {
                Path = path,
                CachedInL0 = false,
                Stale = false,
                BrotliReady = false,
                GzipReady = false,
                Tags = [],
                EarlyHints = [],
            };
        }

        var now = _clock.GetUtcNow().UtcTicks;
        var stale = now > candidate.FreshUntilUtcTicks || candidate.Revision < _observedRevision.Revision;
        return new TurboUrlInspectView
        {
            Path = candidate.Path,
            CachedInL0 = true,
            Partition = candidate.Partition,
            Stale = stale && config.SwrGraceSeconds > 0,
            BrotliReady = !candidate.BrotliBytes.IsEmpty,
            GzipReady = !candidate.GzipBytes.IsEmpty,
            RawBytes = candidate.RawBytes.Length,
            BrotliBytes = candidate.BrotliBytes.Length,
            GzipBytes = candidate.GzipBytes.Length,
            Revision = candidate.Revision,
            CreatedAt = new DateTimeOffset(candidate.CreatedAtUtcTicks, TimeSpan.Zero),
            FreshUntil = new DateTimeOffset(candidate.FreshUntilUtcTicks, TimeSpan.Zero),
            StaleUntil = new DateTimeOffset(candidate.StaleUntilUtcTicks, TimeSpan.Zero),
            Tags = candidate.Tags,
            EarlyHints = candidate.EarlyHints,
        };
    }

    private bool IsEligibleRequest(HttpContext http, TurboConfiguration config, bool allowRevalidation, out string key, out string partition)
    {
        key = "";
        partition = "";
        if (!config.Enabled || config.LifetimeSeconds <= 0)
            return false;

        var req = http.Request;
        if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method))
            return false;

        if (req.QueryString.HasValue || http.User.Identities.Any(static identity => identity.IsAuthenticated)
            || req.Headers.ContainsKey(HeaderNames.Authorization)
            || req.Headers.ContainsKey(HeaderNames.Range)
            || req.Headers.ContainsKey(HeaderNames.Pragma)
            || HasComplexAcceptEncoding(req.Headers.AcceptEncoding))
        {
            return false;
        }

        // 带 Cache-Control: no-cache 的强制验证与后台 SWR 刷新必须穿透到源站渲染管线。
        if (!allowRevalidation && req.Headers.TryGetValue(HeaderNames.CacheControl, out var ccRaw))
        {
            var cc = ccRaw.ToString();
            if (cc.Contains("no-cache", StringComparison.OrdinalIgnoreCase)
                || cc.Contains("no-store", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var headerName in req.Headers.Keys)
        {
            if (headerName.StartsWith("If-", StringComparison.OrdinalIgnoreCase)
                && !headerName.Equals(HeaderNames.IfNoneMatch, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        var path = req.Path.Value ?? "/";
        if (TurboPathRules.IsExcluded(path, config.ExcludedPaths))
            return false;

        var variant = RequestCacheGroups.Select(http, config.RequestGroups);
        if (variant.Bypass || !RequestCacheGroups.AllowsCookies(req, variant.Cookies))
            return false;

        partition = Uri.EscapeDataString(TurboPresets.BuildPartition(config, variant.Partition));
        var urlFromRequest = _siteInfo?.Current.UrlFromRequest ?? true;
        var origin = urlFromRequest ? $"{req.Scheme}://{req.Host}" : "";
        var culture = _siteInfo?.Current.Locale is { Length: > 0 } locale ? locale : CultureInfo.CurrentUICulture.Name;
        key = BuildKey(partition, req.PathBase.ToString(), req.Path.ToString(), origin, culture);
        return true;
    }

    private async ValueTask<SlotFreshness> EvaluateSlotStateAsync(TurboSlot slot, TurboConfiguration config, long nowUtcTicks, CancellationToken cancellationToken)
    {
        var currentSeq = _revision.LocalWriteSequence;
        var verifiedSeq = Volatile.Read(ref _verifiedWriteSequence);
        var elapsedSinceCheck = Stopwatch.GetTimestamp() - Volatile.Read(ref _lastRevisionCheckTimestamp);

        if (slot.SharedStorage || currentSeq != verifiedSeq || elapsedSinceCheck >= ExternalSyncIntervalTicks)
        {
            await _revisionGate.WaitAsync(cancellationToken);
            try
            {
                currentSeq = _revision.LocalWriteSequence;
                verifiedSeq = Volatile.Read(ref _verifiedWriteSequence);
                elapsedSinceCheck = Stopwatch.GetTimestamp() - Volatile.Read(ref _lastRevisionCheckTimestamp);
                if (slot.SharedStorage || currentSeq != verifiedSeq || elapsedSinceCheck >= ExternalSyncIntervalTicks)
                {
                    _observedRevision = await _revision.ReadAsync(cancellationToken);
                    Volatile.Write(ref _verifiedWriteSequence, currentSeq);
                    Volatile.Write(ref _lastRevisionCheckTimestamp, Stopwatch.GetTimestamp());
                }
            }
            finally
            {
                _revisionGate.Release();
            }
        }

        var observed = _observedRevision;
        if (observed.ImmediateRevision > slot.Revision)
            return SlotFreshness.Invalid;

        if (observed.Revision > slot.Revision)
        {
            return config.SwrGraceSeconds > 0 && nowUtcTicks <= slot.StaleUntilUtcTicks
                ? SlotFreshness.EditorialStale
                : SlotFreshness.Invalid;
        }

        if (nowUtcTicks <= slot.FreshUntilUtcTicks)
            return SlotFreshness.Fresh;

        return config.SwrGraceSeconds > 0 && nowUtcTicks <= slot.StaleUntilUtcTicks
            ? SlotFreshness.ExpiredSwr
            : SlotFreshness.Invalid;
    }

    private void TriggerBackgroundRefresh(string path, string key)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_pendingRefreshes.TryAdd(key, 0))
            return;

        _ = Task.Run(async () =>
        {
            var token = _shutdown.Token;
            var acquired = false;
            try
            {
                await _refreshConcurrency.WaitAsync(token);
                acquired = true;
                await _warmer.RevalidateAsync(path, token);
            }
            catch (OperationCanceledException)
            {
                // Shell 下线正常取消后台刷新。
            }
            catch (Exception error)
            {
                BackgroundRefreshFailed(_logger, path, error);
            }
            finally
            {
                if (acquired)
                    _refreshConcurrency.Release();
                _pendingRefreshes.TryRemove(key, out _);
            }
        });
    }

    private void EvictSlot(string key, TurboSlot slot, string reason)
    {
        bool removed;
        lock (_tagGate)
        {
            removed = _slots.TryRemove(new KeyValuePair<string, TurboSlot>(key, slot));
            if (removed)
            {
                Interlocked.Add(ref _totalBytes, -slot.ApproxBytes);
                RemoveSlotTagsLocked(key, slot.Tags);
            }
        }

        if (removed)
        {
            RecordInvalidation("slot:" + slot.Path, 1, reason);
        }
    }

    private void RemoveSlotTagsLocked(string key, string[] tags, string? skipTag = null)
    {
        foreach (var tag in tags)
        {
            if (skipTag is not null && string.Equals(tag, skipTag, StringComparison.Ordinal))
                continue;
            if (_tagIndex.TryGetValue(tag, out var bucket))
            {
                bucket.TryRemove(key, out _);
                if (bucket.IsEmpty)
                    _tagIndex.TryRemove(tag, out _);
            }
        }
    }

    private void EnforceBudget(long budgetBytes)
    {
        if (Volatile.Read(ref _totalBytes) <= budgetBytes)
            return;

        var candidates = _slots.Values.OrderBy(static s => s.LastAccessTicks).ToArray();
        foreach (var candidate in candidates)
        {
            if (Volatile.Read(ref _totalBytes) <= budgetBytes)
                break;
            EvictSlot(candidate.Key, candidate, "memory-lru");
        }
    }

    private void RecordInvalidation(string tag, int count, string reason)
    {
        _invalidationLog.Enqueue(new TurboInvalidationEvent(_clock.GetUtcNow(), tag, count, reason));
        while (_invalidationLog.Count > MaxInvalidationLog)
            _invalidationLog.TryDequeue(out _);
    }

    private void RecordLatency(long startTimestamp)
    {
        var micros = (long)(Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds * 1000d);
        var slot = (int)(Interlocked.Increment(ref _latencyWriteIndex) & (LatencyWindowSize - 1));
        Volatile.Write(ref _latencyMicros[slot], Math.Max(1, micros));
    }

    private (double P50, double P95, double P99) ComputeLatencyPercentiles()
    {
        var count = (int)Math.Min(Volatile.Read(ref _latencyWriteIndex), LatencyWindowSize);
        if (count == 0)
            return (0, 0, 0);

        var copy = new long[count];
        for (var i = 0; i < count; i++)
            copy[i] = Volatile.Read(ref _latencyMicros[i]);
        Array.Sort(copy);
        return (
            copy[(int)Math.Floor(0.50 * (count - 1))],
            copy[(int)Math.Floor(0.95 * (count - 1))],
            copy[(int)Math.Floor(0.99 * (count - 1))]);
    }

    private static string BuildKey(string partition, string pathBase, string path, string origin, string culture) =>
        string.Join('|', partition, Uri.EscapeDataString(pathBase), Uri.EscapeDataString(path), origin, culture);

    private static string BuildVaryHeader(IReadOnlyList<string> extraVary, bool compressVary)
    {
        var parts = new List<string>(extraVary.Count + 3) { HeaderNames.Cookie, HeaderNames.Authorization };
        if (compressVary)
            parts.Add(HeaderNames.AcceptEncoding);
        foreach (var header in extraVary)
        {
            if (!parts.Contains(header, StringComparer.OrdinalIgnoreCase))
                parts.Add(header);
        }
        return string.Join(", ", parts);
    }

    private static void ApplyCommonHeaders(IHeaderDictionary headers, TurboSlot slot, TurboConfiguration config, bool stale, string detail)
    {
        headers.CacheControl = stale
            ? "no-store"
            : slot.BrowserMaxAge is { } age
                ? $"public, max-age={(long)age.TotalSeconds}"
                : config.BrowserMaxAgeSeconds > 0
                    ? $"public, max-age={config.BrowserMaxAgeSeconds}"
                    : "no-cache";

        if (!string.IsNullOrEmpty(slot.VaryHeaderValue))
            headers[HeaderNames.Vary] = slot.VaryHeaderValue;

        if (stale)
        {
            headers["Cache-Status"] = "NetPress; hit; detail=turbo-swr";
            headers["X-Turbo-Cache"] = "STALE; " + detail;
        }
        else
        {
            headers["Cache-Status"] = "NetPress; hit";
            headers["X-Turbo-Cache"] = "HIT-L0; " + detail;
        }

        foreach (var link in slot.EarlyHints)
            headers.Append(HeaderNames.Link, link);
    }

    private static bool MatchesIfNoneMatch(HttpRequest request, string slotEtag)
    {
        if (!request.Headers.TryGetValue(HeaderNames.IfNoneMatch, out var raw))
            return false;

        var value = raw.ToString();
        if (string.Equals(value.Trim(), "*", StringComparison.Ordinal))
            return true;

        if (!EntityTagHeaderValue.TryParseList(raw, out var tags))
            return false;

        var parsedSlot = EntityTagHeaderValue.Parse(slotEtag);
        foreach (var tag in tags)
        {
            if (tag.Compare(parsedSlot, useStrongComparison: false))
                return true;
        }
        return false;
    }

    private static bool HasComplexAcceptEncoding(StringValues headerValues)
    {
        foreach (var raw in headerValues)
        {
            if (string.IsNullOrEmpty(raw))
                continue;
            if (raw.Contains(';', StringComparison.Ordinal) || raw.Contains('*', StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static (string? HeaderValue, string Tag, ReadOnlyMemory<byte> Payload) NegotiateEncoding(
        StringValues acceptEncoding, TurboConfiguration config, TurboSlot slot)
    {
        if (acceptEncoding.Count == 0)
            return (null, "raw", slot.RawBytes);

        var (brQ, gzQ) = ParseAcceptEncodings(acceptEncoding);
        if (brQ > 0 && brQ >= gzQ && config.PrecompressBrotli && !slot.BrotliBytes.IsEmpty)
            return ("br", "br", slot.BrotliBytes);
        if (gzQ > 0 && config.PrecompressGzip && !slot.GzipBytes.IsEmpty)
            return ("gzip", "gzip", slot.GzipBytes);
        return (null, "raw", slot.RawBytes);
    }

    private static (double Br, double Gzip) ParseAcceptEncodings(StringValues headerValues)
    {
        double br = 0;
        double gzip = 0;
        double star = -1;

        foreach (var raw in headerValues)
        {
            if (string.IsNullOrEmpty(raw))
                continue;
            foreach (var segment in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var semi = segment.IndexOf(';', StringComparison.Ordinal);
                var name = (semi < 0 ? segment : segment[..semi]).Trim();
                var q = 1.0;
                if (semi >= 0)
                {
                    var qPart = segment[(semi + 1)..].Trim();
                    if (qPart.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                        && double.TryParse(qPart.AsSpan(2), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedQ))
                    {
                        q = Math.Clamp(parsedQ, 0, 1);
                    }
                }

                if (name.Equals("br", StringComparison.OrdinalIgnoreCase))
                    br = Math.Max(br, q);
                else if (name.Equals("gzip", StringComparison.OrdinalIgnoreCase))
                    gzip = Math.Max(gzip, q);
                else if (name.Equals("*", StringComparison.Ordinal))
                    star = q;
            }
        }

        if (star > 0)
        {
            if (br == 0)
                br = star;
            if (gzip == 0)
                gzip = star;
        }
        return (br, gzip);
    }

    private static ReadOnlyMemory<byte> CompressBrotli(byte[] raw)
    {
        var maxLength = BrotliEncoder.GetMaxCompressedLength(raw.Length);
        var buffer = new byte[maxLength];
        if (!BrotliEncoder.TryCompress(raw, buffer, out var written, quality: 5, window: 22) || written >= raw.Length)
            return default;
        return buffer.AsMemory(0, written);
    }

    private static ReadOnlyMemory<byte> CompressGzip(byte[] raw)
    {
        using var output = new MemoryStream(raw.Length / 2);
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(raw);
        if (output.Length >= raw.Length)
            return default;
        return output.GetBuffer().AsMemory(0, (int)output.Length);
    }

    private static ReadOnlyMemory<byte>[] SplitBytesByNonce(byte[] raw, byte[] nonce)
    {
        var result = new List<ReadOnlyMemory<byte>>();
        var span = raw.AsSpan();
        var cursor = 0;
        while (cursor < span.Length)
        {
            var idx = span[cursor..].IndexOf(nonce);
            if (idx < 0)
            {
                result.Add(raw.AsMemory(cursor));
                break;
            }
            result.Add(raw.AsMemory(cursor, idx));
            cursor += idx + nonce.Length;
            if (cursor == span.Length)
                result.Add(ReadOnlyMemory<byte>.Empty);
        }
        return result.ToArray();
    }

    private static string GenerateHexNonce()
    {
        Span<byte> random = stackalloc byte[16];
        RandomNumberGenerator.Fill(random);
        return Convert.ToHexStringLower(random);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _shutdown.Cancel();
        _slots.Clear();
        _tagIndex.Clear();
        foreach (var pair in _inflight)
        {
            if (_inflight.TryRemove(pair.Key, out var gate))
                gate.Release();
        }
        _shutdown.Dispose();
        _revisionGate.Dispose();
        _refreshConcurrency.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "TurboCache 后台静默刷新路径 {Path} 失败。")]
    private static partial void BackgroundRefreshFailed(ILogger logger, string path, Exception error);

    private enum SlotFreshness
    {
        Fresh,
        EditorialStale,
        ExpiredSwr,
        Invalid,
    }

    private readonly record struct FlightKey(long Epoch, string CacheKey);

    private sealed class InflightGate
    {
        private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WaitAsync(CancellationToken cancellationToken) =>
            _tcs.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        public void Release() => _tcs.TrySetResult();
    }

    private sealed class FlightLease(TurboEdgeEngine owner, FlightKey key, InflightGate gate) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            owner._inflight.TryRemove(new KeyValuePair<FlightKey, InflightGate>(key, gate));
            gate.Release();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TurboSlot
    {
        private long _lastAccessTicks;

        public TurboSlot(
            string key,
            string path,
            string partition,
            ReadOnlyMemory<byte> rawBytes,
            ReadOnlyMemory<byte> brotliBytes,
            ReadOnlyMemory<byte> gzipBytes,
            ReadOnlyMemory<byte>[]? staticSegments,
            byte[]? cachedNonceBytes,
            string? cspTemplate,
            string? staticCspHeader,
            string? etag,
            string[] earlyHints,
            TimeSpan? browserMaxAge,
            string varyHeaderValue,
            long createdAtUtcTicks,
            long freshUntilUtcTicks,
            long staleUntilUtcTicks,
            long revision,
            bool sharedStorage,
            string[] tags,
            string[] publicCookies)
        {
            Key = key;
            Path = path;
            Partition = partition;
            RawBytes = rawBytes;
            BrotliBytes = brotliBytes;
            GzipBytes = gzipBytes;
            StaticSegments = staticSegments;
            CachedNonceBytes = cachedNonceBytes;
            ContentSecurityPolicyTemplate = cspTemplate;
            StaticCspHeader = staticCspHeader;
            ETag = etag;
            EarlyHints = earlyHints;
            BrowserMaxAge = browserMaxAge;
            VaryHeaderValue = varyHeaderValue;
            CreatedAtUtcTicks = createdAtUtcTicks;
            FreshUntilUtcTicks = freshUntilUtcTicks;
            StaleUntilUtcTicks = staleUntilUtcTicks;
            Revision = revision;
            SharedStorage = sharedStorage;
            Tags = tags;
            PublicCookies = publicCookies;
            _lastAccessTicks = createdAtUtcTicks;
            ApproxBytes = rawBytes.Length + brotliBytes.Length + gzipBytes.Length + 512;
        }

        public string Key { get; }
        public string Path { get; }
        public string Partition { get; }
        public ReadOnlyMemory<byte> RawBytes { get; }
        public ReadOnlyMemory<byte> BrotliBytes { get; }
        public ReadOnlyMemory<byte> GzipBytes { get; }
        public ReadOnlyMemory<byte>[]? StaticSegments { get; }
        public byte[]? CachedNonceBytes { get; }
        public string? ContentSecurityPolicyTemplate { get; }
        public string? StaticCspHeader { get; }
        public string? ETag { get; }
        public string[] EarlyHints { get; }
        public TimeSpan? BrowserMaxAge { get; }
        public string VaryHeaderValue { get; }
        public long CreatedAtUtcTicks { get; }
        public long FreshUntilUtcTicks { get; }
        public long StaleUntilUtcTicks { get; }
        public long Revision { get; }
        public bool SharedStorage { get; }
        public string[] Tags { get; }
        public string[] PublicCookies { get; }
        public long ApproxBytes { get; }
        public long LastAccessTicks => Volatile.Read(ref _lastAccessTicks);

        public void Touch(long nowUtcTicks) => Volatile.Write(ref _lastAccessTicks, nowUtcTicks);
    }
}
