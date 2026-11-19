using System.Buffers.Binary;
using System.Text;

namespace NetPress.Media;

/// <summary>按魔数识别文件类型（不信扩展名），并从图片头里读宽高（不解码像素，不依赖图像库）。</summary>
public static partial class MediaSniffer
{
    /// <summary>识别需要的字节数。</summary>
    public const int HeaderLength = 1445;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>识别类型。</summary>
    /// <param name="head">文件开头（至少 <see cref="HeaderLength"/> 字节，短文件给全部）。</param>
    /// <returns>类型与扩展名；认不出为 <see langword="null"/>。</returns>
    public static (string Mime, string Extension)? Detect(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 14 && head.StartsWith("MThd"u8) && BinaryPrimitives.ReadUInt32BigEndian(head[4..]) == 6 &&
            BinaryPrimitives.ReadUInt16BigEndian(head[8..]) <= 2 && BinaryPrimitives.ReadUInt16BigEndian(head[10..]) > 0 &&
            BinaryPrimitives.ReadUInt16BigEndian(head[12..]) != 0)
        {
            return ("audio/midi", "mid");
        }
        if (head.Length >= 6 && head[..3].SequenceEqual(".ra"u8) && head[3] == 0xfd && BinaryPrimitives.ReadUInt16BigEndian(head[4..]) is >= 3 and <= 5)
            return ("audio/x-realaudio", "ra");
        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
        {
            return ("image/jpeg", "jpg");
        }

        if (head.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(head) == 0x1A45DFA3)
        {
            return IsWebM(head[4..]) ? ("video/webm", "webm") : null;
        }

        if (head.Length >= 8 && head[..8].SequenceEqual(PngSignature))
        {
            return ("image/png", "png");
        }

        if (head.Length >= 6 && StartsWith(head, "GIF87a", "GIF89a"))
        {
            return ("image/gif", "gif");
        }

        if (head.Length >= 12 && StartsWith(head, "RIFF") && Ascii(head[8..12]) == "WEBP")
        {
            return ("image/webp", "webp");
        }

        if (head.Length >= 12 && StartsWith(head, "RIFF") && head[8..12].SequenceEqual("WAVE"u8))
            return ("audio/wav", "wav");

        if (head.StartsWith("fLaC"u8))
            return ("audio/flac", "flac");

        if (head.Length >= 12 && Ascii(head[4..8]) == "ftyp")
        {
            var brand = Ascii(head[8..12]);
            return brand switch
            {
                "avif" or "avis" => ("image/avif", "avif"),
                "heic" or "heix" or "mif1" => ("image/heic", "heic"),
                "qt  " => ("video/quicktime", "mov"),
                "M4A " or "M4B " => ("audio/mp4", "m4a"),
                _ => ("video/mp4", "mp4"),
            };
        }

        var vtt = head.StartsWith("\uFEFF"u8) ? head[3..] : head;
        if (vtt.StartsWith("WEBVTT"u8) && (vtt.Length == 6 || vtt[6] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
        {
            return ("text/vtt", "vtt");
        }

        if (head.Length >= 4 && StartsWith(head, "%PDF"))
        {
            return ("application/pdf", "pdf");
        }

        if (head.Length >= 4 && head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04)
        {
            return ("application/zip", "zip");
        }

        if (head.Length >= 3 && StartsWith(head, "ID3"))
        {
            return ("audio/mpeg", "mp3");
        }

        // ADTS 的 layer 位为 00；MPEG 音频的 layer 不为 00，避免将 AAC 误判成 MP3。
        if (head.Length >= 7 && head[0] == 0xFF && (head[1] & 0xF6) == 0xF0)
            return ("audio/aac", "aac");

        if (head.Length >= 2 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0 && (head[1] & 0x06) != 0)
        {
            return ("audio/mpeg", "mp3");
        }

        if (head.Length >= 4 && StartsWith(head, "OggS"))
        {
            return ("audio/ogg", "ogg");
        }

        var text = Ascii(head).TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) || (text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && text.Contains("<svg", StringComparison.OrdinalIgnoreCase)))
        {
            return ("image/svg+xml", "svg");
        }

