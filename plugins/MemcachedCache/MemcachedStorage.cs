using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Enyim.Caching;
using Enyim.Caching.Configuration;
using Enyim.Caching.Memcached;
using Enyim.Caching.Memcached.Results;
using Microsoft.Extensions.Logging;
using NetPress.Sites;

namespace NetPress.Plugins.MemcachedCache;

/// <summary>共享一个 Memcached 连接池，区分缓存未命中与服务器未确认操作。</summary>
internal sealed class MemcachedStorage(MemcachedConfiguration configuration, ISiteInfo site, string instance,
    TimeProvider clock, ILoggerFactory log) : IDisposable
{
    private const int Missing = 1;
    private const int Exists = 2;
    private readonly Lock _initialization = new();
    private readonly string _revision = configuration.Revision == Guid.Empty ? "" : $":r:{configuration.Revision:N}";
    private MemcachedClient? _client;
    private DateTimeOffset _nextAttempt;
    private Exception? _initializationError;
    private int _owners = 1;

    public string? SitePrefix
    {
        get
        {
            var uid = site.Current.Uid;
            return uid == Guid.Empty ? null : $"np:mc:1:{instance}:{uid:N}{_revision}";
        }
    }

    private MemcachedClient Client
    {
        get
        {
            if (Volatile.Read(ref _client) is { } client)
                return client;
            lock (_initialization)
            {
                if (_client is not null)
                    return _client;
                if (clock.GetUtcNow() < _nextAttempt)
                    throw new IOException("Memcached 连接池暂不可用。", _initializationError);
                try
                {
                    client = CreateClient();
                    Volatile.Write(ref _client, client);
                    _initializationError = null;
                    return client;
                }
                catch (Exception error) when (error is SocketException or TimeoutException or IOException or ArgumentException)
                {
                    _nextAttempt = clock.GetUtcNow() + TimeSpan.FromSeconds(2);
                    _initializationError = error;
                    throw new IOException("Memcached 无法初始化连接池。", error);
                }
            }
        }
    }

    private MemcachedClient CreateClient()
    {
        var options = new MemcachedClientOptions
        {
            SocketPool = new SocketPoolOptions
            {
                MinPoolSize = 1,
                ConnectionTimeout = TimeSpan.FromSeconds(1),
                ReceiveTimeout = TimeSpan.FromSeconds(2),
                InitPoolTimeout = TimeSpan.FromSeconds(2),
                DeadTimeout = TimeSpan.FromSeconds(2),
            },
        };
        options.AddServer(configuration.Host, configuration.Port);
        return new MemcachedClient(log, new MemcachedClientConfiguration(log, options));
    }

    public IGetOperationResult<byte[]> Read(string key)
    {
        try
        {
            return CheckRead(Client.ExecuteGet<byte[]>(key));
        }
        catch (Exception error) when (IsDriverError(error))
        {
            throw new IOException("Memcached 读取失败。", error);
        }
    }

    public async Task<IGetOperationResult<byte[]>> ReadAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return CheckRead(await Client.GetAsync<byte[]>(key).WaitAsync(token));
        }
        catch (Exception error) when (IsDriverError(error))
        {
            throw new IOException("Memcached 读取失败。", error);
        }
    }

    private static IGetOperationResult<byte[]> CheckRead(IGetOperationResult<byte[]> result)
    {
        if (!result.Success && result.StatusCode != Missing)
            throw new IOException("Memcached 读取失败。", result.Exception);
        return result;
    }

    public async Task<IDictionary<string, byte[]>> ReadManyAsync(string[] keys, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return await Client.GetAsync<byte[]>(keys).WaitAsync(token);
        }
        catch (Exception error) when (IsDriverError(error))
        {
            throw new IOException("Memcached 批量读取失败。", error);
        }
    }

    public async Task StoreAsync(string key, byte[] value, TimeSpan lifetime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!await Client.StoreAsync(StoreMode.Set, key, value, Seconds(lifetime)).WaitAsync(token))
                throw new IOException("Memcached 未确认写入。");
        }
        catch (Exception error) when (IsDriverError(error))
        {
            throw new IOException("Memcached 未确认写入。", error);
        }
    }

    public void Store(string key, byte[] value, TimeSpan lifetime)
    {
        try
        {
            if (!Client.Store(StoreMode.Set, key, value, Seconds(lifetime)))
                throw new IOException("Memcached 未确认写入。");
        }
        catch (Exception error) when (IsDriverError(error))
        {
            throw new IOException("Memcached 未确认写入。", error);
        }
    }

    public async Task<byte[]> GetOrAddTagAsync(string key, TimeSpan lifetime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var value = Guid.NewGuid().ToByteArray();
        try
        {
            if (await Client.StoreAsync(StoreMode.Add, key, value, Seconds(lifetime)).WaitAsync(token))
                return value;
        }
        catch (Exception error) when (IsDriverError(error))
        {
            throw new IOException("Memcached 标签读取失败。", error);
        }
        return (await ReadAsync(key, token)).Value is { Length: 16 } current
            ? current : throw new IOException("Memcached 标签版本不可用。");
    }

    public async Task RemoveAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            CheckRemove(await Client.ExecuteRemoveAsync(key).WaitAsync(token));
        }
        catch (Exception error) when (IsDriverError(error))
        {
            throw new IOException("Memcached 未确认删除。", error);
        }
    }

    public void Remove(string key)
    {
        try
        {
            CheckRemove(Client.ExecuteRemove(key));
        }
        catch (Exception error) when (IsDriverError(error))
        {
            throw new IOException("Memcached 未确认删除。", error);
        }
    }

    private static void CheckRemove(IRemoveOperationResult result)
    {
        if (!result.Success && result.InnerResult?.StatusCode != Missing)
            throw new IOException("Memcached 未确认删除。", result.Exception);
    }

    public void Refresh(string key, byte[] value, TimeSpan lifetime, ulong cas, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            // CAS 失败且为替换或删除，说明并发写入已生效，不能复活上一个值。
            var result = Client.ExecuteCas(StoreMode.Replace, key, value, Seconds(lifetime), cas);
            if (!result.Success && result.StatusCode is not (Missing or Exists))
                throw new IOException("Memcached 未确认滑动过期刷新。", result.Exception);
        }
        catch (Exception error) when (IsDriverError(error))
        {
            throw new IOException("Memcached 未确认滑动过期刷新。", error);
        }
    }

    public Task RefreshAsync(string key, byte[] value, TimeSpan lifetime, ulong cas, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // EnyimMemcachedCore 仅提供同步 CAS API，卸载到线程池执行以避免阻塞请求续体。
        return Task.Run(() => Refresh(key, value, lifetime, cas, token), token).WaitAsync(token);
    }

    private static bool IsDriverError(Exception error) =>
        error is SocketException or TimeoutException or InvalidOperationException;

    private static TimeSpan Seconds(TimeSpan lifetime) => lifetime == TimeSpan.Zero ? TimeSpan.Zero :
        TimeSpan.FromSeconds(Math.Min(Math.Ceiling(lifetime.TotalSeconds), int.MaxValue));

    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public void Retain() => Interlocked.Increment(ref _owners);

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _owners) == 0)
            _client?.Dispose();
    }
}
