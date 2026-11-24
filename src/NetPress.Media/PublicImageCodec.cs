using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.FileProviders;
using NetVips;

namespace NetPress.Media;

/// <summary>将单帧 JPEG 和 PNG 编为公开交付的 WebP 或 AVIF，并保留透明度和显示方向。</summary>
internal sealed class PublicImageCodec : IDisposable
{
    /// <summary>写入派生图片的缓存键；升级编码器或变更输出参数时同步更新。</summary>
    internal const string Revision = "libvips-8.18.7-v1";

    private const int MaximumSourceHashCacheEntries = 2048;
    private const long MaximumPixels = 24_000_000;
    private readonly SemaphoreSlim _slots = new(2, 2);
    private readonly ConcurrentDictionary<(string Path, long Length, long ModifiedTicks), string> _sourceHashes = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]?>>> _inflight = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _shutdown = new();
    private int _disposed;

    internal bool TryGetSourceHash(IFileInfo file, [NotNullWhen(true)] out string? hash)
    {
        if (file.PhysicalPath is not { Length: > 0 } path)
        {
            hash = null;
            return false;
        }
        return _sourceHashes.TryGetValue((path, file.Length, file.LastModified.UtcTicks), out hash);
    }

    internal void RememberSourceHash(IFileInfo file, string hash)
    {
        if (file.PhysicalPath is not { Length: > 0 } path)
            return;
        if (_sourceHashes.Count >= MaximumSourceHashCacheEntries)
            _sourceHashes.Clear();
        _sourceHashes[(path, file.Length, file.LastModified.UtcTicks)] = hash;
    }

    internal Task<byte[]?> GetOrEncodeAsync(string key, Func<CancellationToken, Task<byte[]?>> factory, CancellationToken callerToken)
    {
        callerToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposed) != 0)
            return Task.FromResult<byte[]?>(null);

        if (!_inflight.TryGetValue(key, out var entry))
        {
            Lazy<Task<byte[]?>>? created = null;
            created = new Lazy<Task<byte[]?>>(
                () => RunSingleFlightAsync(key, created!, factory),
                LazyThreadSafetyMode.ExecutionAndPublication);
            entry = _inflight.GetOrAdd(key, created);
        }

        return entry.Value.WaitAsync(callerToken);
    }

    private async Task<byte[]?> RunSingleFlightAsync(string key, Lazy<Task<byte[]?>> owner, Func<CancellationToken, Task<byte[]?>> factory)
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                return null;
            CancellationTokenSource budget;
            try
            {
                budget = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
            using (budget)
            {
                budget.CancelAfter(TimeSpan.FromSeconds(60));
                return await factory(budget.Token);
            }
        }
        finally
        {
            _inflight.TryRemove(KeyValuePair.Create(key, owner));
        }
    }

    /// <summary>返回编码后的图片。无法处理的原件交回媒体文件管线。</summary>
    internal async Task<byte[]?> EncodeAsync(byte[] source, string sourceType, string targetType, int quality, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.Length == 0 || sourceType is not ("image/jpeg" or "image/png") || targetType is not ("image/webp" or "image/avif") ||
            quality is < 1 or > 100 || (sourceType == "image/png" && !IsStaticPng(source)))
        {
            return null;
        }
        await _slots.WaitAsync(token);
        try
        {
            var bytes = await Task.Run(() => Encode(source, sourceType, targetType, quality, token), token);
            token.ThrowIfCancellationRequested();
            return bytes;
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _shutdown.Cancel();
        _shutdown.Dispose();
        _slots.Dispose();
    }

    private static byte[]? Encode(byte[] source, string sourceType, string targetType, int quality, CancellationToken token)
    {
        try
        {
            if (!NetVips.ModuleInitializer.VipsInitialized)
                return null;
            // 指定解码器，并在惰性解码实际分配像素前检查尺寸。
            using var image = sourceType == "image/jpeg"
                ? Image.JpegloadBuffer(source, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error)
                : Image.PngloadBuffer(source, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error);
            if ((long)image.Width * image.Height > MaximumPixels)
                return null;
            using var oriented = image.Autorot();
            using var cancellation = token.Register(static state => ((Image)state!).SetKill(true), oriented);
            token.ThrowIfCancellationRequested();
            return targetType == "image/webp"
                ? oriented.WebpsaveBuffer(q: quality, keep: Enums.ForeignKeep.Icc)
                : oriented.HeifsaveBuffer(q: quality, compression: Enums.ForeignHeifCompression.Av1, effort: 4, keep: Enums.ForeignKeep.Icc);
        }
        catch (Exception ex) when (ex is VipsException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException)
        {
            return null;
        }
    }

    private static bool IsStaticPng(ReadOnlySpan<byte> source)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!source.StartsWith(signature))
            return false;
        var chunks = source[signature.Length..];
        // APNG 的动画控制块先于第一个 IDAT；PNG 解码器可能只公开第一帧。
        while (chunks.Length >= 12)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(chunks);
            if (size > chunks.Length - 12 || chunks.Slice(4, 4).SequenceEqual("acTL"u8))
                return false;
            if (chunks.Slice(4, 4).SequenceEqual("IDAT"u8))
                return true;
            chunks = chunks[((int)size + 12)..];
        }
        return false;
    }
}
