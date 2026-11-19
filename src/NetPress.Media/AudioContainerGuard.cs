using System.Buffers.Binary;
using System.Text;

namespace NetPress.Media;

/// <summary>解析库读取前检查容器长度，避免元数据声明值在首次读流之前触发过量分配。</summary>
internal static class AudioContainerGuard
{
    private const int MetadataLimit = 4 * 1024 * 1024;

    /// <summary>完整 MP4 中只含音轨才判作音频；不能只根据扩展名或 M4A 品牌把视频纳入音频选择器。</summary>
    internal static bool? IsAudioMp4(ReadOnlySpan<byte> bytes)
    {
        var tracks = 0;
        var atoms = 0;
        return TrackKinds(bytes, 0, ref atoms, ref tracks) && tracks != 0 ? tracks == 1 : null;
    }

    private static bool TrackKinds(ReadOnlySpan<byte> atoms, int depth, ref int count, ref int tracks)
    {
        if (depth > 4)
            return false;
        while (!atoms.IsEmpty)
        {
            if (atoms.Length < 8 || ++count > 10_000)
                return false;
            var header = 8;
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(atoms[..4]);
            if (size == 1)
            {
                if (atoms.Length < 16)
                    return false;
                size = BinaryPrimitives.ReadUInt64BigEndian(atoms[8..16]);
                header = 16;
            }
            else if (size == 0)
            {
                size = (ulong)atoms.Length;
            }
            if (size < (ulong)header || size > (ulong)atoms.Length)
                return false;
            var type = atoms[4..8];
            var data = atoms.Slice(header, (int)size - header);
            if (type.SequenceEqual("moov"u8) || type.SequenceEqual("trak"u8) || type.SequenceEqual("mdia"u8))
            {
                if (!TrackKinds(data, depth + 1, ref count, ref tracks))
                    return false;
            }
            else if (depth == 3 && type.SequenceEqual("hdlr"u8))
            {
                if (data.Length < 12)
                    return false;
                if (data[8..12].SequenceEqual("soun"u8))
                    tracks |= 1;
                else if (data[8..12].SequenceEqual("vide"u8))
                    tracks |= 2;
            }
            atoms = atoms[(int)size..];
        }
        return true;
    }

    internal static bool IsSafe(ReadOnlySpan<byte> bytes, string mimeType)
    {
        var atoms = 0;
        // APE 是另一套可选标签，尚未有独立长度校验；保留原件，但不交给自动标签探测器。
        if (bytes.Length >= 32 && bytes[^32..^24].SequenceEqual("APETAGEX"u8)
            || bytes.Length >= 160 && bytes[^160..^152].SequenceEqual("APETAGEX"u8))
        {
            return false;
        }
        return mimeType switch
        {
            "audio/mpeg" => true,
            "audio/wav" => Wave(bytes),
            "audio/flac" => Flac(bytes),
            "audio/ogg" => Ogg(bytes),
            "audio/mp4" => Mp4(bytes, bytes.Length, 0, ref atoms),
            "audio/aac" => true,
            _ => false,
        };
    }

