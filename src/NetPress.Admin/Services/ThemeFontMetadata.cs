using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace NetPress.Admin.Services;

/// <summary>读取站点字体的 OpenType 元数据，校验容器并限制解压大小。</summary>
internal sealed record ThemeFontMetadata(string Family, string Style, int Weight, int MaxWeight, string Format)
{
    internal const int MaxFileSize = 16 * 1024 * 1024;
    private const int MaxUncompressed = 48 * 1024 * 1024;
    private const uint TrueType = 0x00010000;
    private const uint OpenType = 0x4f54544f;
    private const uint Woff = 0x774f4646;
    private const uint Woff2 = 0x774f4632;
    private const uint Name = 0x6e616d65;
    private const uint Os2 = 0x4f532f32;
    private const uint Fvar = 0x66766172;
    private const uint Glyf = 0x676c7966;
    private const uint Loca = 0x6c6f6361;
    private const uint Hmtx = 0x686d7478;
    private static readonly string[] Woff2Tags =
    [
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT",
        "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
        "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar",
        "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill",
    ];
    private static readonly uint[] KnownTags = [.. Woff2Tags.Select(static tag => U32(Encoding.ASCII.GetBytes(tag)))];

    internal static ThemeFontMetadata? Read(ReadOnlyMemory<byte> file, string extension)
    {
        if (file.Length is < 12 or > MaxFileSize)
            return null;
        var format = (U32(file.Span), extension.ToLowerInvariant()) switch
        {
            (TrueType, ".ttf") => "ttf",
            (OpenType, ".otf") => "otf",
            (Woff, ".woff") => "woff",
            (Woff2, ".woff2") => "woff2",
            _ => null,
        };
        if (format is null)
            return null;
        try
        {
            var tables = format == "woff2" ? ReadWoff2(file.Span) : ReadDirectory(file, format == "woff");
            if (tables is null || !tables.TryGetValue(Name, out var names) || !tables.TryGetValue(Os2, out var metrics) ||
                metrics.Length < 64 || FamilyName(names.Span) is not { } family)
            {
                return null;
            }

            var weight = (int)U16(metrics.Span[4..]);
            weight = weight is >= 1 and <= 1000 ? weight : 400;
            var selection = U16(metrics.Span[62..]);
            var style = (selection & 1) != 0 ? "italic" : (selection & 512) != 0 ? "oblique" : "normal";
            var range = tables.TryGetValue(Fvar, out var variations) ? WeightRange(variations.Span) : null;
            return new ThemeFontMetadata(family, style, range?.Min ?? weight, range?.Max ?? weight, format);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    private static Dictionary<uint, ReadOnlyMemory<byte>>? ReadDirectory(ReadOnlyMemory<byte> file, bool woff)
    {
        var headerSize = woff ? 44 : 12;
        var recordSize = woff ? 20 : 16;
        var bytes = file.Span;
        if (bytes.Length < headerSize || woff && (!ValidWebHeader(bytes) || U32(bytes[16..]) > MaxUncompressed))
            return null;
        var count = U16(bytes[(woff ? 12 : 4)..]);
        var tableStart = headerSize + count * recordSize;
        if (count is 0 or > 512 || bytes.Length < tableStart)
            return null;
        var tables = new Dictionary<uint, ReadOnlyMemory<byte>>();
        var seen = new HashSet<uint>();
        long total = 0;
        for (var index = 0; index < count; index++)
        {
            var row = bytes.Slice(headerSize + index * recordSize, recordSize);
            var tag = U32(row);
            var offset = U32(row[(woff ? 4 : 8)..]);
            var length = U32(row[12..]);
            var stored = woff ? U32(row[8..]) : length;
            total += length;
            if (!seen.Add(tag) || offset < tableStart || stored > length ||
                offset + (long)stored > bytes.Length || total > MaxUncompressed)
            {
                return null;
            }
            if (tag is not (Name or Os2 or Fvar))
                continue;
            var data = file.Slice((int)offset, (int)stored);
            if (stored != length)
            {
                using var input = new MemoryStream(data.ToArray(), writable: false);
                using var compressed = new ZLibStream(input, CompressionMode.Decompress);
                var expanded = new byte[(int)length];
                compressed.ReadExactly(expanded);
                if (compressed.ReadByte() != -1)
                    return null;
                data = expanded;
            }
            tables.Add(tag, data);
        }
        return HasRequiredTables(seen) ? tables : null;
    }

    private static Dictionary<uint, ReadOnlyMemory<byte>>? ReadWoff2(ReadOnlySpan<byte> file)
    {
        if (file.Length < 48 || !ValidWebHeader(file) || U32(file[16..]) > MaxUncompressed)
            return null;
        var count = U16(file[12..]);
        var compressed = U32(file[20..]);
        if (count is 0 or > 512 || compressed == 0)
            return null;
        var entries = new Dictionary<uint, (int Offset, int Length)>();
        var offset = 48;
        var expandedLength = 0;
        for (var index = 0; index < count; index++)
        {
            if (offset >= file.Length)
                return null;
            var flags = file[offset++];
            var tagIndex = flags & 63;
            uint tag;
            if (tagIndex == 63)
            {
                if (file.Length - offset < 4)
                    return null;
                tag = U32(file[offset..]);
                offset += 4;
            }
            else
            {
                tag = KnownTags[tagIndex];
            }

            if (!ReadBase128(file, ref offset, out var length))
                return null;
            var transform = flags >> 6;
            var transformed = tag is Glyf or Loca ? transform == 0 : tag == Hmtx && transform == 1;
            if (!transformed && transform != (tag is Glyf or Loca ? 3 : 0) ||
                transformed && !ReadBase128(file, ref offset, out length) ||
                transformed && tag == Loca && length != 0 ||
                length > MaxUncompressed - expandedLength ||
                !entries.TryAdd(tag, (expandedLength, (int)length)))
            {
                return null;
            }
            expandedLength += (int)length;
        }
        if (compressed > file.Length - offset || !HasRequiredTables(entries.Keys))
            return null;

        var data = new byte[expandedLength];
        using var decoder = new BrotliDecoder();
        if (decoder.Decompress(file.Slice(offset, (int)compressed), data, out var consumed, out var written) != OperationStatus.Done ||
            consumed != compressed || written != data.Length)
        {
            return null;
        }

        var tables = new Dictionary<uint, ReadOnlyMemory<byte>>();
        foreach (var tag in new[] { Name, Os2, Fvar })
        {
            if (entries.TryGetValue(tag, out var table))
                tables.Add(tag, data.AsMemory(table.Offset, table.Length));
        }
        return tables;
    }

    private static bool ReadBase128(ReadOnlySpan<byte> data, ref int offset, out uint value)
    {
        value = 0;
        for (var index = 0; index < 5 && offset < data.Length; index++)
        {
            var next = data[offset++];
            if ((index == 0 && next == 128) || value > 0x01ffffff)
                return false;
            value = (value << 7) | (uint)(next & 127);
            if ((next & 128) == 0)
                return true;
        }
        return false;
    }

    private static string? FamilyName(ReadOnlySpan<byte> names)
    {
        if (names.Length < 6 || U16(names) > 1)
            return null;
        var count = U16(names[2..]);
        var storage = U16(names[4..]);
        if (storage < 6 + count * 12 || storage > names.Length)
            return null;
        var score = 0;
        string? family = null;
        for (var index = 0; index < count; index++)
        {
            var row = names.Slice(6 + index * 12, 12);
            var platform = U16(row);
            var language = U16(row[4..]);
            var id = U16(row[6..]);
            var length = U16(row[8..]);
            var offset = storage + U16(row[10..]);
            if (id is not (1 or 16) || platform is not (0 or 3) || length is 0 or > 512 || length % 2 != 0 ||
                offset + length > names.Length)
            {
                continue;
            }
            var priority = (id == 16 ? 10 : 1) + (language == 0x0409 ? 2 : 0);
            if (priority <= score)
                continue;
            var label = Encoding.BigEndianUnicode.GetString(names.Slice(offset, length)).Trim();
            if (label.Length is 0 or > 120 || label.Any(static c => char.IsControl(c) || c == '\uFFFD'))
                continue;
            score = priority;
            family = label.Normalize();
        }
        return family;
    }

    private static (int Min, int Max)? WeightRange(ReadOnlySpan<byte> variations)
    {
        if (variations.Length < 16 || U16(variations) != 1)
            return null;
        var start = U16(variations[4..]);
        var count = U16(variations[8..]);
        var size = U16(variations[10..]);
        if (start < 16 || size < 20 || start + (long)count * size > variations.Length)
            return null;
        for (var index = 0; index < count; index++)
        {
            var axis = variations.Slice(start + index * size, size);
            if (U32(axis) != 0x77676874)
                continue;
            var min = (int)Math.Ceiling(BinaryPrimitives.ReadInt32BigEndian(axis[4..]) / 65536d);
            var max = (int)Math.Floor(BinaryPrimitives.ReadInt32BigEndian(axis[12..]) / 65536d);
            return min >= 1 && max >= min && max <= 1000 ? (min, max) : null;
        }
        return null;
    }

    private static bool HasRequiredTables(IEnumerable<uint> tags)
    {
        var set = tags.ToHashSet();
        return set.Contains(Name) && set.Contains(Os2) && set.Contains(0x636d6170) && set.Contains(0x68656164) &&
            set.Contains(0x6d617870) && (set.Contains(Glyf) && set.Contains(Loca) || set.Contains(0x43464620) || set.Contains(0x43464632));
    }

    private static bool ValidWebHeader(ReadOnlySpan<byte> bytes) =>
        U32(bytes[4..]) is TrueType or OpenType && U32(bytes[8..]) == bytes.Length && U16(bytes[14..]) == 0;

    private static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16BigEndian(bytes);
    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
