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
    private readonly Lock _gate = new();
    private MemcachedStorage? _current;
    private MemcachedConfiguration? _configuration;
    private volatile bool _retiring;

    public bool IsConfigured() => Volatile.Read(ref _current) is not null;

    public MemcachedStorage Acquire() => TryAcquire() ?? throw new IOException("Memcached 尚未配置。");

    public MemcachedStorage? TryAcquire()
    {
        lock (_gate)
        {
            var current = _current;
            current?.Retain();
            return current;
        }
    }

    public async Task RefreshAsync(CancellationToken token)
    {
        if (_retiring)
            return;
        await _refresh.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var settings = await scope.ServiceProvider.GetRequiredService<MemcachedSettings>().ReadAsync(token);
            if (_retiring || settings == _configuration)
                return;

            Swap(settings is { Enabled: true } ? Create(settings) : null);
            _configuration = settings;
        }
        finally
        {
            _refresh.Release();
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
            previous = _current;
            Volatile.Write(ref _current, next);
        }
        previous?.Dispose();
    }

    public void Dispose()
    {
        Swap(null);
        _refresh.Dispose();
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