    private static bool Wave(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes[8..12].SequenceEqual("WAVE"u8))
            return false;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..8]);
        if (length < 4 || length > bytes.Length - 8)
            return false;
        var chunks = bytes.Slice(12, (int)length - 4);
        var count = 0;
        return WaveChunks(chunks, 0, ref count);
    }

    private static bool WaveChunks(ReadOnlySpan<byte> chunks, int depth, ref int count)
    {
        if (depth > 8)
            return false;
        while (!chunks.IsEmpty)
        {
            if (chunks.Length < 8 || ++count > 4096)
                return false;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunks[4..8]);
            if (size > chunks.Length - 8)
                return false;
            var data = chunks.Slice(8, (int)size);
            if ((chunks[..4].SequenceEqual("ID3 "u8) || chunks[..4].SequenceEqual("id3 "u8)) && !AudioMetadataReader.ValidId3(data))
                return false;
            // 额外 RIFF 元数据均限制到标签预算；实际音频 data 块不受此限制。
            if (!chunks[..4].SequenceEqual("data"u8) && size > MetadataLimit)
                return false;
            if (chunks[..4].SequenceEqual("LIST"u8) && (data.Length < 4 || !WaveChunks(data[4..], depth + 1, ref count)))
                return false;
            var padded = (long)size + (size & 1);
            if (padded > chunks.Length - 8)
                return false;
            chunks = chunks[(8 + (int)padded)..];
        }
        return true;
    }

    private static bool Flac(ReadOnlySpan<byte> bytes)
    {
        if (!bytes.StartsWith("fLaC"u8))
            return false;
        var blocks = bytes[4..];
        var total = 0;
        for (var count = 0; count < 4096; count++)
        {
            if (blocks.Length < 4)
                return false;
            var type = blocks[0];
            var size = (blocks[1] << 16) | (blocks[2] << 8) | blocks[3];
            if (size > blocks.Length - 4 || (total += size) > MetadataLimit)
                return false;
            var data = blocks.Slice(4, size);
            if ((type & 0x7F) == 4 && !Vorbis(data) || (type & 0x7F) == 6 && !Picture(data))
                return false;
            blocks = blocks[(size + 4)..];
            if ((type & 0x80) != 0)
                return true;
        }
        return false;
    }

    private static bool Ogg(ReadOnlySpan<byte> bytes)
    {
        var packets = new Dictionary<uint, MemoryStream>();
        var pages = 0;
        try
        {
            while (!bytes.IsEmpty)
            {
                if (bytes.Length < 27 || !bytes[..4].SequenceEqual("OggS"u8) || bytes[4] != 0 || ++pages > 100_000)
                    return false;
                var serial = BinaryPrimitives.ReadUInt32LittleEndian(bytes[14..18]);
                if (!packets.TryGetValue(serial, out var packet))
                {
                    if (packets.Count >= 16)
                        return false;
                    packets[serial] = packet = new MemoryStream();
                }
                var segments = bytes[26];
                if (bytes.Length < 27 + segments)
                    return false;
                var position = 27 + segments;
                for (var i = 0; i < segments; i++)
                {
                    var size = bytes[27 + i];
                    if (size > bytes.Length - position || packet.Length + size > MetadataLimit)
                        return false;
                    packet.Write(bytes.Slice(position, size));
                    position += size;
                    if (size == 255)
                        continue;
                    var data = packet.GetBuffer().AsSpan(0, (int)packet.Length);
                    if (data.StartsWith("\x03vorbis"u8) && !Vorbis(data[7..]) || data.StartsWith("OpusTags"u8) && !Vorbis(data[8..]))
                        return false;
                    packet.SetLength(0);
                    packet.Position = 0;
                }
                bytes = bytes[position..];
            }
            return packets.Values.All(static p => p.Length == 0);
        }
        finally
        {
            foreach (var packet in packets.Values)
                packet.Dispose();
        }
    }

    private static bool Vorbis(ReadOnlySpan<byte> data)
    {
        if (!ReadLength(ref data, littleEndian: true, out var vendor) || vendor > data.Length)
            return false;
        data = data[vendor..];
        if (!ReadLength(ref data, littleEndian: true, out var count) || count > 4096)
            return false;
        for (var i = 0; i < count; i++)
        {
            if (!ReadLength(ref data, littleEndian: true, out var size) || size > data.Length)
                return false;
            var field = data[..size];
            data = data[size..];
            var split = field.IndexOf((byte)'=');
            if (split <= 0 || !Encoding.ASCII.GetString(field[..split]).Equals("METADATA_BLOCK_PICTURE", StringComparison.OrdinalIgnoreCase))
                continue;
            var encoded = Encoding.ASCII.GetString(field[(split + 1)..]);
            var decoded = new byte[encoded.Length / 4 * 3 + 3];
            if (!Convert.TryFromBase64String(encoded, decoded, out var written) || !Picture(decoded.AsSpan(0, written)))
                return false;
        }
        return true;
    }

    private static bool Picture(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return false;
        data = data[4..];
        for (var i = 0; i < 2; i++)
        {
            if (!ReadLength(ref data, littleEndian: false, out var size) || size > data.Length)
                return false;
            data = data[size..];
        }
        if (data.Length < 16)
            return false;
        data = data[16..];
        return ReadLength(ref data, littleEndian: false, out var imageSize) && imageSize <= data.Length;
    }

    private static bool ReadLength(ref ReadOnlySpan<byte> data, bool littleEndian, out int size)
    {
        size = 0;
        if (data.Length < 4)
            return false;
        size = littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(data[..4]) : BinaryPrimitives.ReadInt32BigEndian(data[..4]);
        data = data[4..];
        return size is >= 0 and <= MetadataLimit;
    }

    private static bool Mp4(ReadOnlySpan<byte> atoms, int fileLength, int depth, ref int count, bool itemList = false)
    {
        if (depth > 12)
            return false;
        while (!atoms.IsEmpty)
        {
            if (atoms.Length < 8 || ++count > 50_000)
                return false;
            var header = 8;
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(atoms[..4]);
            if (size == 1)
            {
                if (atoms.Length < 16)
                    return false;
                size = BinaryPrimitives.ReadUInt64BigEndian(atoms[8..16]);
                header = 16;
            }
            else if (size == 0)
            {
                size = (ulong)atoms.Length;
            }
            if (size < (ulong)header || size > (ulong)atoms.Length)
                return false;
            var type = Encoding.ASCII.GetString(atoms[4..8]);
            var data = atoms.Slice(header, (int)size - header);
            if (type is "cmov" or "chap")
                return false;
            if (itemList || type is "moov" or "trak" or "mdia" or "minf" or "stbl" or "udta" or "ilst" or "tref" or "----")
            {
                if (!Mp4(data, fileLength, depth + 1, ref count, type == "ilst"))
                    return false;
            }
            else if (type == "meta")
            {
                if (data.Length < 4 || !Mp4(data[4..], fileLength, depth + 1, ref count))
                    return false;
            }
            // 样本表的计数不能比实际表更长；声明巨量默认样本也不能按计数建立对象。
            else if (type == "stsz")
            {
                if (data.Length < 12)
                    return false;
                var sampleSize = BinaryPrimitives.ReadUInt32BigEndian(data[4..8]);
                var samples = BinaryPrimitives.ReadUInt32BigEndian(data[8..12]);
                if (samples > Math.Min(fileLength, 250_000) || (sampleSize == 0 && samples > (data.Length - 12) / 4)
                    || (sampleSize > 0 && (ulong)sampleSize * samples > (ulong)fileLength))
                {
                    return false;
                }
                if (sampleSize == 0)
                {
                    for (var i = 0; i < samples; i++)
                    {
                        if (BinaryPrimitives.ReadUInt32BigEndian(data.Slice(12 + i * 4, 4)) > fileLength)
                            return false;
                    }
                }
            }
            else if (type is "stts" or "ctts" or "stsc" or "stco" or "co64" or "stss")
            {
                var width = type switch { "stsc" => 12, "stco" or "stss" => 4, _ => 8 };
                if (data.Length < 8)
                    return false;
                var entries = BinaryPrimitives.ReadUInt32BigEndian(data[4..8]);
                if (entries > (data.Length - 8) / width || entries > 250_000)
                    return false;
            }
            atoms = atoms[(int)size..];
        }
        return true;
    }
}
