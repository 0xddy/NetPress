using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Plugins.AntiSpam.Engine;

/// <summary>从评论中提取的单条链接特征。</summary>
internal sealed class ExtractedLink
{
    public string RawUrl { get; init; } = "";
    public string Host { get; init; } = "";
    public string PathAndQuery { get; init; } = "";
    public bool IsInternal { get; init; }
    public bool IsIpHost { get; init; }
    public bool IsShortener { get; init; }
    public bool IsHighRiskTld { get; init; }
    public bool HasAnchorMismatch { get; init; }
}

/// <summary>评论文本三视图与结构化预处理结果。</summary>
internal sealed class CanonicalComment
{
    public string RawBody { get; init; } = "";
    public string PlainText { get; init; } = "";
    public string NormalizedLower { get; init; } = "";
    public string CanonicalText { get; init; } = "";
    public string BodyHash { get; init; } = "";
    public string Excerpt { get; init; } = "";

    public List<ExtractedLink> Links { get; init; } = [];
    public string[] ExternalDomains { get; init; } = [];
    public string AuthorUrlHost { get; init; } = "";
    public bool AuthorUrlIsPromo { get; init; }
    public bool AuthorNameHasUrl { get; init; }

    public bool HasBbCode { get; init; }
    public bool HasHiddenOrDangerousHtml { get; init; }
    public int SuspiciousZeroWidthCount { get; init; }
    public int FullwidthAsciiCount { get; init; }
    public bool HasHomoglyphMix { get; init; }
    public bool HasExcessiveRepetition { get; init; }
    public bool HasAllCapsShouting { get; init; }

    public int CjkCharCount { get; init; }
    public int LatinWordCount { get; init; }
    public int NonLinkEffectiveUnits { get; init; }
    public double LinkCharRatio { get; init; }
}

/// <summary>
/// 评论预处理与反混淆管线：
/// 先区分代码块/转义文本与真实 HTML 标记，再做 NFKC 归一化、定向零宽与同形字检测及有界链接提取。
/// </summary>
internal static partial class AntiSpamCanonicalizer
{
    private const int MaxExtractedLinks = 32;
    private const int MinFingerprintLength = 12;

    /// <summary>分析一条评论，生成供五大维度共用的结构化特征视图。</summary>
    public static CanonicalComment Analyze(
        string rawBody,
        string authorName,
        string? authorUrl,
        string? siteHost,
        bool bodyAlreadySanitized)
    {
        var raw = rawBody ?? string.Empty;
        var normalizedSiteHost = AntiSpamLexicon.NormalizeHost(siteHost);

        // 1. 剥离 <code>/<pre> 代码块用于标记与 BBCode 检测，防止技术教程代码被误判为攻击或群发机。
        var nonCodeRaw = CodeBlockRegex().Replace(raw, " ");

        var hasBbCode = BbCodeRegex().IsMatch(nonCodeRaw);
        var hasHiddenOrDangerousHtml = !bodyAlreadySanitized && DetectHiddenOrDangerousHtml(nonCodeRaw);

        // 2. 提取显式 HTML 链接、BBCode 链接与裸链（有界上限，不访问外部网络）。
        var links = ExtractLinks(nonCodeRaw, normalizedSiteHost);
        var externalDomains = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in links)
        {
            if (!link.IsInternal && link.Host.Length > 0)
            {
                externalDomains.Add(link.Host);
            }
        }

        // 3. 解析作者网址与作者名特征。
        var authorUrlHost = "";
        var authorUrlIsPromo = false;
        if (!string.IsNullOrWhiteSpace(authorUrl) && TryParseHttpUri(authorUrl.Trim(), out var parsedAuthorUri))
        {
            authorUrlHost = AntiSpamLexicon.NormalizeHost(parsedAuthorUri.Host);
            var isInternalAuthorUrl = IsSameSiteHost(authorUrlHost, normalizedSiteHost);
            if (!isInternalAuthorUrl && authorUrlHost.Length > 0)
            {
                externalDomains.Add(authorUrlHost);
            }

            var pq = parsedAuthorUri.PathAndQuery;
            authorUrlIsPromo = !isInternalAuthorUrl && (
                pq.Length > 80
                || pq.Contains("utm_", StringComparison.OrdinalIgnoreCase)
                || pq.Contains("ref=", StringComparison.OrdinalIgnoreCase)
                || pq.Contains("aff=", StringComparison.OrdinalIgnoreCase)
                || pq.Contains("affiliate", StringComparison.OrdinalIgnoreCase));
        }

