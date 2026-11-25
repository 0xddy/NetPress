using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Logging;

namespace NetPress.Theming;

/// <summary>按键写入磁盘的输出缓存。临时文件和目标在同一目录，同机进程可共用一个目录。</summary>
internal sealed partial class DiskPageOutputCacheStore(string directory, TimeProvider time, ILogger<DiskPageOutputCacheStore> logger) : IOutputCacheStore
{
    private const int MaximumFileBytes = 4 * 1024 * 1024;
    private const int MaximumTags = 1024;
    private const long MaximumDirectoryBytes = 256L * 1024 * 1024;
    private static readonly EnumerationOptions EntryEnumeration = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _tagIndex = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _knownFiles = new(StringComparer.Ordinal);
    private long _nextSweepAt;

    public async ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            await using var file = OpenRead(Location(key));
            if (file.Length > MaximumFileBytes)
                return null;
            using var header = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
            var expires = header.ReadInt64();
            if (expires <= time.GetUtcNow().UtcTicks)
                return null;
            var count = ReadTagCount(header);
            for (var i = 0; i < count; i++)
                _ = header.ReadString();
            var body = new byte[checked((int)(file.Length - file.Position))];
            await file.ReadExactlyAsync(body, cancellationToken);
            return body;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or EndOfStreamException or FormatException or InvalidDataException)
        {
            return null;
        }
    }

    public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
    {
        tags ??= [];
        if (validFor <= TimeSpan.Zero || tags.Length > MaximumTags || value.Length >= MaximumFileBytes)
            return;
        var now = time.GetUtcNow();
        SweepIfDue(now, cancellationToken);
        using var metadata = new MemoryStream();
        using (var header = new BinaryWriter(metadata, Encoding.UTF8, leaveOpen: true))
        {
            header.Write((now + validFor).UtcTicks);
            header.Write(tags.Length);
            foreach (var tag in tags)
                header.Write(tag);
        }
        if (metadata.Length + value.Length > MaximumFileBytes)
            return;

        var path = Location(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await file.WriteAsync(metadata.GetBuffer().AsMemory(0, (int)metadata.Length), cancellationToken);
                await file.WriteAsync(value, cancellationToken);
            }
            File.Move(pending, path, overwrite: true);
            IndexPath(path, tags);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
    {
        if (_tagIndex.TryRemove(tag, out var indexed))
        {
            foreach (var path in indexed.Keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(path))
                    File.Delete(path);
                _knownFiles.TryRemove(path, out _);
            }
        }

        // 只检查尚未在本进程登记的外部/冷启条目，单机写入后驱逐为 O(1)。
        foreach (var path in Files("*.entry"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_knownFiles.ContainsKey(path))
                continue;
            var (_, _, matches, entryTags) = ReadMetadataWithTags(path, tag);
            if (matches)
            {
                File.Delete(path);
            }
            else if (entryTags is { Length: > 0 })
            {
                IndexPath(path, entryTags);
            }
        }
        return ValueTask.CompletedTask;
    }

    private void IndexPath(string path, string[] tags)
    {
        _knownFiles[path] = 0;
        foreach (var tag in tags)
        {
            var paths = _tagIndex.GetOrAdd(tag, static _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal));
            paths[path] = 0;
        }
    }

    private static (long Expiry, long Length, bool Matches, string[]? Tags) ReadMetadataWithTags(string path, string targetTag)
    {
        try
        {
            using var file = OpenRead(path);
            using var header = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
            var expiry = header.ReadInt64();
            if (file.Length > MaximumFileBytes)
                return (expiry, file.Length, false, null);
            var count = ReadTagCount(header);
            var tags = new string[count];
            var matched = false;
            for (var i = 0; i < count; i++)
            {
                var current = header.ReadString();
                tags[i] = current;
                if (string.Equals(current, targetTag, StringComparison.Ordinal))
                    matched = true;
            }
            return (expiry, file.Length, matched, tags);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or EndOfStreamException or FormatException or InvalidDataException)
        {
            return default;
        }
    }

    private void SweepIfDue(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var next = Volatile.Read(ref _nextSweepAt);
        if (next > now.UtcTicks || Interlocked.CompareExchange(ref _nextSweepAt, now.AddMinutes(1).UtcTicks, next) != next)
            return;
        try
        {
            var keep = new List<(string Path, long Expiry, long Length)>();
            foreach (var path in Files("*.entry"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (expiry, length, _) = ReadMetadata(path);
                if (expiry <= now.UtcTicks || length > MaximumFileBytes)
                    File.Delete(path);
                else
                    keep.Add((path, expiry, length));
            }
            var size = keep.Sum(static file => file.Length);
            foreach (var file in keep.OrderBy(static file => file.Expiry))
            {
                if (size <= MaximumDirectoryBytes)
                    break;
                cancellationToken.ThrowIfCancellationRequested();
                File.Delete(file.Path);
                size -= file.Length;
            }
            foreach (var path in Files("*.tmp"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.GetLastWriteTimeUtc(path) < now.UtcDateTime.AddHours(-1))
                    File.Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SweepFailed(logger, error);
        }
    }

    private IEnumerable<string> Files(string pattern) => Directory.Exists(directory)
        ? Directory.EnumerateFiles(directory, pattern, EntryEnumeration) : [];

    private static (long Expiry, long Length, bool Matches) ReadMetadata(string path, string? tag = null)
    {
        try
        {
            using var file = OpenRead(path);
            using var header = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
            var expiry = header.ReadInt64();
            if (tag is null || file.Length > MaximumFileBytes)
                return (expiry, file.Length, false);
            var count = ReadTagCount(header);
            for (var i = 0; i < count; i++)
            {
                if (string.Equals(header.ReadString(), tag, StringComparison.Ordinal))
                    return (expiry, file.Length, true);
            }
            return (expiry, file.Length, false);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or EndOfStreamException or FormatException or InvalidDataException)
        {
            return default;
        }
    }

    private static int ReadTagCount(BinaryReader header)
    {
        var count = header.ReadInt32();
        return count is >= 0 and <= MaximumTags ? count : throw new InvalidDataException("磁盘输出缓存的标签数无效。");
    }

    private string Location(string key)
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(directory, digest[..2], digest + ".entry");
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);

    [LoggerMessage(Level = LogLevel.Warning, Message = "磁盘输出缓存的过期文件清理失败。")]
    private static partial void SweepFailed(ILogger logger, Exception error);
}
