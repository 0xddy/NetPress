using System.Buffers.Binary;
using Enyim.Caching.Memcached.Results;
using Microsoft.Extensions.Caching.Distributed;

namespace NetPress.Caching;

/// <summary>以有界物理键存储框架字节值；同时设置绝对及滑动期限时始终使用较早者。</summary>
internal sealed class MemcachedObjectCache(MemcachedStorage storage, TimeProvider clock) : IDistributedCache
{
    private const int HeaderLength = 24;

    public byte[]? Get(string key)
    {
        var physical = Key(key);
        return Unpack(physical, storage.Read(physical), includeValue: true, CancellationToken.None);
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        var physical = Key(key);
        return Unpack(physical, await storage.ReadAsync(physical, token), includeValue: true, token);
    }

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
    {
        var physical = Key(key);
        var (entry, lifetime) = Pack(value, options);
        if (entry is null)
            storage.Remove(physical);
        else
            storage.Store(physical, entry, lifetime);
    }

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        var physical = Key(key);
        var (entry, lifetime) = Pack(value, options);
        return entry is null ? storage.RemoveAsync(physical, token) : storage.StoreAsync(physical, entry, lifetime, token);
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
        var physical = Key(key);
        Unpack(physical, storage.Read(physical), includeValue: false, CancellationToken.None);
    }

    public async Task RefreshAsync(string key, CancellationToken token = default)
    {
        var physical = Key(key);
        Unpack(physical, await storage.ReadAsync(physical, token), includeValue: false, token);
    }

    public void Remove(string key) => storage.Remove(Key(key));

    public Task RemoveAsync(string key, CancellationToken token = default) => storage.RemoveAsync(Key(key), token);

    private byte[]? Unpack(string physical, IGetOperationResult<byte[]> result, bool includeValue, CancellationToken token)
    {
        if (!result.Success || result.Value is not { Length: >= HeaderLength } entry)
            return null;
        var now = clock.GetUtcNow().UtcTicks;
        var expires = BinaryPrimitives.ReadInt64LittleEndian(entry.AsSpan(16));
        if (expires != 0 && expires <= now)
            return null;
        var sliding = BinaryPrimitives.ReadInt64LittleEndian(entry.AsSpan(8));
        if (sliding > 0)
        {
            var absolute = BinaryPrimitives.ReadInt64LittleEndian(entry);
            var next = Earlier(absolute, Add(now, sliding));
            if (next > expires)
            {
                BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(16), next);
                storage.Refresh(physical, entry, TimeSpan.FromTicks(next - now), result.Cas, token);
            }
        }
        return includeValue ? entry[HeaderLength..] : null;
    }

    private string Key(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var scope = storage.SitePrefix ?? throw new IOException("未安装站点不能使用共享对象缓存。");
        return scope + ":o:" + GroupedObjectCache.Hash(key);
    }

    private static long Add(long ticks, long duration) => ticks + Math.Min(duration, DateTime.MaxValue.Ticks - ticks);

    private static long Earlier(long absolute, long other) => absolute == 0 ? other : Math.Min(absolute, other);
}