        var normalizedAuthorName = (authorName ?? string.Empty).Normalize(NormalizationForm.FormKC);
        var authorNameHasUrl = BareUrlOrDomainRegex().IsMatch(normalizedAuthorName);

        // 4. 去除 HTML 标签与 BBCode 标记得到可读纯文本，再进行 NFKC 归一化与定向零宽/全角 ASCII 检测。
        var stripped = HtmlTagRegex().Replace(raw, " ");
        stripped = BbCodeTagOnlyRegex().Replace(stripped, " ");
        var plainDecoded = WebUtility.HtmlDecode(stripped);
        var suspiciousZeroWidth = CountSuspiciousInvisibleChars(plainDecoded);
        var fullwidthAscii = CountFullwidthAscii(plainDecoded);
        var cleanedPlain = StripInvisibleChars(plainDecoded);
        var normalized = cleanedPlain.Normalize(NormalizationForm.FormKC);
        var normalizedLower = normalized.ToLowerInvariant();
        var hasHomoglyphMix = DetectHomoglyphMixing(normalized);

        // 对 NFKC 折叠后的文本补抽裸链，防止全角 ｈｔｔｐｓ：／／ 绕过外链提取。
        if (fullwidthAscii > 0 || suspiciousZeroWidth > 0)
        {
            ExtractBareLinksInto(normalized, normalizedSiteHost, links);
            foreach (var link in links)
            {
                if (!link.IsInternal && link.Host.Length > 0)
                {
                    externalDomains.Add(link.Host);
                }
            }
        }

        // 5. 计算去链接后的有效语言单位与链接占比。
        var withoutUrls = AnyUrlTextRegex().Replace(normalized, " ");
        var (cjkCount, latinWords) = CountEffectiveUnits(withoutUrls);
        var nonLinkUnits = cjkCount + latinWords;
        var totalUrlChars = links.Sum(static l => l.RawUrl.Length);
        var totalVisibleChars = Math.Max(1, normalized.Count(static c => !char.IsWhiteSpace(c)));
        var linkRatio = Math.Clamp((double)totalUrlChars / totalVisibleChars, 0d, 1d);

        // 6. 计算重复刷屏与全大写喊叫特征。
        var hasRepetition = DetectExcessiveRepetition(normalizedLower);
        var hasAllCaps = DetectAllCapsShouting(withoutUrls);

        // 7. 构建用于跨文章查重的规范化指纹（短于 12 字符不参与去重以免误伤“谢谢”“赞”）。
        var canonical = CollapseWhitespace(normalizedLower);
        var bodyHash = canonical.Length >= MinFingerprintLength ? AntiSpamLexicon.Sha256Hex(canonical) : "";
        var excerpt = BuildExcerpt(cleanedPlain, 240);

