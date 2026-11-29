using System.Text;
using System.Text.RegularExpressions;
using NetPress.Search;

namespace NetPress.Contents.Search;

/// <summary>
/// 零外部词库依赖的多语种搜索分词器：
/// <list type="bullet">
///   <item>全角/兼容字符经 Unicode NFKC 规范化并小写折叠；</item>
///   <item>拉丁/数字/西里尔等非 CJK 文字保留整词词元，适合英文、数字、版本号与代码标识；</item>
///   <item>中日韩（CJK）连续文本输出有序二元切片（Bigram）保证短语与多字精确召回，并在建索引时附带去重单字以支持单字检索；</item>
///   <item>提供数据库倒排索引编码（<c>k&lt;词&gt;</c> / <c>qq&lt;单字&gt;</c>），统一满足 SQLite FTS5、PostgreSQL <c>simple</c> 与 MySQL 8.4 InnoDB <c>FULLTEXT</c> 最小词长与停用词免疫。</item>
/// </list>
/// </summary>
public sealed partial class MultilingualSearchTokenizer : ISearchTokenizer
{
    private const int MaxQueryLength = 512;
    private const int MaxQueryTerms = 12;
    private const int MaxTokenLength = 64;

    private static readonly HashSet<string> EnglishStopWords = new(
        "about,an,are,as,at,be,by,com,for,from,how,in,is,it,of,on,or,that,the,this,to,was,what,when,where,who,will,with,www".Split(','),
        StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex("-?\"[^\"]*(\"|$)|[^\\t \",]+", RegexOptions.CultureInvariant)]
    private static partial Regex QueryTermRegex();

    /// <inheritdoc />
    public string Version => "multilingual-v1";

    /// <inheritdoc />
    public IReadOnlyList<string> TokenizeForIndex(string? text) => TokenizeCore(text, includeSingleCjkFallback: true);

    /// <inheritdoc />
    public IReadOnlyList<string> TokenizeForQuery(string? text) => TokenizeCore(text, includeSingleCjkFallback: false);

    /// <inheritdoc />
    public IReadOnlyList<string> Tokenize(string? text, SearchTokenizeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Mode == SearchTokenizeMode.Query
            ? TokenizeCore(text, includeSingleCjkFallback: false)
            : TokenizeCore(text, includeSingleCjkFallback: true);
    }

