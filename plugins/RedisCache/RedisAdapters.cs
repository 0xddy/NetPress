using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;

namespace NetPress.Plugins.RedisCache;

/// <summary>为每次操作保留当前配置版本与统一异常/熔断处理，沿用微软对象适配器的绝对和滑动过期语义。</summary>
internal sealed class RedisObjects(RedisBackend backend) : IDistributedCache
{
    public byte[]? Get(string key) =>
        backend.ExecuteObjectRead("object.get", stores => stores.Objects.Get(key));

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) =>
        backend.ExecuteReadAsync("object.get", returnNullWhenUnconfigured: true,
            stores => new ValueTask<byte[]?>(stores.Objects.GetAsync(key, token)), token).AsTask();

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) =>
        backend.ExecuteObjectWrite("object.set", isMutation: true, stores => stores.Objects.Set(key, value, options));

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
        backend.ExecuteWriteAsync("object.set", isMutation: true,
            stores => new ValueTask(stores.Objects.SetAsync(key, value, options, token)), token).AsTask();

    public void Refresh(string key) =>
        backend.ExecuteObjectWrite("object.refresh", isMutation: false, stores => stores.Objects.Refresh(key));

    public Task RefreshAsync(string key, CancellationToken token = default) =>
        backend.ExecuteWriteAsync("object.refresh", isMutation: false,
            stores => new ValueTask(stores.Objects.RefreshAsync(key, token)), token).AsTask();

    public void Remove(string key) =>
        backend.ExecuteObjectWrite("object.remove", isMutation: true, stores => stores.Objects.Remove(key));

    public Task RemoveAsync(string key, CancellationToken token = default) =>
        backend.ExecuteWriteAsync("object.remove", isMutation: true,
            stores => new ValueTask(stores.Objects.RemoveAsync(key, token)), token).AsTask();
}

/// <summary>输出缓存通过统一异常包装、熔断快退与失效隔离通知页面、资源和公开读取管线安全降级或严格失败。</summary>
internal sealed class RedisPages(RedisBackend backend) : IOutputCacheStore
{
    public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) =>
        backend.ExecuteReadAsync("page.get", returnNullWhenUnconfigured: false,
            stores => stores.Pages.GetAsync(key, cancellationToken), cancellationToken);

    public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken) =>
        backend.ExecuteWriteAsync("page.set", isMutation: true,
            stores => stores.Pages.SetAsync(key, value, tags, validFor, cancellationToken), cancellationToken);

    public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) =>
        backend.ExecuteWriteAsync("page.evict-tag", isMutation: true,
            stores => stores.Pages.EvictByTagAsync(tag, cancellationToken), cancellationToken);
}