        return new CanonicalComment
        {
            RawBody = raw,
            PlainText = cleanedPlain.Trim(),
            NormalizedLower = normalizedLower,
            CanonicalText = canonical,
            BodyHash = bodyHash,
            Excerpt = excerpt,
            Links = links,
            ExternalDomains = [.. externalDomains],
            AuthorUrlHost = authorUrlHost,
            AuthorUrlIsPromo = authorUrlIsPromo,
            AuthorNameHasUrl = authorNameHasUrl,
            HasBbCode = hasBbCode,
            HasHiddenOrDangerousHtml = hasHiddenOrDangerousHtml,
            SuspiciousZeroWidthCount = suspiciousZeroWidth,
            FullwidthAsciiCount = fullwidthAscii,
            HasHomoglyphMix = hasHomoglyphMix,
            HasExcessiveRepetition = hasRepetition,
            HasAllCapsShouting = hasAllCaps,
            CjkCharCount = cjkCount,
            LatinWordCount = latinWords,
            NonLinkEffectiveUnits = nonLinkUnits,
            LinkCharRatio = linkRatio,
        };
    }

    private static bool DetectHiddenOrDangerousHtml(string nonCodeRaw)
    {
        if (DangerousTagRegex().IsMatch(nonCodeRaw))
        {
            return true;
        }

        if (HiddenStyleAttrRegex().IsMatch(nonCodeRaw))
        {
            return true;
        }

        foreach (Match comment in HtmlCommentRegex().Matches(nonCodeRaw))
        {
            var inner = comment.Value;
            if (inner.Contains("http://", StringComparison.OrdinalIgnoreCase)
                || inner.Contains("https://", StringComparison.OrdinalIgnoreCase)
                || inner.Contains("<a ", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static List<ExtractedLink> ExtractLinks(string nonCodeRaw, string normalizedSiteHost)
    {
        var results = new List<ExtractedLink>();
        var seenRaw = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string rawUrl, string? anchorText)
        {
            if (results.Count >= MaxExtractedLinks)
            {
                return;
            }

            var trimmed = rawUrl.Trim().TrimEnd('.', ',', ';', ')', ']', '}', '>', '。', '，', '；', '！', '？', '"', '\'');
            if (trimmed.Length == 0 || !TryParseHttpUri(trimmed, out var uri))
            {
                return;
            }

            if (!seenRaw.Add(uri.AbsoluteUri))
            {
                return;
            }

            var host = AntiSpamLexicon.NormalizeHost(uri.Host);
            if (host.Length == 0)
            {
                return;
            }

            var isInternal = IsSameSiteHost(host, normalizedSiteHost);
            var isIp = IPAddress.TryParse(uri.Host.Trim('[', ']'), out _);
            var tld = AntiSpamLexicon.ExtractTld(host);
            var mismatch = false;

            if (!string.IsNullOrWhiteSpace(anchorText))
            {
                var cleanAnchor = HtmlTagRegex().Replace(WebUtility.HtmlDecode(anchorText), "").Trim();
                if (LooksLikeStandaloneUrl(cleanAnchor, out var anchorUri))
                {
                    var anchorHost = AntiSpamLexicon.NormalizeHost(anchorUri.Host);
                    if (anchorHost.Length > 0
                        && !string.Equals(anchorHost, host, StringComparison.Ordinal)
                        && !AntiSpamLexicon.DomainMatches(host, anchorHost)
                        && !AntiSpamLexicon.DomainMatches(anchorHost, host))
                    {
                        mismatch = true;
                    }
                }
            }

            results.Add(new ExtractedLink
            {
                RawUrl = trimmed,
                Host = host,
                PathAndQuery = uri.PathAndQuery,
                IsInternal = isInternal,
                IsIpHost = isIp,
                IsShortener = AntiSpamLexicon.UrlShortenerDomains.Contains(host),
                IsHighRiskTld = tld.Length > 0 && AntiSpamLexicon.HighRiskTlds.Contains(tld),
                HasAnchorMismatch = mismatch,
            });
        }

        foreach (Match match in AnchorTagRegex().Matches(nonCodeRaw))
        {
            TryAdd(match.Groups["href"].Value, match.Groups["text"].Value);
        }

        foreach (Match match in BbCodeLinkRegex().Matches(nonCodeRaw))
        {
            TryAdd(match.Groups["url"].Value, match.Groups["text"].Value);
        }

        var plainForBare = HtmlTagRegex().Replace(nonCodeRaw, " ");
        foreach (Match match in BareUrlRegex().Matches(plainForBare))
        {
            TryAdd(match.Value, null);
        }

        return results;
    }

    private static void ExtractBareLinksInto(string normalizedText, string normalizedSiteHost, List<ExtractedLink> target)
    {
        var seen = target.Select(static l => l.RawUrl).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in BareUrlRegex().Matches(normalizedText))
        {
            if (target.Count >= MaxExtractedLinks)
            {
                break;
            }

            var trimmed = match.Value.Trim().TrimEnd('.', ',', ';', ')', ']', '}', '>', '。', '，', '；', '！', '？', '"', '\'');
            if (trimmed.Length == 0 || !TryParseHttpUri(trimmed, out var uri) || !seen.Add(trimmed))
            {
                continue;
            }

            var host = AntiSpamLexicon.NormalizeHost(uri.Host);
            if (host.Length == 0)
            {
                continue;
            }

            var isInternal = IsSameSiteHost(host, normalizedSiteHost);
            var isIp = IPAddress.TryParse(uri.Host.Trim('[', ']'), out _);
            var tld = AntiSpamLexicon.ExtractTld(host);
            target.Add(new ExtractedLink
            {
                RawUrl = trimmed,
                Host = host,
                PathAndQuery = uri.PathAndQuery,
                IsInternal = isInternal,
                IsIpHost = isIp,
                IsShortener = AntiSpamLexicon.UrlShortenerDomains.Contains(host),
                IsHighRiskTld = tld.Length > 0 && AntiSpamLexicon.HighRiskTlds.Contains(tld),
                HasAnchorMismatch = false,
            });
        }
    }

    /// <summary>统计全角拉丁字母与全角数字个数（正常中文只用全角标点，不会用全角字母拼网址或微信号）。</summary>
    private static int CountFullwidthAscii(string text)
    {
        var count = 0;
        foreach (var c in text)
        {
            if (c is (>= '\uFF10' and <= '\uFF19') or (>= '\uFF21' and <= '\uFF3A') or (>= '\uFF41' and <= '\uFF5A'))
            {
                count++;
            }
        }

        return count;
    }

    private static bool TryParseHttpUri(string candidate, out Uri uri)
    {
        var input = candidate;
        if (input.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            input = "http://" + input;
        }

        if (Uri.TryCreate(input, UriKind.Absolute, out var parsed)
            && (parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            && parsed.Host.Contains('.', StringComparison.Ordinal))
        {
            uri = parsed;
            return true;
        }

        uri = null!;
        return false;
    }

    private static bool LooksLikeStandaloneUrl(string text, out Uri uri)
    {
        if (text.Length is < 4 or > 300 || text.Any(char.IsWhiteSpace))
        {
            uri = null!;
            return false;
        }

        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return TryParseHttpUri(text, out uri);
        }

        if (StandaloneDomainLikeRegex().IsMatch(text))
        {
            return TryParseHttpUri("http://" + text, out uri);
        }

        uri = null!;
        return false;
    }

    private static bool IsSameSiteHost(string host, string normalizedSiteHost) =>
        normalizedSiteHost.Length > 0 && string.Equals(host, normalizedSiteHost, StringComparison.Ordinal);

    /// <summary>
    /// 统计异常零宽/双向控制字符：排除正常 Emoji ZWJ 序列，仅计嵌入在文字/数字/域名中间的干扰符。
    /// </summary>
    private static int CountSuspiciousInvisibleChars(string text)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\u200D')
            {
                // 正常家庭/职业 Emoji 常在高低代理对或变体选择符之间使用 ZWJ，直接跳过。
                var prevEmoji = i > 0 && (char.IsSurrogate(text[i - 1]) || text[i - 1] is '\uFE0F' or '\uFE0E');
                var nextEmoji = i + 1 < text.Length && char.IsSurrogate(text[i + 1]);
                if (prevEmoji || nextEmoji)
                {
                    continue;
                }
            }

            if (IsInvisibleObfuscationChar(c))
            {
                var prevWord = i > 0 && char.IsLetterOrDigit(text[i - 1]);
                var nextWord = i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]);
                if (prevWord || nextWord)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static bool IsInvisibleObfuscationChar(char c) =>
        c is '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F'
            or '\u202A' or '\u202B' or '\u202C' or '\u202D' or '\u202E'
            or '\u2060' or '\u2066' or '\u2067' or '\u2068' or '\u2069'
            or '\uFEFF' or '\u00AD';

    private static string StripInvisibleChars(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (!IsInvisibleObfuscationChar(c))
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>检测同一连续词内混杂拉丁字母与西里尔/希腊同形字（典型绕过过滤手法）。</summary>
    private static bool DetectHomoglyphMixing(string text)
    {
        var hasLatin = false;
        var hasCyrillicOrGreek = false;
        foreach (var c in text)
        {
            if (char.IsLetter(c))
            {
                if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
                {
                    hasLatin = true;
                }
                else if (c is (>= '\u0400' and <= '\u04FF') or (>= '\u0370' and <= '\u03FF'))
                {
                    hasCyrillicOrGreek = true;
                }

                if (hasLatin && hasCyrillicOrGreek)
                {
                    return true;
                }
            }
            else
            {
                hasLatin = false;
                hasCyrillicOrGreek = false;
            }
        }

        return false;
    }

    private static (int CjkCount, int LatinWords) CountEffectiveUnits(string text)
    {
        var cjk = 0;
        var latinWords = 0;
        var inWord = false;
        foreach (var c in text)
        {
            if (c is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3400' and <= '\u4DBF') or (>= '\u3040' and <= '\u30FF') or (>= '\uAC00' and <= '\uD7AF'))
            {
                cjk++;
                inWord = false;
            }
            else if (char.IsAsciiLetterOrDigit(c))
            {
                if (!inWord)
                {
                    latinWords++;
                    inWord = true;
                }
            }
            else
            {
                inWord = false;
            }
        }

        return (cjk, latinWords);
    }

    private static bool DetectExcessiveRepetition(string lower)
    {
        if (lower.Length < 20)
        {
            return false;
        }

        // 单字符连刷 10 次以上（如 "aaaaaaaaaa" 或 "！！！！！！！！！！" 排除常见分隔线）
        var run = 1;
        for (var i = 1; i < lower.Length; i++)
        {
            if (lower[i] == lower[i - 1] && char.IsLetterOrDigit(lower[i]))
            {
                if (++run >= 10)
                {
                    return true;
                }
            }
            else
            {
                run = 1;
            }
        }

        // 同一 3~20 字符非空词元重复 5 次以上
        var tokens = lower.Split([' ', '\t', '\r', '\n', ',', '.', '!', '?', '，', '。', '！', '？'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length >= 8)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var token in tokens)
            {
                if (token.Length < 3)
                {
                    continue;
                }

                var next = counts.GetValueOrDefault(token) + 1;
                counts[token] = next;
                if (next >= 5 && next * 2 >= tokens.Length)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool DetectAllCapsShouting(string text)
    {
        var upper = 0;
        var lower = 0;
        foreach (var c in text)
        {
            if (c is >= 'A' and <= 'Z')
            {
                upper++;
            }
            else if (c is >= 'a' and <= 'z')
            {
                lower++;
            }
        }

        var total = upper + lower;
        return total >= 30 && (double)upper / total >= 0.85;
    }

    private static string CollapseWhitespace(string text) =>
        WhitespaceRegex().Replace(text.Trim(), " ");

    private static string BuildExcerpt(string text, int maxLength)
    {
        var compact = WhitespaceRegex().Replace(text.Trim(), " ");
        if (compact.Length <= maxLength)
        {
            return compact;
        }

        var cut = char.IsHighSurrogate(compact[maxLength - 1]) ? maxLength - 1 : maxLength;
        return compact[..cut];
    }

    [GeneratedRegex(@"<(?:code|pre)\b[^>]*>.*?</(?:code|pre)>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CodeBlockRegex();

    [GeneratedRegex(@"\[(?:url|link)(?:=[^\]]+)?\]|\[/(?:url|link)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BbCodeRegex();

    [GeneratedRegex(@"\[/?(?:url|link|b|i|u|color|size)(?:=[^\]]+)?\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BbCodeTagOnlyRegex();

    [GeneratedRegex(@"<\s*(?:script|iframe|object|embed|form|meta|base)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousTagRegex();

    [GeneratedRegex(@"style\s*=\s*[""'][^""']*(?:display\s*:\s*none|visibility\s*:\s*hidden|font-size\s*:\s*0(?:px|em|rem|%)?\b|opacity\s*:\s*0(?:\.0+)?\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HiddenStyleAttrRegex();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"<a\b[^>]*?\bhref\s*=\s*(?:""(?<href>[^""]+)""|'(?<href>[^']+)'|(?<href>[^\s>]+))[^>]*>(?<text>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex AnchorTagRegex();

    [GeneratedRegex(@"\[(?:url|link)=(?<url>[^\]]+)\](?<text>.*?)\[/(?:url|link)\]", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex BbCodeLinkRegex();

    [GeneratedRegex(@"(?:https?://|www\.)[^\s<>""'\[\]\u4E00-\u9FFF]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareUrlRegex();

    [GeneratedRegex(@"(?:https?://|www\.)[^\s<>""'\[\]]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyUrlTextRegex();

    [GeneratedRegex(@"(?:https?://|www\.|[a-z0-9\-]{2,}\.(?:com|net|org|cn|io|co|top|xyz|shop|vip|cc|me|info|biz)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareUrlOrDomainRegex();

    [GeneratedRegex(@"^[a-z0-9\-]+(?:\.[a-z0-9\-]+)+(?:/[^\s]*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneDomainLikeRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
