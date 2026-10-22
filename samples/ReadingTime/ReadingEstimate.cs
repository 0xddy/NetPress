using System.Net;
using System.Text;

namespace NetPress.Samples.ReadingTime;

/// <summary>阅读时间的估算：中日韩按字算（每分钟 300 字），其余按词算（每分钟 200 词），至少 1 分钟。</summary>
internal static class ReadingEstimate
{
    /// <summary>每分钟多少个中日韩字。</summary>
    public const int CharactersPerMinute = 300;

    /// <summary>每分钟多少个西文词。</summary>
    public const int WordsPerMinute = 200;

    /// <summary>估算分钟数。</summary>
    /// <param name="input">正文：<see cref="Html"/>、字符串或任何能转成字符串的值。</param>
    /// <returns>分钟数，至少 1。</returns>
    public static int Minutes(object? input)
    {
        var text = input switch
        {
            null => "",
            Html html => StripTags(html.Value),
            string plain => StripTags(plain),
            var other => StripTags(other.ToString() ?? ""),
        };

        var (characters, words) = Count(text);
        return Math.Max(1, (int)Math.Ceiling((characters / (double)CharactersPerMinute) + (words / (double)WordsPerMinute)));
    }

    /// <summary>数中日韩字与西文词。</summary>
    /// <param name="text">纯文本。</param>
    /// <returns>字数与词数。</returns>
    private static (int Characters, int Words) Count(string text)
    {
        var characters = 0;
        var words = 0;
        var inWord = false;
        foreach (var c in text)
        {
            if (c is >= '一' and <= '鿿' or >= '぀' and <= 'ヿ' or >= '가' and <= '힯')
            {
                characters++;
                inWord = false;
            }
            else if (char.IsLetterOrDigit(c))
            {
                if (!inWord)
                {
                    words++;
                    inWord = true;
                }
            }
            else
            {
                inWord = false;
            }
        }

        return (characters, words);
    }

    /// <summary>去掉标签并解码实体；标签位置算一个空格，免得前后两个词被拼到一起。</summary>
    /// <param name="html">HTML 或纯文本。</param>
    /// <returns>纯文本。</returns>
    private static string StripTags(string html)
    {
        if (!html.Contains('<', StringComparison.Ordinal))
        {
            return WebUtility.HtmlDecode(html);
        }

        var builder = new StringBuilder(html.Length);
        var inTag = false;
        foreach (var c in html)
        {
            if (c == '<')
            {
                inTag = true;
                builder.Append(' ');
            }
            else if (c == '>')
            {
                inTag = false;
            }
            else if (!inTag)
            {
                builder.Append(c);
            }
        }

        return WebUtility.HtmlDecode(builder.ToString());
    }
}
