using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;

namespace NetPress.Plugins.RedisCache;

/// <summary>为每次操作保留当前配置版本，沿用微软对象适配器的绝对和滑动过期语义。</summary>
internal sealed class RedisObjects(RedisBackend backend) : IDistributedCache
{
    public byte[]? Get(string key)
    {
        // HybridCache 在 Shell 准备就绪前预读失效记录；此时没有连接是一次未命中。
        using var stores = backend.TryAcquire();
        if (stores is null)
            return null;
        return stores.Objects.Get(key);
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stores = backend.TryAcquire();
        if (stores is null)
            return null;
        return await stores.Objects.GetAsync(key, token);
    }

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
    {
        using var stores = backend.Acquire();
        stores.Objects.Set(key, value, options);
    }

    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        using var stores = backend.Acquire();
        await stores.Objects.SetAsync(key, value, options, token);
    }

    public void Refresh(string key)
    {
        using var stores = backend.Acquire();
        stores.Objects.Refresh(key);
    }

    public async Task RefreshAsync(string key, CancellationToken token = default)
    {
        using var stores = backend.Acquire();
        await stores.Objects.RefreshAsync(key, token);
    }

    public void Remove(string key)
    {
        using var stores = backend.Acquire();
        stores.Objects.Remove(key);
    }

    public async Task RemoveAsync(string key, CancellationToken token = default)
    {
        using var stores = backend.Acquire();
        await stores.Objects.RemoveAsync(key, token);
    }
}

/// <summary>输出缓存通过 I/O 错误通知页面、资源和公开读取管线回源。</summary>
internal sealed class RedisPages(RedisBackend backend) : IOutputCacheStore
{
    public async ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
    {
        using var stores = backend.Acquire();
        try
        {
            return await stores.Pages.GetAsync(key, cancellationToken);
        }
        catch (Exception error) when (RedisBackend.IsConnectionError(error))
        {
            throw new IOException("Redis 输出缓存读取失败。", error);
        }
    }

    public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
    {
        using var stores = backend.Acquire();
        try
        {
            await stores.Pages.SetAsync(key, value, tags, validFor, cancellationToken);
        }
        catch (Exception error) when (RedisBackend.IsConnectionError(error))
        {
            throw new IOException("Redis 输出缓存写入失败。", error);
        }
    }

    public async ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
    {
        using var stores = backend.Acquire();
        try
        {
            await stores.Pages.EvictByTagAsync(tag, cancellationToken);
        }
        catch (Exception error) when (RedisBackend.IsConnectionError(error))
        {
            throw new IOException("Redis 输出缓存清理失败。", error);
        }
    }
}
