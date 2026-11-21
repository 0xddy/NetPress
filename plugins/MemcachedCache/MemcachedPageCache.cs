using System.Buffers.Binary;
using Microsoft.AspNetCore.OutputCaching;

namespace NetPress.Plugins.MemcachedCache;

/// <summary>标签按站点拥有独立的随机版本。版本被清理或驱逐时，关联正文立即失去命中资格。</summary>
internal sealed class MemcachedPageCache(MemcachedBackend backend, TimeProvider clock) : IOutputCacheStore
{
    private const int HeaderBytes = sizeof(long) + sizeof(int);
    private const int TagBytes = 32;
    private const int VersionBytes = 16;
    private const int TagRecordBytes = TagBytes + VersionBytes;
    private const int MaximumTags = 1024;

    public async ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var storage = backend.Acquire();
        if (storage.SitePrefix is not { } scope)
            return null;
        var page = await storage.ReadAsync(scope + ":p:" + MemcachedStorage.Hash(key), cancellationToken);
        if (!page.Success || page.Value is not { Length: >= HeaderBytes } entry ||
            BinaryPrimitives.ReadInt64LittleEndian(entry) <= clock.GetUtcNow().UtcTicks)
        {
            return null;
        }
        var count = BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(sizeof(long)));
        if (count is < 0 or > MaximumTags || entry.Length < HeaderBytes + count * TagRecordBytes)
            return null;
        if (count > 0)
        {
            var keys = new string[count];
            for (var index = 0; index < count; index++)
                keys[index] = scope + ":t:" + Convert.ToHexString(entry.AsSpan(HeaderBytes + index * TagRecordBytes, TagBytes));
            var current = await storage.ReadManyAsync(keys, cancellationToken);
            for (var index = 0; index < count; index++)
            {
                var offset = HeaderBytes + index * TagRecordBytes + TagBytes;
                if (!current.TryGetValue(keys[index], out var version) || !entry.AsSpan(offset, VersionBytes).SequenceEqual(version))
                    return null;
            }
        }
        return entry[(HeaderBytes + count * TagRecordBytes)..];
    }

    public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var storage = backend.Acquire();
        if (storage.SitePrefix is not { } scope || validFor <= TimeSpan.Zero || tags?.Length > MaximumTags)
            return;
        var hashes = (tags ?? []).Distinct(StringComparer.Ordinal).Select(MemcachedStorage.Hash).ToArray();
        var offset = HeaderBytes + hashes.Length * TagRecordBytes;
        var entry = new byte[checked(offset + value.Length)];
        var now = clock.GetUtcNow().UtcTicks;
        BinaryPrimitives.WriteInt64LittleEndian(entry, now + Math.Min(validFor.Ticks, DateTime.MaxValue.Ticks - now));
        BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(sizeof(long)), hashes.Length);
        value.CopyTo(entry, offset);
        if (hashes.Length > 0)
        {
            var keys = hashes.Select(hash => scope + ":t:" + hash).ToArray();
            var current = await storage.ReadManyAsync(keys, cancellationToken);
            for (var index = 0; index < hashes.Length; index++)
            {
                // 短期页面也保留标签，使随后较长寿命的页面可以复用同一个版本。
                if (!current.TryGetValue(keys[index], out var version) || version.Length != VersionBytes)
                    version = await storage.GetOrAddTagAsync(keys[index], validFor < TimeSpan.FromDays(30) ? TimeSpan.FromDays(30) : validFor, cancellationToken);
                var tagOffset = HeaderBytes + index * TagRecordBytes;
                Convert.FromHexString(hashes[index]).CopyTo(entry, tagOffset);
                version.CopyTo(entry, tagOffset + TagBytes);
            }
        }
        await storage.StoreAsync(scope + ":p:" + MemcachedStorage.Hash(key), entry, validFor, cancellationToken);
    }

    public async ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var storage = backend.Acquire();
        if (storage.SitePrefix is { } scope)
            await storage.RemoveAsync(scope + ":t:" + MemcachedStorage.Hash(tag), cancellationToken);
    }
}
