using NetPress.Search;

namespace NetPress.Contents.Search;

/// <summary>从纯文本正文/摘要中围绕首个正向命中词提取紧凑、安全的纯文本摘要片段。</summary>
internal static class SearchSnippetBuilder
{
    private const int DefaultMaxLength = 180;
    private const int LeadingContext = 56;

    /// <summary>生成命中摘要片段；无纯文本时返回 <see langword="null"/>。</summary>
    public static string? Build(string? plainText, SearchParsedQuery parsed, int maxLength = DefaultMaxLength)
    {
        if (string.IsNullOrWhiteSpace(plainText))
        {
            return null;
        }

        var text = plainText.Trim();
        if (text.Length <= maxLength)
        {
            return text;
        }

        var matchIndex = -1;
        foreach (var term in parsed.Positive)
        {
            if (string.IsNullOrWhiteSpace(term.Text))
            {
                continue;
            }

            var idx = text.IndexOf(term.Text, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0 && (matchIndex < 0 || idx < matchIndex))
            {
                matchIndex = idx;
            }
        }

        var start = matchIndex <= LeadingContext ? 0 : matchIndex - LeadingContext;
        if (start > 0)
        {
            // 对英文尽量对齐到词边界，避免把单词从中间劈开。
            var boundary = text.IndexOf(' ', start, Math.Min(16, text.Length - start));
            if (boundary > start && boundary < matchIndex)
            {
                start = boundary + 1;
            }
        }

        var length = Math.Min(maxLength, text.Length - start);
        var end = start + length;
        if (end < text.Length)
        {
            var lastSpace = text.LastIndexOf(' ', end - 1, Math.Min(20, length));
            if (lastSpace > start + (maxLength / 2))
            {
                end = lastSpace;
            }
        }

        var core = text[start..end].Trim();
        if (core.Length == 0)
        {
            return null;
        }

        var prefix = start > 0 ? "…" : "";
        var suffix = end < text.Length ? "…" : "";
        return prefix + core + suffix;
    }
}