        return null;
    }

    // EBML 文件由带长度的元素组成。Matroska 和 WebM 的开头相同，只有 DocType 元素才决定格式。
    private static bool IsWebM(ReadOnlySpan<byte> header) => HasDocType(header, "webm"u8);

    private static bool HasDocType(ReadOnlySpan<byte> header, ReadOnlySpan<byte> expected)
    {
        if (!ReadVint(ref header, identifier: false, out var headerSize) || headerSize > (ulong)header.Length)
            return false;
        var children = header[..(int)headerSize];
        var foundType = false;
        while (!children.IsEmpty)
        {
            if (!ReadVint(ref children, identifier: true, out var id) ||
                !ReadVint(ref children, identifier: false, out var length) || length > (ulong)children.Length)
            {
                return false;
            }
            var value = children[..(int)length];
            if (id == 0x4282)
            {
                if (foundType || !value.TrimEnd((byte)0).SequenceEqual(expected))
                    return false;
                foundType = true;
            }
            children = children[(int)length..];
        }
        return foundType;
    }

    private static bool ReadVint(ref ReadOnlySpan<byte> data, bool identifier, out ulong value, bool allowUnknown = false)
    {
        value = 0;
        if (data.IsEmpty || data[0] == 0)
            return false;
        var width = 1;
        var marker = 0x80;
        while ((data[0] & marker) == 0)
        {
            width++;
            marker >>= 1;
        }
        if (width > data.Length || (identifier && width > 4))
            return false;
        value = identifier ? data[0] : (uint)(data[0] & (marker - 1));
        for (var i = 1; i < width; i++)
            value = (value << 8) | data[i];
        data = data[width..];
        return identifier || allowUnknown || value != (1UL << (7 * width)) - 1;
    }

    /// <summary>从图片头里读宽高。</summary>
    /// <param name="data">文件内容（JPEG 要扫描到帧头，给整个文件最稳）。</param>
    /// <param name="mime">已识别的类型。</param>
    /// <returns>宽高；读不出为 <see langword="null"/>。</returns>
    public static (int Width, int Height)? ReadDimensions(ReadOnlySpan<byte> data, string mime)
    {
        try
        {
            return mime switch
            {
                "image/png" when data.Length >= 24 => ((int)BinaryPrimitives.ReadUInt32BigEndian(data[16..20]), (int)BinaryPrimitives.ReadUInt32BigEndian(data[20..24])),
                "image/gif" when data.Length >= 10 => (BinaryPrimitives.ReadUInt16LittleEndian(data[6..8]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..10])),
                "image/webp" => ReadWebP(data),
                "image/jpeg" => ReadJpeg(data),
                _ => null,
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static (int, int)? ReadWebP(ReadOnlySpan<byte> data)
    {
        if (data.Length < 30)
        {
            return null;
        }

        var chunk = Ascii(data[12..16]);
        return chunk switch
        {
            "VP8 " => (BinaryPrimitives.ReadUInt16LittleEndian(data[26..28]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(data[28..30]) & 0x3FFF),
            "VP8L" => (((data[21] | (data[22] << 8)) & 0x3FFF) + 1, (((data[22] >> 6) | (data[23] << 2) | ((data[24] & 0x0F) << 10)) & 0x3FFF) + 1),
            "VP8X" => ((data[24] | (data[25] << 8) | (data[26] << 16)) + 1, (data[27] | (data[28] << 8) | (data[29] << 16)) + 1),
            _ => null,
        };
    }

    private static (int, int)? ReadJpeg(ReadOnlySpan<byte> data)
    {
        var i = 2;
        while (i + 9 < data.Length)
        {
            if (data[i] != 0xFF)
            {
                i++;
                continue;
            }

            var marker = data[i + 1];
            if (marker == 0xFF)
            {
                i++;
                continue;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                i += 2;
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(i + 2)..(i + 4)]);
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(i + 7)..(i + 9)]), BinaryPrimitives.ReadUInt16BigEndian(data[(i + 5)..(i + 7)]));
            }

            if (marker == 0xDA)
            {
                return null;   // 到了扫描数据还没见帧头
            }

            i += 2 + length;
        }

        return null;
    }

    private static bool StartsWith(ReadOnlySpan<byte> head, params string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (head.Length >= prefix.Length && Ascii(head[..prefix.Length]) == prefix)
            {
                return true;
            }
        }

        return false;
    }

    private static string Ascii(ReadOnlySpan<byte> bytes) => Encoding.ASCII.GetString(bytes);
}
