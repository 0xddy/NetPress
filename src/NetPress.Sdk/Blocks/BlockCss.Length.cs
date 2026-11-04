using System.Globalization;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

public static partial class BlockCss
{
    /// <summary>投影安全的非负 CSS 长度、百分比、auto 及 calc/min/max/clamp/var 表达式；无效值返回空引用。</summary>
    /// <remarks>只接受长度语法，不接受资源、声明、注释或转义。保留单位及变量名，表达式的最终布局值由浏览器计算。</remarks>
    public static string? Length(string? value)
    {
        if (value is null || value.Length > 512)
            return null;
        var css = value.Trim();
        if (css.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return "auto";
        return css.Length > 0 && new LengthReader(css).Read() ? css : null;
    }

    private static readonly HashSet<string> LengthUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        "%", "px", "em", "rem", "ex", "rex", "ch", "rch", "cap", "rcap", "ic", "ric", "lh", "rlh",
        "vw", "vh", "vi", "vb", "vmin", "vmax", "svw", "svh", "svi", "svb", "svmin", "svmax",
        "lvw", "lvh", "lvi", "lvb", "lvmin", "lvmax", "dvw", "dvh", "dvi", "dvb", "dvmin", "dvmax",
        "cm", "mm", "q", "in", "pt", "pc", "cqw", "cqh", "cqi", "cqb", "cqmin", "cqmax",
    };

    [GeneratedRegex(@"\G[+-]?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex LengthNumber();

    // Power 是长度的量纲，百分比按长度处理；null 表示 var() 在计算时才知道的类型。
    private readonly record struct LengthValue(int? Power, double? Number = null);

    private sealed class LengthReader(string source)
    {
        private int _position;
        private int _depth;

        internal bool Read()
        {
            var literal = char.IsAsciiDigit(source[0]) || source[0] is '.' or '+' or '-';
            if ((!literal && !char.IsAsciiLetter(source[0])) || !Value(out var value))
                return false;
            Space();
            return _position == source.Length && (value.Power is null or 1 || literal && value.Number == 0) &&
                (!literal || !source.StartsWith('-'));
        }

        private void Space()
        {
            while (_position < source.Length && source[_position] is ' ' or '\t' or '\r' or '\n' or '\f')
                _position++;
        }

        private bool Take(char character)
        {
            Space();
            if (_position == source.Length || source[_position] != character)
                return false;
            _position++;
            return true;
        }

        private bool Sum(out LengthValue value)
        {
            if (!Product(out value))
                return false;
            while (true)
            {
                var beforeSpace = _position;
                Space();
                if (_position == source.Length || source[_position] is not ('+' or '-'))
                    return true;
                // CSS 加减符号两侧必须有空白，避免把单位或负数字面量误读为运算符。
                var operation = source[_position++];
                var afterSign = _position;
                Space();
                if (beforeSpace == afterSign - 1 || afterSign == _position || !Product(out var right) ||
                    value.Power is { } leftPower && right.Power is { } rightPower && leftPower != rightPower)
                {
                    return false;
                }
                var number = value.Number is { } left && right.Number is { } r ? operation == '+' ? left + r : left - r : (double?)null;
                if (number is { } n && !double.IsFinite(n))
                    return false;
                value = new(value.Power ?? right.Power, number);
            }
        }

        private bool Product(out LengthValue value)
        {
            if (!Value(out value))
                return false;
            while (true)
            {
                var beforeSpace = _position;
                Space();
                if (_position == source.Length || source[_position] is not ('*' or '/'))
                {
                    _position = beforeSpace;
                    return true;
                }
                var operation = source[_position++];
                if (!Value(out var right) || operation == '/' && right.Number == 0)
                    return false;
                int? power = value.Power is { } a && right.Power is { } b ? operation == '*' ? a + b : a - b : null;
                var number = value.Number is { } left && right.Number is { } r ? operation == '*' ? left * r : left / r : (double?)null;
                if (power is < -16 or > 16 || number is { } n && !double.IsFinite(n))
                    return false;
                value = new(power, number);
            }
        }

        private bool Value(out LengthValue value)
        {
            value = default;
            Space();
            if (_position == source.Length)
                return false;
            var match = LengthNumber().Match(source, _position);
            if (match.Success)
            {
                if (!double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                    return false;
                _position += match.Length;
                var start = _position;
                while (_position < source.Length && (char.IsAsciiLetter(source[_position]) || source[_position] == '%'))
                    _position++;
                if (_position == start)
                    value = new(0, number);
                else if (LengthUnits.Contains(source[start.._position]))
                    value = new(1);
                else
                    return false;
                return true;
            }
            if (_depth >= 16)
                return false;
            _depth++;
            try
            {
                if (Take('('))
                    return Sum(out value) && Take(')');
                var start = _position;
                while (_position < source.Length && char.IsAsciiLetter(source[_position]))
                    _position++;
                var function = source[start.._position].ToLowerInvariant();
                // 函数名与括号之间不能有空白。
                if (_position == source.Length || source[_position++] != '(')
                    return false;
                if (function == "var")
                {
                    Space();
                    start = _position;
                    while (_position < source.Length && (char.IsAsciiLetterOrDigit(source[_position]) || source[_position] is '-' or '_'))
                        _position++;
                    if (_position - start < 3 || !source.AsSpan(start, _position - start).StartsWith("--", StringComparison.Ordinal))
                        return false;
                    if (Take(','))
                    {
                        Space();
                        if (source.AsSpan(_position).StartsWith("auto", StringComparison.OrdinalIgnoreCase))
                            _position += 4;
                        else if (!Value(out _))
                            return false;
                    }
                    value = new(null);
                    return Take(')');
                }
                if (function is not ("calc" or "min" or "max" or "clamp") || !Sum(out value))
                    return false;
                var count = 1;
                while (Take(','))
                {
                    if (function == "calc" || !Sum(out var next) || value.Power is { } a && next.Power is { } b && a != b)
                        return false;
                    value = new(value.Power ?? next.Power);
                    count++;
                }
                return (function != "clamp" || count == 3) && Take(')');
            }
            finally
            {
                _depth--;
            }
        }
    }
}
