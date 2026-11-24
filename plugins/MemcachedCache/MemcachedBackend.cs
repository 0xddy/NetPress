using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Sites;

namespace NetPress.Plugins.MemcachedCache;

/// <summary>每个 Shell 为当前连接设置持有一个共享连接池，切换时让进行中的操作继续用完。</summary>
internal sealed class MemcachedBackend(IServiceScopeFactory scopes, ISiteInfo site, TimeProvider clock, ILoggerFactory logs,
    IConfiguration? configuration = null) : IDisposable
{
    private readonly string _instance = MemcachedStorage.Hash(configuration?["ObjectCache:Instance"] ?? "default");
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _gate = new();
    private MemcachedStorage? _current;
    private MemcachedConfiguration? _configuration;
    private volatile bool _retiring;
    private volatile bool _disposed;

    public bool IsConfigured() => !_disposed && Volatile.Read(ref _current) is not null;

    public MemcachedStorage Acquire() => TryAcquire() ?? throw new IOException("Memcached 尚未配置。");

    public MemcachedStorage? TryAcquire()
    {
        lock (_gate)
        {
            if (_disposed || _current is not { } current)
                return null;
            current.Retain();
            return current;
        }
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
                var settings = await scope.ServiceProvider.GetRequiredService<MemcachedSettings>().ReadAsync(linked.Token);
                if (_retiring || _disposed || settings == _configuration)
                    return;

                Swap(settings is { Enabled: true } ? Create(settings) : null);
                _configuration = settings;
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

    public void StopRefreshing() => _retiring = true;

    public async Task<bool> TestAsync(string host, int port, CancellationToken token)
    {
        try
        {
            using var candidate = Create(new MemcachedConfiguration { Host = host, Port = port });
            var key = $"np:mc:probe:{Guid.NewGuid():N}";
            await candidate.StoreAsync(key, [42], TimeSpan.FromSeconds(30), token);
            var read = (await candidate.ReadAsync(key, token)).Value is [42];
            await candidate.RemoveAsync(key, token);
            return read && !(await candidate.ReadAsync(key, token)).Success;
        }
        catch (IOException) when (!token.IsCancellationRequested)
        {
            return false;
        }
    }

    private MemcachedStorage Create(MemcachedConfiguration settings) => new(settings, site, _instance, clock, logs);

    private void Swap(MemcachedStorage? next)
    {
        MemcachedStorage? previous;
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
            }
        }
        previous?.Dispose();
    }

    public void Dispose()
    {
        MemcachedStorage? previous;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _retiring = true;
            previous = _current;
            Volatile.Write(ref _current, null);
        }
        _lifetime.Cancel();
        previous?.Dispose();
        _lifetime.Dispose();
    }
}

/// <summary>其他节点定期读取同一配置，缓存热路径无需访问设置数据库。</summary>
internal sealed partial class MemcachedSettingsWatcher(MemcachedBackend backend, TimeProvider clock, ILogger<MemcachedSettingsWatcher> log) : BackgroundService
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "无法刷新本站 Memcached 连接设置。")]
    private static partial void RefreshFailed(ILogger logger, Exception exception);
}
