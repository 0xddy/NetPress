using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NetPress.Media;

public static partial class MediaSniffer
{
    private static readonly UTF8Encoding FileTextEncoding = new(false, true);

    /// <summary>先认内容与容器，再按已知文件名区分共享容器和无独立魔数的文本、下载附件。</summary>
    private static (string Mime, string Extension)? DetectExtendedFile(ReadOnlySpan<byte> bytes, string fileName, (string Mime, string Extension)? basic)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        NativeMediaTypes.Extensions.TryGetValue(extension, out var expected);
        var suffix = extension.Length > 1 ? extension[1..] : "";
        if (bytes.Length >= 12 && bytes[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = Encoding.ASCII.GetString(bytes[8..12]);
            if (brand.StartsWith("3gp", StringComparison.Ordinal))
                return ("video/3gpp", "3gp");
            if (brand.StartsWith("3g2", StringComparison.Ordinal))
                return ("video/3gpp2", "3g2");
            if (brand is "heic" or "heix" or "hevc" or "hevx" or "mif1" or "msf1" or "heis" or "hevs")
                return expected?.StartsWith("image/hei", StringComparison.Ordinal) == true ? (expected, suffix) : ("image/heic", "heic");
        }
        if (basic is { Mime: "application/zip" })
            return expected is not null && expected != "application/zip" ? Package(bytes, expected, suffix) : null;
        if (basic is { Mime: "audio/ogg" } && bytes[..Math.Min(bytes.Length, 65536)].IndexOf("theora"u8) >= 0)
            return ("video/ogg", "ogv");
        if (basic is not null)
            return null;
        if (bytes.Length >= 26 && bytes.StartsWith("BM"u8))
            return ("image/bmp", "bmp");
        if (bytes.Length >= 8 && (bytes.StartsWith("II*\0"u8) || bytes.StartsWith("MM\0*"u8)))
            return ("image/tiff", "tif");
        if (bytes.Length >= 6 && bytes.StartsWith<byte>([0, 0, 1, 0]) && BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]) > 0)
            return ("image/x-icon", "ico");
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("AVI "u8))
            return suffix == "divx" ? ("video/divx", "divx") : ("video/avi", "avi");
        if (bytes.Length >= 9 && bytes.StartsWith("FLV\x01"u8))
            return ("video/x-flv", "flv");
        if (bytes.StartsWith<byte>([0, 0, 1, 0xba]) || bytes.StartsWith<byte>([0, 0, 1, 0xb3]))
            return ("video/mpeg", "mpg");
        if (bytes.StartsWith<byte>([0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c]))
            return ("application/x-7z-compressed", "7z");
        if (bytes.StartsWith("Rar!\x1A\x07"u8))
            return ("application/rar", "rar");
        if (bytes.StartsWith<byte>([0x1f, 0x8b, 8]))
            return ("application/x-gzip", "gz");
        if (bytes.Length >= 262 && bytes[257..262].SequenceEqual("ustar"u8))
            return ("application/x-tar", "tar");
        if (bytes.StartsWith("PK\x05\x06"u8))
            return ("application/zip", "zip");
        if (expected is null)
            return null;
        if (expected == "application/octet-stream")
            return suffix == "psd" && bytes.StartsWith("8BPS"u8) || suffix == "xcf" && bytes.StartsWith("gimp xcf"u8) ? (expected, suffix) : null;
        if (expected == "application/java")
            return bytes.StartsWith<byte>([0xca, 0xfe, 0xba, 0xbe]) ? (expected, suffix) : null;
        // 已知普通附件可包含宏或任意二进制数据；它们一律作为附件下载，不能落入 HTML/JS 的权限通道。
        // 扩展名决定无独立魔数格式的声明类型，不把这一步称为文件可打开或解码验证。
        if (OpaqueAttachment(expected))
        {
            if (bytes.StartsWith("MZ"u8) || bytes.StartsWith<byte>([0x7f, 0x45, 0x4c, 0x46]))
                return null;
            return (expected, suffix);
        }
        if (expected is "video/x-ms-asf" or "video/x-ms-wmx" or "video/x-ms-wm")
            return bytes.Length <= 1024 * 1024 && Wax(bytes) ? (expected, suffix) : null;
        if (expected == "application/rtf")
            return bytes.StartsWith("{\\rtf"u8) ? (expected, suffix) : null;
        if (expected == "application/ttaf+xml")
            return TimedText(bytes) ? (expected, suffix) : null;
        if (!expected.StartsWith("text/", StringComparison.Ordinal) && expected != "application/javascript")
            return null;
        if (!FileText(bytes, out var text))
            return null;
        if (expected == "text/calendar" && !(text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) && text.Contains("END:VCALENDAR", StringComparison.OrdinalIgnoreCase)))
            return null;
        if (expected == "text/vtt")
            return null; // WEBVTT 已由内容识别，错误签名不能退回扩展名。
        return (expected, suffix);
    }

    private static bool OpaqueAttachment(string mime) => mime is "application/msword" or
        "application/vnd.ms-powerpoint" or "application/vnd.ms-write" or "application/vnd.ms-excel" or
        "application/vnd.ms-access" or "application/vnd.ms-project" or "application/onenote" or
        "application/wordperfect";

    private static bool FileText(ReadOnlySpan<byte> bytes, out string text)
    {
        text = "";
        try
        {
            if (bytes.StartsWith<byte>([0xff, 0xfe]) || bytes.StartsWith<byte>([0xfe, 0xff]))
            {
                var encoding = new UnicodeEncoding(bigEndian: bytes[0] == 0xfe, byteOrderMark: true, throwOnInvalidBytes: true);
                text = encoding.GetString(bytes[2..]);
            }
            else
            {
                text = FileTextEncoding.GetString(bytes);
            }
            return !text.Any(static value => char.IsControl(value) && value is not ('\t' or '\r' or '\n' or '\f'));
        }
        catch (DecoderFallbackException) { return false; }
    }

    private static bool TimedText(ReadOnlySpan<byte> bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes.ToArray(), writable: false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024 });
            return XDocument.Load(reader).Root?.Name.LocalName == "tt";
        }
        catch (XmlException) { return false; }
    }

    private static (string Mime, string Extension)? Package(ReadOnlySpan<byte> bytes, string mime, string extension)
    {
        if (!PackageEntryBudget(bytes))
            return null;
        try
        {
            using var input = new MemoryStream(bytes.ToArray(), writable: false);
            using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false);
            if (zip.Entries.Count > 4096)
                return null;
            var contentTypes = zip.GetEntry("[Content_Types].xml");
            if (mime.StartsWith("application/vnd.oasis.opendocument.", StringComparison.Ordinal))
            {
                if (zip.GetEntry("mimetype") is not { Length: > 0 and <= 256 } type)
                    return null;
                using var typeStream = type.Open();
                var typeBytes = new byte[(int)type.Length];
                typeStream.ReadExactly(typeBytes);
                return typeStream.ReadByte() == -1 && Encoding.UTF8.GetString(typeBytes) == mime ? (mime, extension) : null;
            }
            if (mime.StartsWith("application/vnd.apple.", StringComparison.Ordinal))
                return zip.Entries.Any(static entry => entry.FullName is "index.xml" or "index.apxl" || entry.FullName.StartsWith("Index/", StringComparison.Ordinal) && entry.FullName.EndsWith(".iwa", StringComparison.Ordinal)) ? (mime, extension) : null;
            if (contentTypes is not { Length: > 0 and <= 65536 })
                return null;
            using var stream = contentTypes.Open();
            using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536 });
            var root = XDocument.Load(xml).Root;
            if (root?.Name != XName.Get("Types", "http://schemas.openxmlformats.org/package/2006/content-types"))
                return null;
            var parts = new List<(string? Part, string? Type)>();
            foreach (var declaration in root.Elements())
            {
                if (declaration.Name.LocalName == "Override")
                {
                    parts.Add((declaration.Attribute("PartName")?.Value.TrimStart('/'), declaration.Attribute("ContentType")?.Value));
                }
                else if (declaration.Name.LocalName == "Default" && declaration.Attribute("Extension")?.Value is { Length: > 0 } ending)
                {
                    foreach (var entry in zip.Entries.Where(entry => entry.FullName.EndsWith("." + ending, StringComparison.OrdinalIgnoreCase)))
                        parts.Add((entry.FullName, declaration.Attribute("ContentType")?.Value));
                }
            }
            var expected = PackageMainType(mime);
            return expected is not null && parts.Any(item => PackageTypeMatches(mime, expected, item.Type) && item.Part is { Length: > 0 } && zip.GetEntry(item.Part) is not null) ? (mime, extension) : null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or XmlException or ArgumentException) { return null; }
    }

    // Entries 会一次物化中央目录，先核普通 ZIP 尾记录的条目上限，避免仅在分配以后才检查预算。
    private static bool PackageEntryBudget(ReadOnlySpan<byte> bytes)
    {
        for (var offset = bytes.Length - 22; offset >= Math.Max(0, bytes.Length - 65557); offset--)
        {
            var end = bytes[offset..];
            if (!end.StartsWith("PK\x05\x06"u8) || 22 + BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != end.Length)
                continue;
            var entries = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            return entries <= 4096 && BinaryPrimitives.ReadUInt16LittleEndian(end[4..]) == 0 && BinaryPrimitives.ReadUInt16LittleEndian(end[6..]) == 0 &&
                BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) == entries && BinaryPrimitives.ReadUInt32LittleEndian(end[16..]) +
                (ulong)BinaryPrimitives.ReadUInt32LittleEndian(end[12..]) <= (ulong)offset;
        }
        return false;
    }

    // 单独导出的幻灯片可复用 PresentationML 的主文档部分；扩展名仍区分其声明用途。
    private static bool PackageTypeMatches(string mime, string expected, string? actual) => actual == expected ||
        mime is "application/vnd.openxmlformats-officedocument.presentationml.slide" or "application/vnd.ms-powerpoint.slide.macroEnabled.12" &&
        actual is not null && (actual.StartsWith("application/vnd.openxmlformats-officedocument.presentationml.", StringComparison.Ordinal) || actual.StartsWith("application/vnd.ms-powerpoint.", StringComparison.Ordinal));

    private static string? PackageMainType(string mime) => mime switch
    {
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.template" => "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml",
        "application/vnd.ms-word.document.macroEnabled.12" => "application/vnd.ms-word.document.macroEnabled.main+xml",
        "application/vnd.ms-word.template.macroEnabled.12" => "application/vnd.ms-word.template.macroEnabledTemplate.main+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.template" => "application/vnd.openxmlformats-officedocument.spreadsheetml.template.main+xml",
        "application/vnd.ms-excel.sheet.macroEnabled.12" => "application/vnd.ms-excel.sheet.macroEnabled.main+xml",
        "application/vnd.ms-excel.sheet.binary.macroEnabled.12" => "application/vnd.ms-excel.sheet.binary.macroEnabled.main",
        "application/vnd.ms-excel.template.macroEnabled.12" => "application/vnd.ms-excel.template.macroEnabled.main+xml",
        "application/vnd.ms-excel.addin.macroEnabled.12" => "application/vnd.ms-excel.addin.macroEnabled.main+xml",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation" => "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml",
        "application/vnd.openxmlformats-officedocument.presentationml.slideshow" => "application/vnd.openxmlformats-officedocument.presentationml.slideshow.main+xml",
        "application/vnd.openxmlformats-officedocument.presentationml.template" => "application/vnd.openxmlformats-officedocument.presentationml.template.main+xml",
        "application/vnd.openxmlformats-officedocument.presentationml.slide" => "application/vnd.openxmlformats-officedocument.presentationml.slide+xml",
        "application/vnd.ms-powerpoint.presentation.macroEnabled.12" => "application/vnd.ms-powerpoint.presentation.macroEnabled.main+xml",
        "application/vnd.ms-powerpoint.slideshow.macroEnabled.12" => "application/vnd.ms-powerpoint.slideshow.macroEnabled.main+xml",
        "application/vnd.ms-powerpoint.template.macroEnabled.12" => "application/vnd.ms-powerpoint.template.macroEnabled.main+xml",
        "application/vnd.ms-powerpoint.addin.macroEnabled.12" => "application/vnd.ms-powerpoint.addin.macroEnabled.main+xml",
        "application/vnd.ms-powerpoint.slide.macroEnabled.12" => "application/vnd.ms-powerpoint.slide.macroEnabled+xml",
        "application/oxps" => "application/vnd.ms-package.xps-fixeddocumentsequence+xml",
        "application/vnd.ms-xpsdocument" => "application/vnd.ms-package.xps-fixeddocumentsequence+xml",
        _ => null,
    };
}
