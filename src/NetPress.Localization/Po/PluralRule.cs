using System.Globalization;

namespace NetPress.Localization.Po;

/// <summary>
/// 复数规则：PO 头部 <c>Plural-Forms: nplurals=N; plural=EXPR;</c> 里的那段 C 表达式，按数量算出用第几形译文。
/// 表达式只有变量 <c>n</c>、整数、<c>? :</c>、<c>||</c>、<c>&amp;&amp;</c>、<c>== != &lt; &gt; &lt;= &gt;=</c>、<c>% + - * /</c>、<c>!</c> 与括号（gettext 的约定）。
/// </summary>
public sealed class PluralRule
{
    private readonly Func<long, int> _evaluate;

    private PluralRule(int count, string expression, Func<long, int> evaluate)
    {
        Count = count;
        Expression = expression;
        _evaluate = evaluate;
    }

    /// <summary>gettext 的缺省：两形，<c>n != 1</c> 用复数。</summary>
    public static PluralRule Default { get; } = new(2, "(n != 1)", static n => n != 1 ? 1 : 0);

    /// <summary>复数形式的个数（<c>nplurals</c>）。</summary>
    public int Count { get; }

    /// <summary>选形的表达式（<c>plural=</c> 后面那段，原样）。</summary>
    public string Expression { get; }

    /// <summary>解析 <c>Plural-Forms</c> 头的值。</summary>
    /// <param name="pluralForms">形如 <c>nplurals=2; plural=(n != 1);</c>。</param>
    /// <returns>规则。</returns>
    /// <exception cref="PoFormatException">写法不对或表达式含不支持的记号。</exception>
    public static PluralRule Parse(string pluralForms)
    {
        ArgumentNullException.ThrowIfNull(pluralForms);
        var position = 0;
        ExpectWord(pluralForms, ref position, "nplurals");
        ExpectChar(pluralForms, ref position, '=');
        var count = ReadCount(pluralForms, ref position);
        ExpectChar(pluralForms, ref position, ';');
        ExpectWord(pluralForms, ref position, "plural");
        ExpectChar(pluralForms, ref position, '=');

        var rest = pluralForms[position..];
        var semicolon = rest.IndexOf(';');
        if (semicolon >= 0)
        {
            var tail = rest[(semicolon + 1)..].Trim();
            if (tail.Length > 0)
            {
                throw new PoFormatException("Plural-Forms 里有多余的内容：" + tail);
            }

            rest = rest[..semicolon];
        }

        var expression = rest.Trim();
        if (expression.Length == 0)
        {
            throw new PoFormatException("Plural-Forms 里 plural= 后面没有表达式。");
        }

        var evaluate = new ExpressionParser(expression).ParseAll();
        return new PluralRule(count, expression, n => (int)Math.Clamp(evaluate(n), int.MinValue, int.MaxValue));
    }

    /// <summary>按数量选第几形（从 0 数）；结果夹在 <c>[0, Count - 1]</c>。负数按绝对值算。</summary>
    /// <param name="n">数量。</param>
    public int IndexOf(long n)
    {
        var magnitude = n == long.MinValue ? long.MaxValue : n < 0 ? -n : n;
        var index = _evaluate(magnitude);
        return Math.Clamp(index, 0, Count - 1);
    }

    /// <summary>跳过空白后，要求接下来是某个单词。</summary>
    private static void ExpectWord(string text, ref int position, string word)
    {
        SkipSpace(text, ref position);
        if (position + word.Length > text.Length || string.CompareOrdinal(text, position, word, 0, word.Length) != 0)
        {
            throw new PoFormatException("Plural-Forms 里这里应当是 " + word + "。");
        }

        position += word.Length;
    }

    /// <summary>跳过空白后，要求接下来是某个字符。</summary>
    private static void ExpectChar(string text, ref int position, char expected)
    {
        SkipSpace(text, ref position);
        if (position >= text.Length || text[position] != expected)
        {
            throw new PoFormatException("Plural-Forms 里这里应当是 " + expected + "。");
        }

        position++;
    }