    /// <inheritdoc />
    public SearchParsedQuery ParseQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return SearchParsedQuery.Empty;
        }

        var normalized = query.ReplaceLineEndings(" ").Trim();
        if (normalized.Length > MaxQueryLength)
        {
            normalized = normalized[..MaxQueryLength];
        }

        var matches = QueryTermRegex().Matches(normalized);
        var terms = new List<SearchQueryTerm>(Math.Min(matches.Count, MaxQueryTerms));
        var fallbackAll = new List<SearchQueryTerm>(Math.Min(matches.Count, MaxQueryTerms));

        foreach (Match match in matches)
        {
            if (terms.Count >= MaxQueryTerms)
            {
                break;
            }

            var raw = match.Value.Trim();
            if (raw.Length == 0)
            {
                continue;
            }

            var excluded = false;
            var phrase = false;

            if (raw.StartsWith("-\"", StringComparison.Ordinal))
            {
                excluded = true;
                phrase = true;
                raw = raw[2..].TrimEnd('"').Trim();
            }
            else if (raw.StartsWith('"'))
            {
                phrase = true;
                raw = raw.Trim('"').Trim();
            }
            else if (raw.StartsWith('-') && raw.Length > 1)
            {
                excluded = true;
                raw = raw[1..].Trim('\'', '"', ' ');
            }
            else
            {
                raw = raw.Trim('\'', '"', ' ');
            }

            if (raw.Length == 0 || raw.All(static ch => ch == '-'))
            {
                continue;
            }

            var candidate = new SearchQueryTerm(raw, phrase, excluded);
            if (fallbackAll.Count < MaxQueryTerms)
            {
                fallbackAll.Add(candidate);
            }

            // 单独搜索停用词时由 fallbackAll 保底；多词查询忽略英文虚词以提升召回与排序精度。
            if (!phrase && !excluded && EnglishStopWords.Contains(raw))
            {
                continue;
            }

            terms.Add(candidate);
        }

        if (terms.Count == 0 && fallbackAll.Count > 0)
        {
            terms.AddRange(fallbackAll);
        }

        return terms.Count == 0 ? SearchParsedQuery.Empty : new SearchParsedQuery(terms);
    }

    /// <summary>将标准词元编码为跨三库安全词元（纯字母数字、长度恒 ≥ 3、免疫 MySQL 停用词与最小词长）。</summary>
    /// <param name="token">分词器产出的单个词元。</param>
    /// <returns>适合写入三库倒排索引的词元；无效词元返回空串。</returns>
    internal static string EncodeDatabaseToken(string token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return "";
        }

        var cleaned = StripNonWordCharacters(token);
        if (cleaned.Length == 0)
        {
            return "";
        }

        if (cleaned.Length > MaxTokenLength)
        {
            cleaned = cleaned[..MaxTokenLength];
        }

        return cleaned.Length == 1 ? "qq" + cleaned : "k" + cleaned;
    }

    /// <summary>将原始文本切分并编码为以空格分隔的数据库倒排索引串（主词元在前保证短语邻接，去重单字在后支持单字召回）。</summary>
    internal static string EncodeForDatabaseIndex(ISearchTokenizer tokenizer, string? text, string? locale = null, string? field = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        if (tokenizer is MultilingualSearchTokenizer)
        {
            return EncodeNativeForDatabase(text);
        }

        var tokens = tokenizer.Tokenize(text, new SearchTokenizeContext(locale, field, SearchTokenizeMode.Index));
        if (tokens.Count == 0)
        {
            return "";
        }

        var sb = new StringBuilder(tokens.Count * 6);
        foreach (var token in tokens)
        {
            var encoded = EncodeDatabaseToken(token);
            if (encoded.Length == 0)
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(encoded);
        }

        return sb.ToString();
    }

    private static string EncodeNativeForDatabase(string text)
    {
        var normalized = NormalizeText(text);
        var ordered = new List<string>();
        HashSet<char>? cjkUnigrams = null;
        ExtractRuns(normalized, ordered, includeSingleCjkFallback: true, ref cjkUnigrams);

        if (ordered.Count == 0 && (cjkUnigrams is null || cjkUnigrams.Count == 0))
        {
            return "";
        }

        var sb = new StringBuilder((ordered.Count + (cjkUnigrams?.Count ?? 0)) * 5);
        foreach (var token in ordered)
        {
            var encoded = EncodeDatabaseToken(token);
            if (encoded.Length == 0)
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(encoded);
        }

        if (cjkUnigrams is not null)
        {
            foreach (var ch in cjkUnigrams)
            {
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }

                sb.Append("qq").Append(ch);
            }
        }

        return sb.ToString();
    }

    private static List<string> TokenizeCore(string? text, bool includeSingleCjkFallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var normalized = NormalizeText(text);
        var ordered = new List<string>();
        HashSet<char>? cjkUnigrams = null;
        ExtractRuns(normalized, ordered, includeSingleCjkFallback, ref cjkUnigrams);

        if (cjkUnigrams is not null)
        {
            foreach (var ch in cjkUnigrams)
            {
                ordered.Add(ch.ToString());
            }
        }

        return ordered;
    }

    private static string NormalizeText(string text) =>
        text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();

    private static void ExtractRuns(string normalized, List<string> ordered, bool includeSingleCjkFallback, ref HashSet<char>? cjkUnigrams)
    {
        var length = normalized.Length;
        var index = 0;

        while (index < length)
        {
            var ch = normalized[index];
            if (IsCjk(ch))
            {
                var start = index;
                while (index < length && IsCjk(normalized[index]))
                {
                    index++;
                }

                var runLen = index - start;
                if (runLen == 1)
                {
                    ordered.Add(normalized.Substring(start, 1));
                }
                else
                {
                    for (var i = start; i < index - 1; i++)
                    {
                        ordered.Add(normalized.Substring(i, 2));
                    }

                    if (includeSingleCjkFallback)
                    {
                        cjkUnigrams ??= [];
                        for (var i = start; i < index; i++)
                        {
                            cjkUnigrams.Add(normalized[i]);
                        }
                    }
                }
            }
            else if (IsWordChar(ch))
            {
                var start = index;
                while (index < length && IsWordChar(normalized[index]) && !IsCjk(normalized[index]))
                {
                    index++;
                }

                var token = normalized[start..index];
                if (token.Length > MaxTokenLength)
                {
                    token = token[..MaxTokenLength];
                }

                ordered.Add(token);
            }
            else
            {
                index++;
            }
        }
    }

    private static string StripNonWordCharacters(string token)
    {
        var normalized = NormalizeText(token);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (IsWordChar(ch) || IsCjk(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    internal static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch);

    internal static bool IsCjk(char ch) =>
        ch is (>= '\u4E00' and <= '\u9FFF')   // CJK Unified Ideographs
            or (>= '\u3400' and <= '\u4DBF')  // CJK Extension A
            or (>= '\uF900' and <= '\uFAFF')  // CJK Compatibility Ideographs
            or (>= '\u3040' and <= '\u309F')  // Hiragana
            or (>= '\u30A0' and <= '\u30FF')  // Katakana
            or (>= '\uAC00' and <= '\uD7AF'); // Hangul Syllables
}
