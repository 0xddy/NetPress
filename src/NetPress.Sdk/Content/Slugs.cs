namespace NetPress.Contents;

/// <summary>slug 的通用规则：内容、术语、用户都用它。</summary>
public static class Slugs
{
    /// <summary>最大长度。</summary>
    public const int MaxLength = 200;

    /// <summary>slug 是否合法：非空、不含空白与斜杠、不含 <c>?</c>、<c>#</c>、<c>%</c>、不超过最大长度。</summary>
    /// <param name="slug">slug。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    public static bool IsValid(string? slug)
    {
        if (string.IsNullOrEmpty(slug) || slug.Length > MaxLength)
        {
            return false;
        }

        foreach (var c in slug)
        {
            if (char.IsWhiteSpace(c) || c is '/' or '\\' or '?' or '#' or '%')
            {
                return false;
            }
        }

        return true;
    }
}
