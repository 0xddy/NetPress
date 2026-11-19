using System.Buffers.Binary;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NetPress.Media;

public static partial class MediaSniffer
{
    private static readonly byte[] AsfHeader = new Guid("75B22630-668E-11CF-A6D9-00AA0062CE6C").ToByteArray();
    private static readonly byte[] AsfStream = new Guid("B7DC0791-A9B7-11CF-8EE6-00C00C205365").ToByteArray();
    private static readonly byte[] AsfAudio = new Guid("F8699E40-5B4D-11CF-A8FD-00805F5C442B").ToByteArray();
    private static readonly byte[] AsfVideo = new Guid("BC19EFC0-5B4D-11CF-A8FD-00805F5C442B").ToByteArray();

    /// <summary>容器轨道必须从完整已限长文件判定；文本播放列表还需扩展名和内容同时匹配。</summary>
    internal static (string Mime, string Extension)? DetectFile(ReadOnlySpan<byte> bytes, string fileName)
    {
        if (bytes.StartsWith(AsfHeader))
        {
            var kind = AsfKind(bytes);
            if (kind == true)
                return ("audio/x-ms-wma", "wma");
            if (kind is null)
                return null;
            return Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".wmv" => ("video/x-ms-wmv", "wmv"),
                ".wm" => ("video/x-ms-wm", "wm"),
                _ => ("video/x-ms-asf", "asf"),
            };
        }
        if (bytes.StartsWith(".RMF"u8))
            return RealAudio(bytes) ? ("audio/x-realaudio", "ra") : null;
        if (bytes.Length > 4 && BinaryPrimitives.ReadUInt32BigEndian(bytes) == 0x1a45dfa3 && HasDocType(bytes[4..], "matroska"u8))
            return MatroskaKind(bytes) switch { true => ("audio/x-matroska", "mka"), false => ("video/x-matroska", "mkv"), _ => null };
        var extension = Path.GetExtension(fileName);
        if (extension.Equals(".ram", StringComparison.OrdinalIgnoreCase) && bytes.Length <= 1024 * 1024)
        {
            var entries = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(static line => !line.StartsWith('#')).ToArray();
            if (entries.Length > 0 && entries.All(static line => PlaylistUrl(line)))
                return ("audio/x-realaudio", "ram");
        }
        if (extension.Equals(".wax", StringComparison.OrdinalIgnoreCase) && bytes.Length <= 1024 * 1024 && Wax(bytes))
            return ("audio/x-ms-wax", "wax");
        // UTF-16 小端 BOM 也符合宽松的 MPEG 同步头；原生文本附件先按声明编码完整验证。
        if ((bytes.StartsWith<byte>([0xff, 0xfe]) || bytes.StartsWith<byte>([0xfe, 0xff])) &&
            NativeMediaTypes.Extensions.TryGetValue(extension, out var declared) &&
            (declared.StartsWith("text/", StringComparison.Ordinal) || declared is "application/javascript" or "application/ttaf+xml"))
        {
            return DetectExtendedFile(bytes, fileName, basic: null);
        }
        var basic = Detect(bytes[..Math.Min(bytes.Length, HeaderLength)]);
        return DetectExtendedFile(bytes, fileName, basic) ?? basic;
    }

    private static bool PlaylistUrl(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" or "rtsp" or "pnm" or "mms" && uri.UserInfo.Length == 0;

    private static bool Wax(ReadOnlySpan<byte> bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes.ToArray(), writable: false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024 });
            var root = XDocument.Load(reader).Root;
            return root?.Name.LocalName.Equals("asx", StringComparison.OrdinalIgnoreCase) == true &&
                root.Descendants().Where(static element => element.Name.LocalName.Equals("ref", StringComparison.OrdinalIgnoreCase))
                    .All(static element => element.Attributes().FirstOrDefault(static attribute => attribute.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase)) is { } href && PlaylistUrl(href.Value));
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static bool? AsfKind(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 30)
            return null;
        var length = BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[24..]);
        if (length < 30 || length > (ulong)bytes.Length || count > 10000)
            return null;
        var objects = bytes[30..(int)length];
        var audio = false;
        var video = false;
        for (var index = 0U; index < count; index++)
        {
            if (objects.Length < 24)
                return null;
            var size = BinaryPrimitives.ReadUInt64LittleEndian(objects[16..]);
            if (size < 24 || size > (ulong)objects.Length)
                return null;
            if (objects[..16].SequenceEqual(AsfStream))
            {
                if (size < 40)
                    return null;
                audio |= objects[24..40].SequenceEqual(AsfAudio);
                video |= objects[24..40].SequenceEqual(AsfVideo);
            }
            objects = objects[(int)size..];
        }
        return video ? false : audio ? true : null;
    }

    private static bool RealAudio(ReadOnlySpan<byte> bytes)
    {
        var audio = false;
        var count = 0;
        while (bytes.Length >= 10 && ++count <= 10000)
        {
            if (bytes.StartsWith("DATA"u8))
                return audio;
            var size = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
            if (size < 10 || size > bytes.Length)
                return false;
            if (bytes.StartsWith("MDPR"u8))
            {
                var properties = bytes[10..(int)size];
                if (properties.Length < 32 || properties[30] + 32 > properties.Length)
                    return false;
                var offset = 31 + properties[30];
                var mimeLength = properties[offset++];
                if (offset + mimeLength > properties.Length)
                    return false;
                var mime = properties.Slice(offset, mimeLength);
                if (mime.StartsWith("video/"u8))
                    return false;
                audio |= mime.SequenceEqual("audio/x-pn-realaudio"u8) || mime.SequenceEqual("audio/x-pn-multirate-realaudio"u8);
            }
            bytes = bytes[(int)size..];
        }
        return audio && bytes.IsEmpty;
    }

    private static bool? MatroskaKind(ReadOnlySpan<byte> bytes)
    {
        if (!Element(ref bytes, out _, out _) || !Element(ref bytes, out var segment, out var body, allowUnknown: true) || segment != 0x18538067)
            return null;
        var count = 0;
        while (!body.IsEmpty && ++count <= 10000)
        {
            if (!Element(ref body, out var id, out var value))
                return null;
            if (id != 0x1654AE6B)
                continue;
            var audio = false;
            var video = false;
            while (!value.IsEmpty && ++count <= 10000)
            {
                if (!Element(ref value, out var entry, out var track))
                    return null;
                if (entry != 0xae)
                    continue;
                while (!track.IsEmpty && ++count <= 10000)
                {
                    if (!Element(ref track, out var field, out var number))
                        return null;
                    if (field == 0x83 && number.Length is > 0 and <= 8)
                    {
                        var kind = 0UL;
                        foreach (var octet in number)
                            kind = (kind << 8) | octet;
                        audio |= kind == 2;
                        video |= kind == 1;
                    }
                }
            }
            return count <= 10000 ? video ? false : audio ? true : null : null;
        }
        return null;
    }

    private static bool Element(ref ReadOnlySpan<byte> bytes, out ulong id, out ReadOnlySpan<byte> value, bool allowUnknown = false)
    {
        value = default;
        if (!ReadVint(ref bytes, identifier: true, out id) || !ReadVint(ref bytes, identifier: false, out var length, allowUnknown) ||
            !allowUnknown && length > (ulong)bytes.Length)
        {
            return false;
        }
        var size = (int)Math.Min(length, (ulong)bytes.Length);
        value = bytes[..size];
        bytes = bytes[size..];
        return true;
    }
}
