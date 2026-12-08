using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Sites;
using StackExchange.Redis;

namespace NetPress.Plugins.RedisCache;

/// <summary>每个 Shell 持有一对可复用的框架适配器。连接设置变更时，旧请求可用完自己的版本。</summary>
internal sealed partial class RedisBackend(IServiceScopeFactory scopes, IDataProtectionProvider protection,
    ISiteInfo site, ILoggerFactory logs, IConfiguration? configuration = null) : IDisposable
{
    private readonly IDataProtector _password = protection.CreateProtector(RedisSettings.PasswordPurpose);
    private readonly string _instance = Hash(configuration?["ObjectCache:Instance"] ?? "default");
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _gate = new();
    private RedisStores? _current;
    private Guid? _revision;
    private volatile bool _retiring;
    private volatile bool _disposed;

    public bool IsConfigured() => !_disposed && Volatile.Read(ref _current) is not null;

    public void StopRefreshing() => _retiring = true;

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
                await using var scope = scopes.CreateAsyncScope();
                var settings = await scope.ServiceProvider.GetRequiredService<RedisSettings>().ReadAsync(linked.Token);
                if (_retiring || _disposed || settings?.Revision == _revision)
                    return;
                RedisStores? next = null;
                if (settings is { Enabled: true })
                {
                    try
                    {
                        next = Create(settings, settings.Revision);
                    }
                    catch (CryptographicException)
                    {
                        // 节点尚未取得密钥时先回源，下一轮同步会重试。
                        CannotDecrypt(logs.CreateLogger<RedisBackend>());
                        Swap(null, null);
                        return;
                    }
                }
                Swap(next, settings?.Revision);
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

    public async Task<bool> TestAsync(RedisConfiguration configuration, CancellationToken token) =>
        (await TryTestAsync(configuration, token)).Success;

    /// <summary>探测 Redis 连接与标签缓存读写，并返回是否成功及是否已完成本地配置解密并实际发起过 Redis 请求。</summary>
    public async Task<(bool Success, bool Attempted)> TryTestAsync(RedisConfiguration configuration, CancellationToken token)
    {
        var attempted = false;
        try
        {
            // 使用独立命名空间和短 TTL，测试草稿不会改动运行中的缓存。
            using var probe = Create(configuration, Guid.NewGuid());
            attempted = true;
            const string key = "connection-test";
            byte[] value = [42];
            var ttl = TimeSpan.FromSeconds(30);
            await probe.Objects.SetAsync(key, value, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, token);
            if (await probe.Objects.GetAsync(key, token) is not [42])
                return (false, true);
            await probe.Objects.RemoveAsync(key, token);
            if (await probe.Objects.GetAsync(key, token) is not null)
                return (false, true);

            var pageKey = "page-test-" + Guid.NewGuid().ToString("N");
            var pageTag = "tag-test-" + Guid.NewGuid().ToString("N");
            await probe.Pages.SetAsync(pageKey, value, [pageTag], ttl, token);
            if (await probe.Pages.GetAsync(pageKey, token) is not [42])
                return (false, true);
            await probe.Pages.EvictByTagAsync(pageTag, token);
            return (await probe.Pages.GetAsync(pageKey, token) is null, true);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            (IsConnectionError(error) || error is CryptographicException or ArgumentException))
        {
            return (false, attempted);
        }
    }

    private RedisStores Create(RedisConfiguration settings, Guid revision)
    {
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
        var uid = site.Current.Uid;
        var siteScope = uid == Guid.Empty ? "global" : uid.ToString("N");
        var prefix = $"netpress:redis:1:{_instance}:{siteScope}:{revision:N}:";
        return new RedisStores(endpoint, prefix, logs);
    }

    internal static bool IsConnectionError(Exception error) => error is RedisException or SocketException or TimeoutException or IOException;

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 8));

    private void Swap(RedisStores? next, Guid? revision)
    {
        RedisStores? previous;
        lock (_gate)
        {
            if (_disposed)
            {
                previous = next;
            }
            else
            {
                previous = _current;
                Volatile.Write(ref _current, next);
                _revision = revision;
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
        _lifetime.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "本站 Redis 凭据暂时无法解密，请核对节点的数据保护密钥环。")]
    private static partial void CannotDecrypt(ILogger logger);
}

/// <summary>同一版本内的对象缓存与输出缓存共享单个多路复用连接和独立 SocketManager，卸载时可完整回收。</summary>
internal sealed class RedisStores : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly SocketManager _sockets;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly ConfigurationOptions _connection;
    private IConnectionMultiplexer? _multiplexer;
    private volatile bool _disposed;
    private int _owners = 1;

    public RedisStores(ConfigurationOptions connection, string prefix, ILoggerFactory logs)
    {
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

            var created = await ConnectionMultiplexer.ConnectAsync(_connection);
            if (_disposed)
            {
                await created.DisposeAsync();
                throw new ObjectDisposedException(nameof(RedisStores));
            }
            Volatile.Write(ref _multiplexer, created);
            return created;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public IDistributedCache Objects => _services.GetRequiredService<IDistributedCache>();
    public IOutputCacheStore Pages => _services.GetRequiredService<IOutputCacheStore>();
    public void Retain() => Interlocked.Increment(ref _owners);

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _owners) != 0)
            return;

        _disposed = true;
        _services.Dispose();
        Interlocked.Exchange(ref _multiplexer, null)?.Dispose();
        _sockets.Dispose();
    }
}

/// <summary>其他节点从同一设置行读取版本，缓存热路径无需查询设置数据库。</summary>
internal sealed partial class RedisSettingsWatcher(RedisBackend backend, TimeProvider clock, ILogger<RedisSettingsWatcher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await backend.RefreshAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                RefreshFailed(log, error);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "无法刷新本站 Redis 连接设置。")]
    private static partial void RefreshFailed(ILogger logger, Exception exception);
}
