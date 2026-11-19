using System.Text;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>将日期区块保留的 PHP 格式或可表达的旧 .NET 格式写入 WordPress。</summary>
internal static class PostDateTransfer
{
    /// <summary>日期仍为动态配置；共享作者外观与原生 PHP 日期格式一起导入。</summary>
    /// <param name="source">原生日期区块属性。</param>
    /// <returns>保留作者外观与日期配置的本站属性。</returns>
    internal static JsonObject Import(JsonObject? source)
    {
        var attrs = ContextualBlockTransfer.Import(source, navigation: false);
        attrs.Remove("format");
        if (QuoteTransfer.Text(source, "format") is { } format)
        {
            attrs["wpDateFormat"] = format;
        }
        return attrs;
    }

    /// <summary>保留共享作者样式，只将实际可表达的日期格式写入原生字段。</summary>
    /// <param name="block">待导出的日期区块。</param>
    /// <returns>原生属性 JSON；无属性时返回空以保留默认自闭合形式。</returns>
    internal static string? Export(Block block)
    {
        var attrs = JsonNode.Parse(ContextualBlockTransfer.Export(block))!.AsObject();
        attrs.Remove("wpDateFormat");
        attrs.Remove("format");
        if (ExportFormat(block) is { } format)
        {
            attrs["format"] = format;
        }
        return attrs.Count > 0 ? attrs.ToJsonString() : null;
    }

    /// <summary>优先保留显式 PHP 格式；旧格式无法安全表达时交由目标站点采用默认格式。</summary>
    internal static string? ExportFormat(Block block)
    {
        if (block.GetString("wpDateFormat") is { Length: > 0 } wordpress)
            return wordpress;
        if (block.GetString("format") is not { Length: > 0 } legacy)
            return null;

        // 单字符是 .NET 标准格式，只有可排序格式与区域性和 UTC 转换均无关。
        // 其他标准格式依赖站点区域性，或包含 PHP 日期区块无法保留的亚秒精度。
        if (legacy.Length == 1)
            return legacy == "s" ? "Y-m-d\\TH:i:s" : null;

        var result = new StringBuilder(legacy.Length);
        for (var index = 0; index < legacy.Length; index++)
        {
            var token = legacy[index];
            if (token == '\\')
            {
                if (++index >= legacy.Length)
                    return null;
                AppendLiteral(result, legacy[index]);
                continue;
            }

            if (token is '\'' or '"')
            {
                var quote = token;
                var closed = false;
                while (++index < legacy.Length)
                {
                    token = legacy[index];
                    if (token == quote)
                    {
                        closed = true;
                        break;
                    }
                    if (token == '\\' && ++index >= legacy.Length)
                        return null;
                    AppendLiteral(result, legacy[index]);
                }
                if (!closed)
                    return null;
                continue;
            }

            var count = 1;
            if (token == '%')
            {
                if (++index >= legacy.Length || legacy[index] is '%' or '\\' or '\'' or '"')
                    return null;
                token = legacy[index];
            }
            else
            {
                while (index + 1 < legacy.Length && legacy[index + 1] == token)
                {
                    count++;
                    index++;
                }
            }

            var mapped = MapToken(token, count);
            if (mapped is not null)
            {
                result.Append(mapped);
                continue;
            }

            // 这些 .NET 格式字符有实际含义；不把无法表达的格式误当成普通文字。
            if (token is 'y' or 'M' or 'd' or 'h' or 'H' or 'm' or 's' or 't' or 'z' or 'K' or 'f' or 'F' or 'g')
                return null;
            for (var literal = 0; literal < count; literal++)
                AppendLiteral(result, token);
        }

        return result.Length > 0 ? result.ToString() : null;
    }

    private static string? MapToken(char token, int count) => (token, count) switch
    {
        ('y', 2) => "y",
        ('y', 4) => "Y",
        ('M', 1) => "n",
        ('M', 2) => "m",
        ('M', 3) => "M",
        ('M', 4) => "F",
        ('d', 1) => "j",
        ('d', 2) => "d",
        ('d', 3) => "D",
        ('d', 4) => "l",
        ('h', 1) => "g",
        ('h', 2) => "h",
        ('H', 1) => "G",
        ('H', 2) => "H",
        // PHP 没有不补零的分钟、秒数，也没有仅含小时的时区偏移。
        ('m', 2) => "i",
        ('s', 2) => "s",
        ('t', 2) => "A",
        ('z', 3) or ('K', 1) => "P",
        _ => null
    };

    private static void AppendLiteral(StringBuilder result, char value)
    {
        // PHP 的字母各自可能是日期 token；逐字符转义也能完整保留英文文字。
        if (char.IsAsciiLetter(value) || value == '\\')
            result.Append('\\');
        result.Append(value);
    }
}
