using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.ThemePort;

/// <summary>只解释官方主题图案使用的静态表达式，不启动 PHP，也不执行任意函数。</summary>
internal sealed partial class StaticPhp(string source)
{
    private int _position;

    internal static string Render(string markup) => PhpSections().Replace(markup, static match => new StaticPhp(match.Groups[1].Value).Statements());

    private string Statements()
    {
        var output = new StringBuilder();
        Skip();
        while (_position < source.Length)
        {
            if (source.AsSpan(_position).StartsWith("echo ", StringComparison.Ordinal))
                _position += 5;
            output.Append(Expression());
            Require(';');
            Skip();
        }
        return output.ToString();
    }

    private string Expression()
    {
        var value = Atom();
        while (Take('.'))
            value += Atom();
        return value;
    }

    private string Atom()
    {
        Skip();
        if (_position < source.Length && source[_position] == '\'')
            return Literal();
        var start = _position;
        while (_position < source.Length && (char.IsAsciiLetter(source[_position]) || source[_position] == '_'))
            _position++;
        if (start == _position)
            throw Error("只允许字符串和登记过的静态函数");
        var function = source[start.._position];
        Require('(');
        var arguments = new List<string>();
        if (!Take(')'))
        {
            do
            {
                arguments.Add(Expression());
            }
            while (Take(','));
            Require(')');
        }
        return Call(function, arguments);
    }

    private string Literal()
    {
        Require('\'');
        var result = new StringBuilder();
        while (_position < source.Length)
        {
            var character = source[_position++];
            if (character == '\'')
                return result.ToString();
            if (character == '\\' && _position < source.Length && source[_position] is '\\' or '\'')
                character = source[_position++];
            result.Append(character);
        }
        throw Error("字符串未闭合");
    }

    private string Call(string name, List<string> args)
    {
        switch (name)
        {
            case "get_template_directory_uri" when args.Count == 0:
                return Port.ResourceRoot;
            case "__" when args.Count == 2:
            case "_x" when args.Count == 3:
                Domain(args);
                return args[0];
            case "esc_html_e" when args.Count == 2:
            case "esc_html__" when args.Count == 2:
            case "esc_attr_e" when args.Count == 2:
            case "esc_attr__" when args.Count == 2:
            case "esc_html_x" when args.Count == 3:
            case "esc_attr_x" when args.Count == 3:
                Domain(args);
                // WordPress 的 esc_html/esc_attr 不重复编码已有实体。
                return WebUtility.HtmlEncode(WebUtility.HtmlDecode(args[0]));
            case "esc_url" when args.Count == 1:
                if (!args[0].StartsWith(Port.ResourceRoot, StringComparison.Ordinal) &&
                    !args[0].StartsWith("https://", StringComparison.Ordinal))
                {
                    throw Error("未登记的 URL 形式");
                }
                return WebUtility.HtmlEncode(WebUtility.HtmlDecode(args[0]));
            case "wp_kses_post" when args.Count == 1:
                // 输入只能来自上面的静态字符串；区块入库存储仍执行生产清洗器。
                return args[0];
            case "printf" when args.Count >= 2:
                var index = 1;
                var text = FormatSpecifiers().Replace(args[0], match =>
                {
                    if (match.Value == "%%")
                        return "%";
                    if (match.Value != "%s" || index >= args.Count)
                        throw Error("未登记的 printf 格式");
                    return args[index++];
                });
                if (index != args.Count)
                    throw Error("printf 参数数量不匹配");
                return text;
            default:
                throw Error($"不支持函数或参数数量：{name}/{args.Count.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    private void Domain(List<string> args)
    {
        if (args[^1] != "twentytwentyfive")
            throw Error("未登记的翻译域");
    }

    private bool Take(char character)
    {
        Skip();
        if (_position >= source.Length || source[_position] != character)
            return false;
        _position++;
        return true;
    }

    private void Require(char character)
    {
        if (!Take(character))
            throw Error($"缺少 {character}");
    }

    private void Skip()
    {
        while (_position < source.Length)
        {
            if (char.IsWhiteSpace(source[_position]))
            {
                _position++;
            }
            else if (source.AsSpan(_position).StartsWith("/*", StringComparison.Ordinal))
            {
                var end = source.IndexOf("*/", _position + 2, StringComparison.Ordinal);
                if (end < 0)
                    throw Error("注释未闭合");
                _position = end + 2;
            }
            else if (source.AsSpan(_position).StartsWith("//", StringComparison.Ordinal))
            {
                var end = source.IndexOf('\n', _position);
                _position = end < 0 ? source.Length : end + 1;
            }
            else
            {
                return;
            }
        }
    }

    private InvalidDataException Error(string message) => new($"静态 PHP 偏移 {_position.ToString(CultureInfo.InvariantCulture)}：{message}。原文：{source}");

    [GeneratedRegex(@"<\?php(.*?)\?>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex PhpSections();

    [GeneratedRegex(@"%.?", RegexOptions.CultureInvariant)]
    private static partial Regex FormatSpecifiers();
}
