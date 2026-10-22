using System.Globalization;
using System.Text;

namespace NetPress.Contents;

/// <summary>
/// 默认 slug 生成：小写，去掉变音符号，字母、数字（含中文等任何 Unicode 字母）保留，其余折成连字符。
/// 中文标题默认保留中文（URL 里编码），拼音或 ID 的做法换一个 <see cref="ISlugGenerator"/> 实现即可。
/// </summary>
public sealed class DefaultSlugGenerator : ISlugGenerator
{
    /// <summary>slug 最大长度。</summary>
    public const int MaxLength = 200;

    /// <inheritdoc />
    public string Generate(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        var builder = new StringBuilder(title.Length);
        var pendingDash = false;
        foreach (var c in title.Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                if (pendingDash && builder.Length > 0)
                {
                    builder.Append('-');
                }

                pendingDash = false;
                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                pendingDash = true;
            }

            if (builder.Length >= MaxLength)
            {
                break;
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>slug 是否合法：非空、不含空白与斜杠、不超过最大长度。</summary>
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
