using System.Buffers.Binary;
using Enyim.Caching.Memcached.Results;
using Microsoft.Extensions.Caching.Distributed;

namespace NetPress.Plugins.MemcachedCache;

/// <summary>以有界物理键存储框架字节值；同时设置绝对及滑动期限时始终使用较早者。</summary>
internal sealed class MemcachedObjectCache(MemcachedBackend backend, TimeProvider clock) : IDistributedCache
{
    private const int HeaderLength = 24;

    public byte[]? Get(string key)
    {
        using var storage = backend.TryAcquire();
        if (storage is null)
            return null;
        var physical = Key(storage, key);
        return Unpack(storage, physical, storage.Read(physical), includeValue: true, CancellationToken.None);
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        // HybridCache 在 Shell 准备就绪前预读失效记录；此时没有连接是一次未命中。
        using var storage = backend.TryAcquire();
        if (storage is null)
            return null;
        var physical = Key(storage, key);
        return await UnpackAsync(storage, physical, await storage.ReadAsync(physical, token), includeValue: true, token);
    }

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
    {
        using var storage = backend.Acquire();
        var physical = Key(storage, key);
        var (entry, lifetime) = Pack(value, options);
        if (entry is null)
            storage.Remove(physical);
        else
            storage.Store(physical, entry, lifetime);
    }

    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        using var storage = backend.Acquire();
        var physical = Key(storage, key);
        var (entry, lifetime) = Pack(value, options);
        if (entry is null)
            await storage.RemoveAsync(physical, token);
        else
            await storage.StoreAsync(physical, entry, lifetime, token);
    }

    private (byte[]? Entry, TimeSpan Lifetime) Pack(byte[] value, DistributedCacheEntryOptions options)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        var now = clock.GetUtcNow().UtcTicks;
        if (options.AbsoluteExpiration is { } deadline && deadline.UtcTicks <= now)
            return default;
        var absolute = options.AbsoluteExpiration?.UtcTicks ?? 0;
        if (options.AbsoluteExpirationRelativeToNow is { } relative)
            absolute = Earlier(absolute, Add(now, relative.Ticks));
        var sliding = options.SlidingExpiration?.Ticks ?? 0;
        var expires = sliding == 0 ? absolute : Earlier(absolute, Add(now, sliding));
        var entry = new byte[checked(HeaderLength + value.Length)];
        BinaryPrimitives.WriteInt64LittleEndian(entry, absolute);
        BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(8), sliding);
        BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(16), expires);
        value.CopyTo(entry, HeaderLength);
        return (entry, expires == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(expires - now));
    }

    public void Refresh(string key)
    {
        using var storage = backend.Acquire();
        var physical = Key(storage, key);
        Unpack(storage, physical, storage.Read(physical), includeValue: false, forceRefresh: true, CancellationToken.None);
    }

    public async Task RefreshAsync(string key, CancellationToken token = default)
    {
        using var storage = backend.Acquire();
        var physical = Key(storage, key);
        await UnpackAsync(storage, physical, await storage.ReadAsync(physical, token), includeValue: false, forceRefresh: true, token);
    }

    public void Remove(string key)
    {
        using var storage = backend.Acquire();
        storage.Remove(Key(storage, key));
    }

    public async Task RemoveAsync(string key, CancellationToken token = default)
    {
        using var storage = backend.Acquire();
        await storage.RemoveAsync(Key(storage, key), token);
    }

    private byte[]? Unpack(MemcachedStorage storage, string physical, IGetOperationResult<byte[]> result, bool includeValue, CancellationToken token) =>
        Unpack(storage, physical, result, includeValue, forceRefresh: false, token);

    private byte[]? Unpack(MemcachedStorage storage, string physical, IGetOperationResult<byte[]> result, bool includeValue, bool forceRefresh, CancellationToken token)
    {
        if (TryPrepareRefresh(result, forceRefresh, out var entry, out _, out var lifetime) && entry is not null)
            storage.Refresh(physical, entry, lifetime, result.Cas, token);
        return includeValue && entry is not null ? entry[HeaderLength..] : null;
    }

    private ValueTask<byte[]?> UnpackAsync(MemcachedStorage storage, string physical, IGetOperationResult<byte[]> result, bool includeValue, CancellationToken token) =>
        UnpackAsync(storage, physical, result, includeValue, forceRefresh: false, token);

    private async ValueTask<byte[]?> UnpackAsync(MemcachedStorage storage, string physical, IGetOperationResult<byte[]> result, bool includeValue, bool forceRefresh, CancellationToken token)
    {
        if (TryPrepareRefresh(result, forceRefresh, out var entry, out _, out var lifetime) && entry is not null)
            await storage.RefreshAsync(physical, entry, lifetime, result.Cas, token);
        return includeValue && entry is not null ? entry[HeaderLength..] : null;
    }

    private bool TryPrepareRefresh(IGetOperationResult<byte[]> result, bool forceRefresh, out byte[]? entry, out long next, out TimeSpan lifetime)
    {
        entry = null;
        next = 0;
        lifetime = TimeSpan.Zero;
        if (!result.Success || result.Value is not { Length: >= HeaderLength } buffer)
            return false;
        var now = clock.GetUtcNow().UtcTicks;
        var expires = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(16));
        if (expires != 0 && expires <= now)
            return false;
        entry = buffer;
        var sliding = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(8));
        if (sliding <= 0)
            return false;
        var absolute = BinaryPrimitives.ReadInt64LittleEndian(buffer);
        next = Earlier(absolute, Add(now, sliding));
        if (next <= expires)
            return false;
        // 普通读取避免每次触发 CAS 写风暴；显式 Refresh / RefreshAsync 跳过节流直接顺延滑动窗口。
        var threshold = sliding >= TimeSpan.FromSeconds(4).Ticks ? sliding / 4 : TimeSpan.FromSeconds(1).Ticks;
        if (!forceRefresh && next - expires < threshold && expires - now > threshold)
            return false;
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16), next);
        lifetime = TimeSpan.FromTicks(next - now);
        return true;
    }

    private static string Key(MemcachedStorage storage, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var scope = storage.SitePrefix ?? throw new IOException("未安装站点不能使用共享对象缓存。");
        return scope + ":o:" + MemcachedStorage.Hash(key);
    }

    private static long Add(long ticks, long duration) => ticks + Math.Min(duration, DateTime.MaxValue.Ticks - ticks);

    private static long Earlier(long absolute, long other) => absolute == 0 ? other : Math.Min(absolute, other);
}
