using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Caching;
using NetPress.Sites;
using StackExchange.Redis;

namespace NetPress.Plugins.RedisCache;

internal enum RedisRuntimeStatus
{
    Disabled = 0,
    Unknown = 1,
    Healthy = 2,
    Degraded = 3,
}

internal sealed record RedisHealthSnapshot(
    RedisRuntimeStatus Status,
    string Host,
    int Port,
    string? LastErrorCode,
    string? LastErrorMessageKey,
    string? LastOperation,
    DateTimeOffset? DegradedSince,
    DateTimeOffset? LastFailedAt,
    DateTimeOffset? LastSucceededAt,
    int ConsecutiveFailures,
    bool RecoveryPending,
    bool StrictMode);

internal delegate RedisStores RedisStoreFactory(RedisConfiguration settings, string prefix, ILoggerFactory logs);

/// <summary>每个 Shell 持有一对可复用的框架适配器、运行期健康状态、熔断旁路与恢复换代控制。</summary>
internal sealed partial class RedisBackend : IDisposable
{
    private static readonly TimeSpan ErrorLogThrottleWindow = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopes;
    private readonly IDataProtector _password;
    private readonly ISiteInfo _site;
    private readonly TimeProvider _clock;
    private readonly ILoggerFactory _logs;
    private readonly ILogger<RedisBackend> _logger;
    private readonly RedisStoreFactory? _storeFactory;
    private readonly string _instance;
    private readonly bool _strictMode;

    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly SemaphoreSlim _probeGate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _gate = new();

    private readonly Meter _meter;
    private readonly Counter<long> _errorCounter;
    private readonly Counter<long> _bypassCounter;

    private RedisStores? _current;
    private Guid? _revision;
    private string _host = "";
    private int _port = 6379;
    private RedisRuntimeStatus _status = RedisRuntimeStatus.Disabled;
    private string? _lastErrorCode;
    private string? _lastErrorMessageKey;
    private string? _lastOperation;
    private DateTimeOffset? _degradedSince;
    private DateTimeOffset? _lastFailedAt;
    private DateTimeOffset? _lastSucceededAt;
    private int _consecutiveFailures;
    private Guid? _dirtyRevision;
    private Guid? _persistedDirtyRevision;
    private bool _requiresCommandCheckOnRecovery;
    private DateTimeOffset? _lastErrorLogAt;
    private int _suppressedErrorLogs;
    private bool _pendingRecoveryLog;
    private DateTimeOffset? _pendingRecoveryDegradedSince;
    private int _pendingRecoveryFailures;
    private volatile bool _retiring;
    private volatile bool _disposed;

    public RedisBackend(
        IServiceScopeFactory scopes,
        IDataProtectionProvider protection,
        ISiteInfo site,
        TimeProvider clock,
        ILoggerFactory logs,
        IConfiguration? configuration = null,
        RedisStoreFactory? storeFactory = null)
    {
        _scopes = scopes;
        _password = protection.CreateProtector(RedisSettings.PasswordPurpose);
        _site = site;
        _clock = clock;
        _logs = logs;
        _logger = logs.CreateLogger<RedisBackend>();
        _storeFactory = storeFactory;
        _instance = Hash(configuration?["ObjectCache:Instance"] ?? "default");
        _strictMode = configuration?.GetValue<bool>("Caching:Redis:StrictMode") ?? false;

        _meter = new Meter("NetPress.Cache.Redis");
        _errorCounter = _meter.CreateCounter<long>("netpress.cache.redis.errors");
        _bypassCounter = _meter.CreateCounter<long>("netpress.cache.redis.bypasses");
        _meter.CreateObservableGauge("netpress.cache.redis.healthy", ObserveHealthyGauge);
        _meter.CreateObservableGauge("netpress.cache.redis.consecutive_failures", () =>
        {
            lock (_gate)
            {
                return _disposed ? 0 : _consecutiveFailures;
            }
        });
    }

    public bool IsConfigured() => !_disposed && Volatile.Read(ref _current) is not null;

    public bool StrictMode => _strictMode;

    public void StopRefreshing() => _retiring = true;

    public void SignalWatcher()
    {
        if (_disposed || _retiring)
            return;
        try
        {
            _wake.Release();
        }
        catch (Exception error) when (error is SemaphoreFullException or ObjectDisposedException)
        {
        }
    }