    /// <summary>读 <c>nplurals</c> 的值：正整数。</summary>
    private static int ReadCount(string text, ref int position)
    {
        SkipSpace(text, ref position);
        var start = position;
        while (position < text.Length && char.IsAsciiDigit(text[position]))
        {
            position++;
        }

        if (position == start
            || !int.TryParse(text.AsSpan(start, position - start), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || count <= 0)
        {
            throw new PoFormatException("Plural-Forms 里 nplurals 必须是正整数。");
        }

        return count;
    }

    /// <summary>跳过空白。</summary>
    private static void SkipSpace(string text, ref int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position]))
        {
            position++;
        }
    }

    /// <summary>把 C 表达式子集递归下降解析成一棵闭包树。</summary>
    private sealed class ExpressionParser
    {
        private readonly string _text;
        private int _position;

        internal ExpressionParser(string text) => _text = text;

        private const int MaxDepth = 64;

        /// <summary>解析整段；后面不许有多余记号。</summary>
        internal Func<long, long> ParseAll()
        {
            var result = ParseConditional(0);
            SkipSpace();
            if (_position < _text.Length)
            {
                throw new PoFormatException("复数表达式里有多余的记号：" + _text[_position..]);
            }

            return result;
        }

        private static int Enter(int depth) => depth < MaxDepth ? depth + 1 : throw new PoFormatException("复数表达式嵌套过深。");

        /// <summary><c>? :</c>，右结合，优先级最低。</summary>
        private Func<long, long> ParseConditional(int depth)
        {
            var next = Enter(depth);
            var condition = ParseOr(next);
            if (!TryRead('?'))
            {
                return condition;
            }

            var whenTrue = ParseConditional(next);
            if (!TryRead(':'))
            {
                throw new PoFormatException("复数表达式里的 ? 缺少配对的 :。");
            }

            var whenFalse = ParseConditional(next);
            return n => condition(n) != 0 ? whenTrue(n) : whenFalse(n);
        }

        /// <summary><c>||</c>。</summary>
        private Func<long, long> ParseOr(int depth)
        {
            var left = ParseAnd(depth);
            while (TryRead('|', '|'))
            {
                var right = ParseAnd(depth);
                var previous = left;
                left = n => previous(n) != 0 || right(n) != 0 ? 1 : 0;
            }

            return left;
        }

        /// <summary><c>&amp;&amp;</c>。</summary>
        private Func<long, long> ParseAnd(int depth)
        {
            var left = ParseEquality(depth);
            while (TryRead('&', '&'))
            {
                var right = ParseEquality(depth);
                var previous = left;
                left = n => previous(n) != 0 && right(n) != 0 ? 1 : 0;
            }

            return left;
        }

        /// <summary><c>== !=</c>。</summary>
        private Func<long, long> ParseEquality(int depth)
        {
            var left = ParseRelational(depth);
            while (true)
            {
                var previous = left;
                if (TryRead('=', '='))
                {
                    var right = ParseRelational(depth);
                    left = n => previous(n) == right(n) ? 1 : 0;
                }
                else if (TryRead('!', '='))
                {
                    var right = ParseRelational(depth);
                    left = n => previous(n) != right(n) ? 1 : 0;
                }
                else
                {
                    return left;
                }
            }
        }

        /// <summary><c>&lt; &gt; &lt;= &gt;=</c>。</summary>
        private Func<long, long> ParseRelational(int depth)
        {
            var left = ParseAdditive(depth);
            while (true)
            {
                var previous = left;
                if (TryRead('<', '='))
                {
                    var right = ParseAdditive(depth);
                    left = n => previous(n) <= right(n) ? 1 : 0;
                }
                else if (TryRead('>', '='))
                {
                    var right = ParseAdditive(depth);
                    left = n => previous(n) >= right(n) ? 1 : 0;
                }
                else if (TryRead('<'))
                {
                    var right = ParseAdditive(depth);
                    left = n => previous(n) < right(n) ? 1 : 0;
                }
                else if (TryRead('>'))
                {
                    var right = ParseAdditive(depth);
                    left = n => previous(n) > right(n) ? 1 : 0;
                }
                else
                {
                    return left;
                }
            }
        }

        /// <summary><c>+ -</c>。</summary>
        private Func<long, long> ParseAdditive(int depth)
        {
            var left = ParseMultiplicative(depth);
            while (true)
            {
                var previous = left;
                if (TryRead('+'))
                {
                    var right = ParseMultiplicative(depth);
                    left = n => previous(n) + right(n);
                }
                else if (TryRead('-'))
                {
                    var right = ParseMultiplicative(depth);
                    left = n => previous(n) - right(n);
                }
                else
                {
                    return left;
                }
            }
        }

        /// <summary><c>* / %</c>；除零与模零结果 0。</summary>
        private Func<long, long> ParseMultiplicative(int depth)
        {
            var left = ParseUnary(depth);
            while (true)
            {
                var previous = left;
                if (TryRead('*'))
                {
                    var right = ParseUnary(depth);
                    left = n => previous(n) * right(n);
                }
                else if (TryRead('/'))
                {
                    var right = ParseUnary(depth);
                    left = n =>
                    {
                        var divisor = right(n);
                        return divisor == 0 ? 0 : previous(n) / divisor;
                    };
                }
                else if (TryRead('%'))
                {
                    var right = ParseUnary(depth);
                    left = n =>
                    {
                        var divisor = right(n);
                        return divisor == 0 ? 0 : previous(n) % divisor;
                    };
                }
                else
                {
                    return left;
                }
            }
        }

        /// <summary>一元 <c>!</c>。</summary>
        private Func<long, long> ParseUnary(int depth)
        {
            var next = Enter(depth);
            SkipSpace();
            if (_position < _text.Length
                && _text[_position] == '!'
                && (_position + 1 >= _text.Length || _text[_position + 1] != '='))
            {
                _position++;
                var operand = ParseUnary(next);
                return n => operand(n) == 0 ? 1 : 0;
            }

            return ParsePrimary(next);
        }

        /// <summary>变量 <c>n</c>、十进制整数、括号。</summary>
        private Func<long, long> ParsePrimary(int depth)
        {
            SkipSpace();
            if (_position >= _text.Length)
            {
                throw new PoFormatException("复数表达式不完整。");
            }

            var current = _text[_position];
            if (current == '(')
            {
                _position++;
                var inner = ParseConditional(Enter(depth));
                if (!TryRead(')'))
                {
                    throw new PoFormatException("复数表达式里的括号不配对。");
                }

                return inner;
            }

            if (current == 'n')
            {
                _position++;
                if (_position < _text.Length && (char.IsAsciiLetterOrDigit(_text[_position]) || _text[_position] == '_'))
                {
                    throw new PoFormatException("复数表达式里有不认识的记号：" + _text[_position..]);
                }

                return static n => n;
            }

            if (char.IsAsciiDigit(current))
            {
                var start = _position;
                while (_position < _text.Length && char.IsAsciiDigit(_text[_position]))
                {
                    _position++;
                }

                if (!long.TryParse(_text.AsSpan(start, _position - start), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                {
                    throw new PoFormatException("复数表达式里的整数超出范围。");
                }

                return _ => value;
            }

            throw new PoFormatException("复数表达式里有不认识的记号：" + _text[_position..]);
        }

        /// <summary>跳过空白后，试着吃掉一个字符。</summary>
        private bool TryRead(char expected)
        {
            SkipSpace();
            if (_position < _text.Length && _text[_position] == expected)
            {
                _position++;
                return true;
            }

            return false;
        }

        /// <summary>跳过空白后，试着吃掉两个字符的运算符。</summary>
        private bool TryRead(char first, char second)
        {
            SkipSpace();
            if (_position + 1 < _text.Length && _text[_position] == first && _text[_position + 1] == second)
            {
                _position += 2;
                return true;
            }

            return false;
        }

        /// <summary>跳过空白。</summary>
        private void SkipSpace()
        {
            while (_position < _text.Length && char.IsWhiteSpace(_text[_position]))
            {
                _position++;
            }
        }
    }
}
