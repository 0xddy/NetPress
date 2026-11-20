using Enyim.Caching;
using Enyim.Caching.Configuration;
using Enyim.Caching.Memcached;
using Enyim.Caching.Memcached.Results;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Data;

namespace NetPress.Caching;

/// <summary>共享一个 Memcached 连接池，区分缓存未命中与服务器未确认操作。</summary>
internal sealed class MemcachedStorage(MemcachedClient client, SiteSnapshotProvider site, string instance) : IDisposable
{
    private const int Missing = 1;
    private const int Exists = 2;

    public string? SitePrefix
    {
        get
        {
            var uid = site.Current.Uid;
            return uid == Guid.Empty ? null : $"np:mc:1:{instance}:{uid:N}";
        }
    }

    public static void Register(IServiceCollection shell, string endpoint, string instance)
    {
        if (!Uri.TryCreate("tcp://" + endpoint.Trim(), UriKind.Absolute, out var server) ||
            server.Host.Length == 0 || server.UserInfo.Length != 0 || server.AbsolutePath != "/" ||
            server.Query.Length != 0 || server.Fragment.Length != 0 || server.Port == 0)
        {
            throw new InvalidOperationException("Memcached 连接地址应为主机名及可选端口。");
        }
        shell.AddSingleton(sp =>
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
            options.AddServer(server.IdnHost, server.Port < 0 ? 11211 : server.Port);
            var log = sp.GetRequiredService<ILoggerFactory>();
            return new MemcachedStorage(new MemcachedClient(log, new MemcachedClientConfiguration(log, options)),
                sp.GetRequiredService<SiteSnapshotProvider>(), GroupedObjectCache.Hash(instance));
        });
        shell.AddKeyedSingleton<IDistributedCache, MemcachedObjectCache>("core.memcached");
        shell.AddKeyedSingleton<IOutputCacheStore, MemcachedPageCache>("memcached");
        shell.AddSingleton(new CacheStoreRegistration<IOutputCacheStore>("memcached"));
    }

    public IGetOperationResult<byte[]> Read(string key) => CheckRead(client.ExecuteGet<byte[]>(key));

    public async Task<IGetOperationResult<byte[]>> ReadAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return CheckRead(await client.GetAsync<byte[]>(key).WaitAsync(token));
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
        return await client.GetAsync<byte[]>(keys).WaitAsync(token);
    }

    public async Task StoreAsync(string key, byte[] value, TimeSpan lifetime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!await client.StoreAsync(StoreMode.Set, key, value, Seconds(lifetime)))
            throw new IOException("Memcached 未确认写入。");
    }

    public void Store(string key, byte[] value, TimeSpan lifetime)
    {
        if (!client.Store(StoreMode.Set, key, value, Seconds(lifetime)))
            throw new IOException("Memcached 未确认写入。");
    }

    public async Task<byte[]> GetOrAddTagAsync(string key, TimeSpan lifetime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var value = Guid.NewGuid().ToByteArray();
        if (await client.StoreAsync(StoreMode.Add, key, value, Seconds(lifetime)))
            return value;
        return (await ReadAsync(key, token)).Value is { Length: 16 } current
            ? current : throw new IOException("Memcached 标签版本不可用。");
    }

    public async Task RemoveAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckRemove(await client.ExecuteRemoveAsync(key));
    }

    public void Remove(string key) => CheckRemove(client.ExecuteRemove(key));

    private static void CheckRemove(IRemoveOperationResult result)
    {
        if (!result.Success && result.InnerResult?.StatusCode != Missing)
            throw new IOException("Memcached 未确认删除。", result.Exception);
    }

    public void Refresh(string key, byte[] value, TimeSpan lifetime, ulong cas, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // CAS 失败且为替换或删除，说明并发写入已生效，不能复活上一个值。
        var result = client.ExecuteCas(StoreMode.Replace, key, value, Seconds(lifetime), cas);
        if (!result.Success && result.StatusCode is not (Missing or Exists))
            throw new IOException("Memcached 未确认滑动过期刷新。", result.Exception);
    }

    private static TimeSpan Seconds(TimeSpan lifetime) => lifetime == TimeSpan.Zero ? TimeSpan.Zero :
        TimeSpan.FromSeconds(Math.Min(Math.Ceiling(lifetime.TotalSeconds), int.MaxValue));

    public void Dispose() => client.Dispose();
}
