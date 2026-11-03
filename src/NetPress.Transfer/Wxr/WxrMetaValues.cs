using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Transfer.Wxr;

/// <summary>读取 WordPress 多值元数据。仅接受顺序整数键和字符串或整数值，不实例化 PHP 对象。</summary>
internal static partial class WxrMetaValues
{
    /// <summary>同键的数据库行保持顺序。数组类型的单行值使用 PHP 序列化；普通字符串只解包一层。</summary>
    internal static IEnumerable<string> ReadList(IEnumerable<string> rows)
    {
        foreach (var row in rows)
        {
            if (row.StartsWith("a:", StringComparison.Ordinal) && TryArray(row) is { } array)
            {
                foreach (var value in array)
                    yield return value;
            }
            else
            {
                yield return ReadString(row);
            }
        }
    }

    internal static string ReadString(string row)
    {
        if (!row.StartsWith("s:", StringComparison.Ordinal))
            return row;
        ReadOnlySpan<byte> bytes = Encoding.UTF8.GetBytes(row);
        return TryString(ref bytes, out var text) && bytes.IsEmpty ? text : row;
    }

    // WordPress 的 maybe_serialize 会再包一层看起来像序列化值的文本。
    internal static string WriteString(string value)
    {
        var trimmed = value.AsSpan().Trim(" \t\n\r\0\v");
        var semicolon = trimmed.IndexOf(';');
        var brace = trimmed.IndexOf('}');
        if (trimmed.SequenceEqual("N;") || (trimmed.Length >= 4 && (semicolon >= 0 || brace >= 0) &&
            semicolon is not (>= 0 and < 3) && brace is not (>= 0 and < 4) &&
            (trimmed[0] != 's' || trimmed.Contains('"')) && SerializedPrefix().IsMatch(trimmed)))
        {
            return FormattableString.Invariant($"s:{Encoding.UTF8.GetByteCount(value)}:\"{value}\";");
        }
        return value;
    }

    [GeneratedRegex(@"^(?:[saOE]:[0-9]+:|[bid]:[0-9.E+\-]+;)", RegexOptions.CultureInvariant)]
    private static partial Regex SerializedPrefix();

    private static List<string>? TryArray(string row)
    {
        ReadOnlySpan<byte> bytes = Encoding.UTF8.GetBytes(row);
        if (!Consume(ref bytes, "a:"u8) || !TryInteger(ref bytes, out var count) || count < 0 || !Consume(ref bytes, ":{"u8))
            return null;
        var values = new List<string>();
        while (values.Count < count)
        {
            if (!Consume(ref bytes, "i:"u8) || !TryInteger(ref bytes, out var index) || index != values.Count || !Consume(ref bytes, ";"u8))
                return null;
            if (TryString(ref bytes, out var value))
                values.Add(value);
            else if (Consume(ref bytes, "i:"u8) && TryInteger(ref bytes, out var number) && Consume(ref bytes, ";"u8))
                values.Add(number.ToString(CultureInfo.InvariantCulture));
            else
                return null;
        }
        return bytes.SequenceEqual("}"u8) ? values : null;
    }

    private static bool TryString(ref ReadOnlySpan<byte> bytes, out string text)
    {
        text = "";
        if (!bytes.StartsWith("s:"u8))
            return false;
        var rest = bytes[2..];
        if (!TryInteger(ref rest, out var length) || length < 0 || !Consume(ref rest, ":\""u8) || length > rest.Length)
            return false;
        var value = rest[..(int)length];
        rest = rest[(int)length..];
        if (!Consume(ref rest, "\";"u8))
            return false;
        text = Encoding.UTF8.GetString(value);
        bytes = rest;
        return true;
    }

    private static bool TryInteger(ref ReadOnlySpan<byte> bytes, out long number)
    {
        if (!Utf8Parser.TryParse(bytes, out number, out var consumed))
            return false;
        bytes = bytes[consumed..];
        return true;
    }

    private static bool Consume(ref ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> token)
    {
        if (!bytes.StartsWith(token))
            return false;
        bytes = bytes[token.Length..];
        return true;
    }
}
