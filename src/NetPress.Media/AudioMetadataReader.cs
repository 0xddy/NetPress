using System.Buffers.Binary;
using System.Globalization;
using ATL;

namespace NetPress.Media;

/// <summary>从上传的内存副本读取音频资料，不接收路径、不写回标签，也不改解析库的全局设置。</summary>
internal static class AudioMetadataReader
{
    internal sealed record Metadata(string? Title, string? Artist, string? Album, double? DurationSeconds, byte[]? Cover,
        int? Year, string? TrackNumber, string? Genre);

    internal static Metadata? Read(byte[] bytes, int length, string mimeType, TimeProvider time, CancellationToken cancellationToken, bool includeArtwork = true)
    {
        if (!mimeType.StartsWith("audio/", StringComparison.Ordinal))
            return null;
        cancellationToken.ThrowIfCancellationRequested();
        // ID3 帧长度不可信：BinaryReader 会在实际读取前按声明值分配缓冲区。
        if (!ValidId3(bytes.AsSpan(0, length)) || !AudioContainerGuard.IsSafe(bytes.AsSpan(0, length), mimeType))
            return null;
        using var source = new ReadBudgetStream(bytes, length, time, cancellationToken);
        try
        {
            var track = new Track(source, mimeType);
            var title = Text(track.Title);
            var artist = Text(track.Artist);
            var album = Text(track.Album);
            var year = track.Year is > 0 and <= 9999 ? track.Year : null;
            var number = Text(track.TrackNumberStr);
            if (number is not null && track.TrackTotal is > 0)
                number += "/" + track.TrackTotal.Value.ToString(CultureInfo.InvariantCulture);
            var genre = Text(track.Genre);
            var seconds = track.DurationMs / 1000d;
            var duration = double.IsFinite(seconds) && seconds > 0 ? seconds : (double?)null;
            // 图片按需解析；解析失败时保留已读出的文本和时长。
            byte[]? cover = null;
            try
            {
                cover = includeArtwork ? track.EmbeddedPictures.FirstOrDefault()?.PictureData : null;
                if (cover is { Length: > 4 * 1024 * 1024 })
                    cover = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // 损坏的可选封面不使原音频上传失败。
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new Metadata(title, artist, album, duration, cover, year, number, genre);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static string? Text(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        // 媒体资料始终为纯文本；丢弃嵌入的空字符和控制字符，保留正常的多语言标签。
        var text = new string(value.Where(static c => !char.IsControl(c)).Take(4096).ToArray()).Trim();
        return text.Length > 0 ? text : null;
    }

    internal static bool ValidId3(ReadOnlySpan<byte> bytes)
    {
        if (!bytes.StartsWith("ID3"u8))
            return true;
        if (bytes.Length < 10 || bytes[3] is < 2 or > 4 || (bytes[6] | bytes[7] | bytes[8] | bytes[9]) >= 128)
            return false;
        var version = bytes[3];
        // v2.2 的整个标签压缩没有可安全预先界定的展开长度。
        if (version == 2 && (bytes[5] & 0x40) != 0)
            return false;
        var size = SynchSafe(bytes[6..10]);
        if (size > bytes.Length - 10 || size > 4 * 1024 * 1024)
            return false;
        var tag = bytes.Slice(10, size);
        if (version >= 3 && (bytes[5] & 0x40) != 0)
        {
            if (tag.Length < 4)
                return false;
            var extended = version == 4 ? SynchSafe(tag[..4]) : BinaryPrimitives.ReadInt32BigEndian(tag[..4]) + 4L;
            if (extended < 4 || extended > tag.Length)
                return false;
            tag = tag[(int)extended..];
        }
        var header = version == 2 ? 6 : 10;
        var frames = 0;
        while (tag.Length >= header && tag[0] != 0)
        {
            if (++frames > 4096)
                return false;
            // 章节中的嵌套帧有独立长度域；本媒体资料读取不需要章节，保留原件但跳过解析。
            if (version >= 3 && (tag[..4].SequenceEqual("CHAP"u8) || tag[..4].SequenceEqual("CTOC"u8)))
                return false;
            var length = version switch
            {
                2 => (tag[3] << 16) | (tag[4] << 8) | tag[5],
                3 => BinaryPrimitives.ReadInt32BigEndian(tag[4..8]),
                _ => SynchSafe(tag[4..8]),
            };
            if (length < 0 || length > tag.Length - header)
                return false;
            // 不让带压缩或加密的帧进入普通文本/图片读取分支。
            if ((version == 3 && (tag[9] & 0xC0) != 0) || (version == 4 && (tag[9] & 0x0C) != 0))
                return false;
            tag = tag[(header + length)..];
        }
        return true;
    }

    private static int SynchSafe(ReadOnlySpan<byte> value) => (value[0] << 21) | (value[1] << 14) | (value[2] << 7) | value[3];

    /// <summary>每次读写位置都检查取消、处理时限和累计读取预算，拒绝无界循环与超出文件的位置。</summary>
    private sealed class ReadBudgetStream(byte[] bytes, int length, TimeProvider time, CancellationToken cancellationToken)
        : MemoryStream(bytes, 0, length, writable: false, publiclyVisible: false)
    {
        private readonly long _start = time.GetTimestamp();
        private long _remaining = Math.Max(1024 * 1024L, length * 32L);
        private int _operations = 250_000;

        private void Check(int count = 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (--_operations < 0 || (_remaining -= count) < 0 || time.GetElapsedTime(_start) > TimeSpan.FromSeconds(3))
                throw new IOException("音频资料读取超出预算。");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Check(Math.Min(count, (int)(Length - base.Position)));
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            Check(Math.Min(buffer.Length, (int)(Length - base.Position)));
            return base.Read(buffer);
        }

        public override int ReadByte()
        {
            Check(1);
            return base.ReadByte();
        }

        public override long Position
        {
            get => base.Position;
            set
            {
                Check();
                if (value < 0 || value > Length)
                    throw new IOException("音频读取位置超出文件。");
                base.Position = value;
            }
        }

        public override long Seek(long offset, SeekOrigin loc)
        {
            Position = loc switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => checked(base.Position + offset),
                SeekOrigin.End => checked(Length + offset),
                _ => throw new ArgumentOutOfRangeException(nameof(loc)),
            };
            return base.Position;
        }
    }
}
