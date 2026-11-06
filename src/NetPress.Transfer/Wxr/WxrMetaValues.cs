using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Transfer.Wxr;

/// <summary>读写 WordPress 标量及数组元数据；按用途限制列表和映射，不实例化 PHP 对象或引用。</summary>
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

    /// <summary>只读附件资料中的标量映射；嵌套数组可跳过，拒绝对象、引用、超限及截断值。</summary>
    internal static IReadOnlyDictionary<string, string>? ReadMap(string? row)
    {
        if (row is null || row.Length > 1024 * 1024)
            return null;
        ReadOnlySpan<byte> bytes = Encoding.UTF8.GetBytes(row);
        if (!Consume(ref bytes, "a:"u8) || !TryInteger(ref bytes, out var count) || count is < 0 or > 4096 || !Consume(ref bytes, ":{"u8))
            return null;
        var budget = 8192;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0L; index < count; index++)
        {
            if (!ReadValue(ref bytes, 0, ref budget, out var key) || key is null ||
                !ReadValue(ref bytes, 0, ref budget, out var value))
            {
                return null;
            }
            if (value is not null)
                result[key] = value;
        }
        return bytes.SequenceEqual("}"u8) ? result : null;
    }

    internal static string WriteMap(IReadOnlyDictionary<string, string> values)
    {
        var output = new StringBuilder(FormattableString.Invariant($"a:{values.Count}:{{"));
        foreach (var (key, value) in values)
        {
            output.Append(FormattableString.Invariant($"s:{Encoding.UTF8.GetByteCount(key)}:\"{key}\";"));
            output.Append(FormattableString.Invariant($"s:{Encoding.UTF8.GetByteCount(value)}:\"{value}\";"));
        }
        return output.Append('}').ToString();
    }

    private static bool ReadValue(ref ReadOnlySpan<byte> bytes, int depth, ref int budget, out string? scalar)
    {
        scalar = null;
        if (depth > 16 || --budget < 0)
            return false;
        if (TryString(ref bytes, out var text))
        {
            scalar = text;
            return true;
        }
        if (Consume(ref bytes, "N;"u8))
            return true;
        if (bytes.StartsWith("i:"u8) || bytes.StartsWith("b:"u8) || bytes.StartsWith("d:"u8))
        {
            var kind = bytes[0];
            bytes = bytes[2..];
            var end = bytes.IndexOf((byte)';');
            if (end is < 1 or > 64)
                return false;
            var token = bytes[..end];
            if (kind == 'b' ? !token.SequenceEqual("0"u8) && !token.SequenceEqual("1"u8) :
                kind == 'i' ? !Utf8Parser.TryParse(token, out long _, out var integerCount) || integerCount != token.Length :
                !Utf8Parser.TryParse(token, out double number, out var doubleCount) || doubleCount != token.Length || !double.IsFinite(number))
            {
                return false;
            }
            scalar = Encoding.UTF8.GetString(token);
            bytes = bytes[(end + 1)..];
            return true;
        }
        if (!Consume(ref bytes, "a:"u8) || !TryInteger(ref bytes, out var count) || count is < 0 or > 4096 || !Consume(ref bytes, ":{"u8))
            return false;
        for (var index = 0L; index < count; index++)
        {
            if (!ReadValue(ref bytes, depth + 1, ref budget, out _) || !ReadValue(ref bytes, depth + 1, ref budget, out _))
                return false;
        }
        return Consume(ref bytes, "}"u8);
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