    public async Task WaitNextWatcherTickAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var interval = IsConfigured() ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(5);
        using var step = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var delayTask = Task.Delay(interval, _clock, step.Token);
        var wakeTask = _wake.WaitAsync(step.Token);
        try
        {
            await Task.WhenAny(delayTask, wakeTask);
        }
        finally
        {
            await step.CancelAsync();
        }
        token.ThrowIfCancellationRequested();
    }

    public RedisHealthSnapshot GetHealthSnapshot()
    {
        lock (_gate)
        {
            return new RedisHealthSnapshot(
                _status,
                _host,
                _port,
                _lastErrorCode,
                _lastErrorMessageKey,
                _lastOperation,
                _degradedSince,
                _lastFailedAt,
                _lastSucceededAt,
                _consecutiveFailures,
                IsRecoveryPendingLocked(_revision),
                _strictMode);
        }
    }

    public RedisStores? TryAcquire()
    {
        lock (_gate)
        {
            if (_disposed || _current is not { } stores)
                return null;
            stores.Retain();
            return stores;
        }
    }

    public RedisStores Acquire() => TryAcquire() ?? throw new IOException("Redis 缓存尚未配置。");

    internal byte[]? ExecuteObjectRead(string operation, Func<RedisStores, byte[]?> action)
    {
        var stores = AcquireForOperation(operation, isMutation: false, returnNullWhenUnconfigured: true);
        if (stores is null)
            return null;

        using (stores)
        {
            try
            {
                var result = action(stores);
                RecordSuccess(stores);
                return result;
            }
            catch (Exception error) when (IsConnectionError(error))
            {
                RecordFailure(stores, operation, error, isMutation: false);
                throw RedisErrors.WrapForPipeline(operation, error, _strictMode);
            }
        }
    }

    internal async ValueTask<T> ExecuteReadAsync<T>(
        string operation,
        bool returnNullWhenUnconfigured,
        Func<RedisStores, ValueTask<T>> action,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stores = AcquireForOperation(operation, isMutation: false, returnNullWhenUnconfigured);
        if (stores is null)
            return default!;

        using (stores)
        {
            try
            {
                var result = await action(stores);
                RecordSuccess(stores);
                return result;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && IsConnectionError(error))
            {
                RecordFailure(stores, operation, error, isMutation: false);
                throw RedisErrors.WrapForPipeline(operation, error, _strictMode);
            }
        }
    }

    internal void ExecuteObjectWrite(string operation, bool isMutation, Action<RedisStores> action)
    {
        var stores = AcquireForOperation(operation, isMutation, returnNullWhenUnconfigured: false)!;
        using (stores)
        {
            try
            {
                action(stores);
                RecordSuccess(stores);
            }
            catch (Exception error) when (IsConnectionError(error))
            {
                RecordFailure(stores, operation, error, isMutation);
                throw RedisErrors.WrapForPipeline(operation, error, _strictMode);
            }
        }
    }

    internal async ValueTask ExecuteWriteAsync(
        string operation,
        bool isMutation,
        Func<RedisStores, ValueTask> action,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stores = AcquireForOperation(operation, isMutation, returnNullWhenUnconfigured: false)!;
        using (stores)
        {
            try
            {
                await action(stores);
                RecordSuccess(stores);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && IsConnectionError(error))
            {
                RecordFailure(stores, operation, error, isMutation);
                throw RedisErrors.WrapForPipeline(operation, error, _strictMode);
            }
        }
    }

    private RedisStores? AcquireForOperation(string operation, bool isMutation, bool returnNullWhenUnconfigured)
    {
        string? bypassErrorCode;
        var bypassed = false;
        var emitThrottled = false;
        string throttledHost = "";
        int throttledPort = 6379;
        int throttledFailures = 0;
        int throttledSuppressed = 0;

        lock (_gate)
        {
            if (_disposed || _current is not { } stores)
            {
                if (returnNullWhenUnconfigured)
                    return null;
                throw new IOException("Redis 缓存尚未配置。");
            }

            if (_status == RedisRuntimeStatus.Degraded || IsRecoveryPendingLocked(stores.Revision))
            {
                bypassed = true;
                var now = _clock.GetUtcNow();
                _lastFailedAt = now;
                _lastOperation = operation;
                if (_consecutiveFailures < int.MaxValue)
                    _consecutiveFailures++;
                if (isMutation && stores.Revision != Guid.Empty)
                {
                    _dirtyRevision = stores.Revision;
                }

                bypassErrorCode = _lastErrorCode ?? "redis.connection_failed";
                emitThrottled = TryConsumeThrottleWindowLocked(now, out throttledSuppressed);
                if (emitThrottled)
                {
                    throttledHost = _host;
                    throttledPort = _port;
                    throttledFailures = _consecutiveFailures;
                }
            }
            else
            {
                stores.Retain();
                return stores;
            }
        }

        if (bypassed)
        {
            if (emitThrottled)
            {
                DegradedOngoing(_logger, throttledHost, throttledPort, operation, bypassErrorCode!, throttledFailures, throttledSuppressed);
            }

            _bypassCounter.Add(1, new KeyValuePair<string, object?>("operation", operation));
            if (isMutation)
            {
                SignalWatcher();
            }

            if (_strictMode)
            {
                throw new CacheStoreStrictException($"Redis {operation} 因处于降级状态而在严格模式下失败（{bypassErrorCode}）。")
                {
                    ErrorCode = bypassErrorCode,
                };
            }

            throw new CacheStoreUnavailableException($"Redis {operation} 当前不可用，已熔断旁路（{bypassErrorCode}）。")
            {
                ErrorCode = bypassErrorCode,
                IsCircuitOpen = true,
            };
        }

        return null;
    }

    public async Task RefreshAsync(CancellationToken token)
    {
        if (_retiring || _disposed)
            return;
        CancellationTokenSource linked;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        using (linked)
        {
            // 本地保存与跨节点轮询都在锁内重新读取已提交的值，旧查询不会覆盖新版本。
            try
            {
                await _refresh.WaitAsync(linked.Token);
            }
            catch (Exception error) when (error is ObjectDisposedException || _disposed || _retiring)
            {
                return;
            }
            try
            {
                if (_retiring || _disposed)
                    return;
                await using var scope = _scopes.CreateAsyncScope();
                var settingsStore = scope.ServiceProvider.GetRequiredService<RedisSettings>();
                var settings = await settingsStore.ReadAsync(linked.Token);
                var persistedDirty = await settingsStore.ReadDirtyRevisionAsync(linked.Token);
                if (_retiring || _disposed)
                    return;

                Guid? currentRevision;
                lock (_gate)
                {
                    currentRevision = _revision;
                    if (_dirtyRevision is null && persistedDirty is { } dirty && dirty != Guid.Empty)
                    {
                        _dirtyRevision = dirty;
                        _persistedDirtyRevision = dirty;
                    }
                    else if (persistedDirty is null && _persistedDirtyRevision is { } synced && synced != settings?.Revision)
                    {
                        _dirtyRevision = null;
                        _persistedDirtyRevision = null;
                    }
                }

                var targetRevision = settings is { Enabled: true } ? settings.Revision : (Guid?)null;
                if (targetRevision == currentRevision && !(settings is { Enabled: true } && Volatile.Read(ref _current) is null))
                    return;

                RedisStores? next = null;
                if (settings is { Enabled: true })
                {
                    try
                    {
                        next = Create(settings, settings.Revision);
                    }
                    catch (CryptographicException error)
                    {
                        CannotDecrypt(_logger);
                        Swap(null, revision: null, settings.Host, settings.Port, disabled: false, decryptError: error);
                        return;
                    }
                }

                Swap(next, targetRevision, settings?.Host ?? "", settings?.Port ?? 6379, disabled: settings is not { Enabled: true }, decryptError: null);
                if (next is not null)
                {
                    SignalWatcher();
                }
            }
            catch (OperationCanceledException) when (_disposed && !token.IsCancellationRequested)
            {
            }
            finally
            {
                try
                {
                    _refresh.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    public async Task RunWatcherMaintenanceAsync(CancellationToken token)
    {
        await PersistDirtyRevisionIfNeededAsync(token);
        await RefreshAsync(token);
        if (IsConfigured())
        {
            await ProbeAndRecoverAsync(token);
        }
    }

    internal async Task PersistDirtyRevisionIfNeededAsync(CancellationToken token)
    {
        Guid dirty;
        lock (_gate)
        {
            if (_disposed || _retiring || _dirtyRevision is not { } rev || rev == Guid.Empty || _persistedDirtyRevision == rev)
                return;
            dirty = rev;
        }

        await using var scope = _scopes.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<RedisSettings>();
        await settings.MarkDirtyRevisionAsync(dirty, token);
        lock (_gate)
        {
            if (_dirtyRevision == dirty)
                _persistedDirtyRevision = dirty;
        }
    }

    internal async Task ProbeAndRecoverAsync(CancellationToken token)
    {
        if (_retiring || _disposed)
            return;

        await _probeGate.WaitAsync(token);
        try
        {
            if (_retiring || _disposed)
                return;

            var stores = TryAcquire();
            if (stores is null)
                return;

            bool verifyWrite;
            lock (_gate)
            {
                verifyWrite = _requiresCommandCheckOnRecovery;
            }

            try
            {
                using (stores)
                {
                    try
                    {
                        await stores.PingAsync(_clock, verifyWrite, token);
                    }
                    catch (Exception error) when (!token.IsCancellationRequested && error is not OperationCanceledException and not OutOfMemoryException)
                    {
                        RecordFailure(stores, "health-probe", error, isMutation: false);
                        return;
                    }
                }

                bool needsRotation;
                lock (_gate)
                {
                    if (_disposed || !ReferenceEquals(_current, stores))
                        return;
                    needsRotation = IsRecoveryPendingLocked(stores.Revision);
                }

                if (!needsRotation)
                {
                    RecordHealthy(stores, namespaceRotated: false);
                    return;
                }

                // 恢复轮转必须在 _refresh 信号量之外执行，避免 SettingsHooks.Changed 回调 RefreshAsync 时重入死锁。
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    var settings = scope.ServiceProvider.GetRequiredService<RedisSettings>();
                    _ = await settings.RotateIfCurrentAsync(stores.Revision, token);
                }
                catch (Exception error) when (!token.IsCancellationRequested && error is not OperationCanceledException and not OutOfMemoryException)
                {
                    RecordFailure(stores, "recovery-rotate", error, isMutation: true);
                    return;
                }

                await RefreshAsync(token);
                var nextStores = TryAcquire();
                if (nextStores is null)
                    return;

                using (nextStores)
                {
                    try
                    {
                        await nextStores.PingAsync(_clock, verifyWrite, token);
                    }
                    catch (Exception error) when (!token.IsCancellationRequested && error is not OperationCanceledException and not OutOfMemoryException)
                    {
                        RecordFailure(nextStores, "recovery-verify", error, isMutation: true);
                        return;
                    }

                    lock (_gate)
                    {
                        if (_dirtyRevision == stores.Revision)
                        {
                            _dirtyRevision = null;
                            _persistedDirtyRevision = null;
                        }
                    }

                    RecordHealthy(nextStores, namespaceRotated: true);
                }
            }
            finally
            {
                await PersistDirtyRevisionIfNeededAsync(token);
            }
        }
        finally
        {
            _probeGate.Release();
        }
    }

    public async Task<(bool Success, string? ErrorCode, string? MessageKey)> ProbeNowAsync(CancellationToken token)
    {
        if (_disposed)
            return (false, "redis.not_configured", "Redis cache is not configured or enabled.");

        var stores = TryAcquire();
        if (stores is null)
        {
            var snap = GetHealthSnapshot();
            if (snap.LastErrorCode == "redis.decrypt_failed")
                return (false, snap.LastErrorCode, snap.LastErrorMessageKey);
            return (false, "redis.not_configured", "Redis cache is not configured or enabled.");
        }

        using (stores)
        {
            try
            {
                await stores.PingAsync(_clock, verifyWriteCapability: true, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is not OperationCanceledException and not OutOfMemoryException)
            {
                RecordFailure(stores, "explicit-probe", error, isMutation: false);
                var info = RedisErrors.Classify(error);
                return (false, info.ErrorCode, info.MessageKey);
            }
        }

        await ProbeAndRecoverAsync(token);
        var updated = GetHealthSnapshot();
        return updated.Status == RedisRuntimeStatus.Degraded
            ? (false, updated.LastErrorCode ?? "redis.connection_failed", updated.LastErrorMessageKey ?? "Unable to reach the Redis server.")
            : (true, null, null);
    }

    public async Task<bool> TestAsync(RedisConfiguration configuration, CancellationToken token) =>
        (await TestDetailedAsync(configuration, token)).Success;

    /// <summary>探测 Redis 连接与标签缓存读写，并返回是否成功及是否实际发起了 Redis 请求。</summary>
    public async Task<(bool Success, bool Attempted)> TryTestAsync(RedisConfiguration configuration, CancellationToken token)
    {
        var result = await TestDetailedAsync(configuration, token);
        return (result.Success, result.Attempted);
    }

    /// <summary>探测指定候选 Redis 连接并返回详尽分类结果（不影响运行期熔断状态）。</summary>
    public async Task<(bool Success, bool Attempted, string? ErrorCode, string? MessageKey)> TestDetailedAsync(RedisConfiguration configuration, CancellationToken token)
    {
        var attempted = false;
        try
        {
            // 使用独立命名空间和短 TTL，测试草稿不会改动运行中的缓存。
            using var probe = Create(configuration, Guid.NewGuid(), attachEvents: false);
            attempted = true;
            const string key = "connection-test";
            byte[] value = [42];
            var ttl = TimeSpan.FromSeconds(30);
            await probe.Objects.SetAsync(key, value, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, token);
            if (await probe.Objects.GetAsync(key, token) is not [42])
                return (false, true, "redis.probe_mismatch", "Redis connection test failed. Check the address, credentials, TLS, and cache permissions.");
            await probe.Objects.RemoveAsync(key, token);
            if (await probe.Objects.GetAsync(key, token) is not null)
                return (false, true, "redis.probe_mismatch", "Redis connection test failed. Check the address, credentials, TLS, and cache permissions.");

            var pageKey = "page-test-" + Guid.NewGuid().ToString("N");
            var pageTag = "tag-test-" + Guid.NewGuid().ToString("N");
            await probe.Pages.SetAsync(pageKey, value, [pageTag], ttl, token);
            if (await probe.Pages.GetAsync(pageKey, token) is not [42])
                return (false, true, "redis.probe_mismatch", "Redis connection test failed. Check the address, credentials, TLS, and cache permissions.");
            await probe.Pages.EvictByTagAsync(pageTag, token);
            if (await probe.Pages.GetAsync(pageKey, token) is not null)
                return (false, true, "redis.probe_mismatch", "Redis connection test failed. Check the address, credentials, TLS, and cache permissions.");

            return (true, true, null, null);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            (IsConnectionError(error) || error is CryptographicException or ArgumentException))
        {
            var info = RedisErrors.Classify(error);
            return (false, attempted, info.ErrorCode, info.MessageKey);
        }
    }

    internal static RedisStores CreateTestStores(
        Guid revision,
        string host,
        int port,
        IDistributedCache objects,
        IOutputCacheStore pages,
        Func<bool, CancellationToken, Task> probe) =>
        new(revision, host, port, objects, pages, probe);

    internal static bool IsConnectionError(Exception error) => RedisErrors.IsConnectionError(error);

    internal void HandleConnectionFailed(RedisStores stores, ConnectionFailedEventArgs args)
    {
        var error = args.Exception ?? new IOException($"Redis 连接失败：{args.FailureType}");
        RecordFailure(stores, "connection", error, isMutation: false);
        SignalWatcher();
    }

    internal void HandleConnectionRestored(RedisStores stores)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_current, stores))
                return;
        }
        SignalWatcher();
    }

    private RedisStores Create(RedisConfiguration settings, Guid revision, bool attachEvents = true)
    {
        var uid = _site.Current.Uid;
        var siteScope = uid == Guid.Empty ? "global" : uid.ToString("N");
        var prefix = $"netpress:redis:1:{_instance}:{siteScope}:{revision:N}:";

        if (_storeFactory is not null)
        {
            var custom = _storeFactory(settings, prefix, _logs);
            if (attachEvents)
                custom.AttachLifecycle(this);
            return custom;
        }

        var endpoint = new ConfigurationOptions
        {
            User = settings.Username,
            Password = string.IsNullOrEmpty(settings.ProtectedPassword) ? null : _password.Unprotect(settings.ProtectedPassword),
            Ssl = settings.Tls,
            ConnectTimeout = 2000,
            AsyncTimeout = 2000,
            SyncTimeout = 2000,
            ConnectRetry = 0,
            AbortOnConnectFail = false,
            BacklogPolicy = BacklogPolicy.FailFast,
        };
        endpoint.EndPoints.Add(settings.Host, settings.Port);
        var stores = new RedisStores(endpoint, revision, settings.Host, settings.Port, prefix, _logs);
        if (attachEvents)
            stores.AttachLifecycle(this);
        return stores;
    }

    private void RecordSuccess(RedisStores stores)
    {
        var now = _clock.GetUtcNow();
        var logRecovery = false;
        var priorFailures = 0;
        var downtimeSeconds = 0d;
        string host;
        int port;
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_current, stores))
                return;
            if (_status == RedisRuntimeStatus.Degraded || IsRecoveryPendingLocked(stores.Revision))
                return;

            host = _host;
            port = _port;
            if (_pendingRecoveryLog)
            {
                logRecovery = true;
                priorFailures = _pendingRecoveryFailures;
                downtimeSeconds = _pendingRecoveryDegradedSince is { } since ? Math.Max(0, (now - since).TotalSeconds) : 0;
                _pendingRecoveryLog = false;
                _pendingRecoveryDegradedSince = null;
                _pendingRecoveryFailures = 0;
            }

            _status = RedisRuntimeStatus.Healthy;
            _lastSucceededAt = now;
            _consecutiveFailures = 0;
            _lastErrorCode = null;
            _lastErrorMessageKey = null;
            _lastOperation = null;
            _degradedSince = null;
            _suppressedErrorLogs = 0;
            _lastErrorLogAt = null;
        }

        if (logRecovery && _logger.IsEnabled(LogLevel.Information))
        {
            var roundedSeconds = Math.Round(downtimeSeconds, 1);
            RecoveredWithRotation(_logger, host, port, roundedSeconds, priorFailures);
        }
    }

    private void RecordHealthy(RedisStores stores, bool namespaceRotated)
    {
        var now = _clock.GetUtcNow();
        var recoveredFromDegraded = false;
        var priorFailures = 0;
        var downtimeSeconds = 0d;
        string host;
        int port;

        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_current, stores))
                return;

            host = _host;
            port = _port;
            recoveredFromDegraded = _status == RedisRuntimeStatus.Degraded || _pendingRecoveryLog;
            priorFailures = _status == RedisRuntimeStatus.Degraded ? _consecutiveFailures : _pendingRecoveryFailures;
            var sinceToUse = _degradedSince ?? _pendingRecoveryDegradedSince;
            downtimeSeconds = sinceToUse is { } since ? Math.Max(0, (now - since).TotalSeconds) : 0;

            _status = RedisRuntimeStatus.Healthy;
            _lastSucceededAt = now;
            _consecutiveFailures = 0;
            _lastErrorCode = null;
            _lastErrorMessageKey = null;
            _lastOperation = null;
            _degradedSince = null;
            _requiresCommandCheckOnRecovery = false;
            _suppressedErrorLogs = 0;
            _lastErrorLogAt = null;
            _pendingRecoveryLog = false;
            _pendingRecoveryDegradedSince = null;
            _pendingRecoveryFailures = 0;
        }

        if (recoveredFromDegraded && _logger.IsEnabled(LogLevel.Information))
        {
            var roundedSeconds = Math.Round(downtimeSeconds, 1);
            if (namespaceRotated)
                RecoveredWithRotation(_logger, host, port, roundedSeconds, priorFailures);
            else
                Recovered(_logger, host, port, roundedSeconds, priorFailures);
        }
    }

    private void RecordFailure(RedisStores stores, string operation, Exception error, bool isMutation)
    {
        var now = _clock.GetUtcNow();
        var info = RedisErrors.Classify(error);
        var summary = RedisErrors.SummarizeForLog(error);
        var host = stores.Host;
        var port = stores.Port;
        var edgeTransition = false;
        var emitThrottled = false;
        var suppressed = 0;
        var failures = 0;

        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_current, stores))
                return;

            edgeTransition = _status != RedisRuntimeStatus.Degraded;
            _status = RedisRuntimeStatus.Degraded;
            _degradedSince ??= now;
            _lastFailedAt = now;
            _lastOperation = operation;
            _lastErrorCode = info.ErrorCode;
            _lastErrorMessageKey = info.MessageKey;
            _requiresCommandCheckOnRecovery |= info.RequiresCommandCheckOnRecovery;
            if (_consecutiveFailures < int.MaxValue)
                _consecutiveFailures++;
            failures = _consecutiveFailures;
            if (isMutation && stores.Revision != Guid.Empty)
            {
                _dirtyRevision = stores.Revision;
            }

            if (edgeTransition)
            {
                _lastErrorLogAt = now;
                _suppressedErrorLogs = 0;
            }
            else if (_lastErrorLogAt is not { } lastLog || now - lastLog >= ErrorLogThrottleWindow)
            {
                emitThrottled = true;
                suppressed = _suppressedErrorLogs;
                _lastErrorLogAt = now;
                _suppressedErrorLogs = 0;
            }
            else
            {
                _suppressedErrorLogs++;
            }
        }

        _errorCounter.Add(1,
            new KeyValuePair<string, object?>("operation", operation),
            new KeyValuePair<string, object?>("error_type", info.ErrorCode));

        if (edgeTransition)
            DegradedEntered(_logger, host, port, operation, info.ErrorCode, summary);
        else if (emitThrottled)
            DegradedOngoing(_logger, host, port, operation, info.ErrorCode, failures, suppressed);

        SignalWatcher();
    }

    private bool TryConsumeThrottleWindowLocked(DateTimeOffset now, out int suppressed)
    {
        if (_lastErrorLogAt is { } lastLog && now - lastLog < ErrorLogThrottleWindow)
        {
            _suppressedErrorLogs++;
            suppressed = 0;
            return false;
        }

        suppressed = _suppressedErrorLogs;
        _lastErrorLogAt = now;
        _suppressedErrorLogs = 0;
        return true;
    }

    private bool IsRecoveryPendingLocked(Guid? currentRevision) =>
        _dirtyRevision is { } dirty && dirty != Guid.Empty && currentRevision is { } current && dirty == current;

    private IEnumerable<Measurement<int>> ObserveHealthyGauge()
    {
        lock (_gate)
        {
            if (_disposed || _status is RedisRuntimeStatus.Disabled or RedisRuntimeStatus.Unknown)
                return [];
            return [new Measurement<int>(_status == RedisRuntimeStatus.Healthy ? 1 : 0)];
        }
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 8));

    private void Swap(RedisStores? next, Guid? revision, string host, int port, bool disabled, CryptographicException? decryptError)
    {
        RedisStores? previous;
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            if (_disposed)
            {
                previous = next;
            }
            else
            {
                previous = _current;
                var endpointSame = string.Equals(_host, host, StringComparison.OrdinalIgnoreCase) && _port == port;
                var wasDegraded = _status == RedisRuntimeStatus.Degraded;
                var priorSince = _degradedSince;
                var priorFailures = _consecutiveFailures;

                Volatile.Write(ref _current, next);
                _revision = revision;
                _host = host;
                _port = port;
                _lastErrorLogAt = null;
                _suppressedErrorLogs = 0;

                if (disabled)
                {
                    _status = RedisRuntimeStatus.Disabled;
                    _lastErrorCode = null;
                    _lastErrorMessageKey = null;
                    _lastOperation = null;
                    _degradedSince = null;
                    _lastFailedAt = null;
                    _consecutiveFailures = 0;
                    _dirtyRevision = null;
                    _persistedDirtyRevision = null;
                    _requiresCommandCheckOnRecovery = false;
                    _pendingRecoveryLog = false;
                    _pendingRecoveryDegradedSince = null;
                    _pendingRecoveryFailures = 0;
                }
                else if (decryptError is not null)
                {
                    _status = RedisRuntimeStatus.Degraded;
                    _degradedSince ??= now;
                    _lastFailedAt = now;
                    _lastOperation = "decrypt";
                    _lastErrorCode = "redis.decrypt_failed";
                    _lastErrorMessageKey = "Saved Redis credentials cannot be decrypted. Check the data protection key ring.";
                    _consecutiveFailures++;
                    _pendingRecoveryLog = false;
                    _pendingRecoveryDegradedSince = null;
                    _pendingRecoveryFailures = 0;
                }
                else
                {
                    _status = IsRecoveryPendingLocked(revision) ? RedisRuntimeStatus.Degraded : RedisRuntimeStatus.Unknown;
                    if (_status == RedisRuntimeStatus.Unknown)
                    {
                        _lastErrorCode = null;
                        _lastErrorMessageKey = null;
                        _lastOperation = null;
                        _degradedSince = null;
                        _consecutiveFailures = 0;
                        _requiresCommandCheckOnRecovery = false;
                        if (wasDegraded && endpointSame)
                        {
                            _pendingRecoveryLog = true;
                            _pendingRecoveryDegradedSince = priorSince;
                            _pendingRecoveryFailures = priorFailures;
                        }
                        else
                        {
                            _pendingRecoveryLog = false;
                            _pendingRecoveryDegradedSince = null;
                            _pendingRecoveryFailures = 0;
                        }
                    }
                }
            }
        }
        previous?.Dispose();
    }

    public void Dispose()
    {
        RedisStores? previous;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _retiring = true;
            previous = _current;
            Volatile.Write(ref _current, null);
            _revision = null;
        }
        _lifetime.Cancel();
        previous?.Dispose();
        _meter.Dispose();
        _wake.Dispose();
        _refresh.Dispose();
        _probeGate.Dispose();
        _lifetime.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "本站 Redis 凭据暂时无法解密，请核对节点的数据保护密钥环。")]
    private static partial void CannotDecrypt(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Redis 缓存不可达，已切换为回源降级模式：{Host}:{Port}（操作：{Operation}，错误码：{ErrorCode}，详情：{Summary}）。")]
    private static partial void DegradedEntered(ILogger logger, string host, int port, string operation, string errorCode, string summary);

    [LoggerMessage(Level = LogLevel.Error, Message = "Redis 缓存持续处于降级状态：{Host}:{Port}（操作：{Operation}，错误码：{ErrorCode}，累计失败 {Failures} 次，最近窗口内折叠重复告警 {Suppressed} 次）。")]
    private static partial void DegradedOngoing(ILogger logger, string host, int port, string operation, string errorCode, int failures, int suppressed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Redis 缓存连接已恢复：{Host}:{Port}（降级持续 {DowntimeSeconds}s，先前累计失败 {PriorFailures} 次）。")]
    private static partial void Recovered(ILogger logger, string host, int port, double downtimeSeconds, int priorFailures);

    [LoggerMessage(Level = LogLevel.Information, Message = "Redis 缓存连接已恢复并已自动轮转命名空间代际以防陈旧缓存：{Host}:{Port}（降级持续 {DowntimeSeconds}s，先前累计失败 {PriorFailures} 次）。")]
    private static partial void RecoveredWithRotation(ILogger logger, string host, int port, double downtimeSeconds, int priorFailures);
}

/// <summary>同一版本内的对象缓存与输出缓存共享单个多路复用连接和独立 SocketManager，卸载时可完整回收。</summary>
internal sealed class RedisStores : IDisposable
{
    private readonly ServiceProvider? _services;
    private readonly SocketManager? _sockets;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly ConfigurationOptions? _connection;
    private readonly IDistributedCache? _objectsOverride;
    private readonly IOutputCacheStore? _pagesOverride;
    private readonly Func<bool, CancellationToken, Task>? _probeOverride;
    private IConnectionMultiplexer? _multiplexer;
    private RedisBackend? _owner;
    private volatile bool _disposed;
    private int _owners = 1;

    public RedisStores(ConfigurationOptions connection, Guid revision, string host, int port, string prefix, ILoggerFactory logs)
    {
        Revision = revision;
        Host = host;
        Port = port;
        _sockets = new SocketManager("NetPress.Redis", useHighPrioritySocketThreads: false);
        _connection = connection.Clone();
        _connection.SocketManager = _sockets;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(logs);
        services.AddStackExchangeRedisCache(options =>
        {
            options.ConfigurationOptions = _connection;
            options.ConnectionMultiplexerFactory = GetMultiplexerAsync;
            options.InstanceName = prefix + "objects:";
        });
        services.AddStackExchangeRedisOutputCache(options =>
        {
            options.ConfigurationOptions = _connection;
            options.ConnectionMultiplexerFactory = GetMultiplexerAsync;
            options.InstanceName = prefix + "output:";
        });
        _services = services.BuildServiceProvider();
    }

    internal RedisStores(
        Guid revision,
        string host,
        int port,
        IDistributedCache objects,
        IOutputCacheStore pages,
        Func<bool, CancellationToken, Task> probe)
    {
        Revision = revision;
        Host = host;
        Port = port;
        _objectsOverride = objects;
        _pagesOverride = pages;
        _probeOverride = probe;
    }

    public Guid Revision { get; }
    public string Host { get; }
    public int Port { get; }

    internal void AttachLifecycle(RedisBackend owner) => _owner = owner;

    internal void SimulateConnectionFailed(Exception? error = null) =>
        _owner?.HandleConnectionFailed(this, new ConnectionFailedEventArgs(this, null!, ConnectionType.Interactive, ConnectionFailureType.SocketFailure, error ?? new IOException("simulated"), "simulated"));

    internal void SimulateConnectionRestored() => _owner?.HandleConnectionRestored(this);

    private async Task<IConnectionMultiplexer> GetMultiplexerAsync()
    {
        if (Volatile.Read(ref _multiplexer) is { } existing)
            return existing;

        await _connectGate.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_multiplexer is { } ready)
                return ready;

            var created = await ConnectionMultiplexer.ConnectAsync(_connection!);
            if (_disposed)
            {
                await created.DisposeAsync();
                throw new ObjectDisposedException(nameof(RedisStores));
            }
            created.ConnectionFailed += OnConnectionFailed;
            created.ConnectionRestored += OnConnectionRestored;
            Volatile.Write(ref _multiplexer, created);
            return created;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public async Task PingAsync(TimeProvider clock, bool verifyWriteCapability, CancellationToken cancellationToken)
    {
        if (_probeOverride is not null)
        {
            await _probeOverride(verifyWriteCapability, cancellationToken);
            return;
        }

        var mux = await GetMultiplexerAsync().WaitAsync(TimeSpan.FromSeconds(2), clock, cancellationToken);
        var db = mux.GetDatabase();
        await db.PingAsync().WaitAsync(TimeSpan.FromSeconds(2), clock, cancellationToken);
        if (verifyWriteCapability)
        {
            var probeKey = "netpress:probe:" + Guid.NewGuid().ToString("N");
            await Objects.SetAsync(probeKey, [1], new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(15) }, cancellationToken);
            _ = await Objects.GetAsync(probeKey, cancellationToken);
            await Objects.RemoveAsync(probeKey, cancellationToken);
        }
    }

    private void OnConnectionFailed(object? sender, ConnectionFailedEventArgs args)
    {
        if (!_disposed)
            _owner?.HandleConnectionFailed(this, args);
    }

    private void OnConnectionRestored(object? sender, ConnectionFailedEventArgs args)
    {
        if (!_disposed)
            _owner?.HandleConnectionRestored(this);
    }

    public IDistributedCache Objects => _objectsOverride ?? _services!.GetRequiredService<IDistributedCache>();
    public IOutputCacheStore Pages => _pagesOverride ?? _services!.GetRequiredService<IOutputCacheStore>();
    public void Retain() => Interlocked.Increment(ref _owners);

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _owners) != 0)
            return;

        _disposed = true;
        _owner = null;
        if (Interlocked.Exchange(ref _multiplexer, null) is { } mux)
        {
            mux.ConnectionFailed -= OnConnectionFailed;
            mux.ConnectionRestored -= OnConnectionRestored;
            mux.Dispose();
        }
        _services?.Dispose();
        _sockets?.Dispose();
        _connectGate.Dispose();
    }
}

/// <summary>同步其他节点配置版本并执行主动轻量健康探测与恢复后命名空间轮转。</summary>
internal sealed partial class RedisSettingsWatcher(RedisBackend backend, ILogger<RedisSettingsWatcher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await backend.RunWatcherMaintenanceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                RefreshFailed(log, error);
            }

            try
            {
                await backend.WaitNextWatcherTickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "无法刷新或探测本站 Redis 缓存状态。")]
    private static partial void RefreshFailed(ILogger logger, Exception exception);
}
