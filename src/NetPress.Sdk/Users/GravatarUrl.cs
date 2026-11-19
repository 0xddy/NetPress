using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NetPress.Settings;

namespace NetPress.Users;

/// <summary>按讨论设置为没有站内头像的用户生成 Gravatar 地址。</summary>
public static partial class GravatarUrl
{
    /// <summary>是否为支持的最高头像分级。</summary>
    public static bool IsRating(string? value) => value is "G" or "PG" or "R" or "X";

    /// <summary>是否为支持的默认头像。</summary>
    public static bool IsDefault(string? value) =>
        value is "mystery" or "blank" or "gravatar_default" or "identicon" or "wavatar" or "monsterid" or "retro" or "robohash" or "initials" or "color";

    /// <summary>按 WordPress 的 PHP 邮箱规范化规则计算 SHA-256；无邮箱时返回空串。</summary>
    public static string EmailHash(string? email)
    {
        if (email is null or "" or "0")
            return "";
        var value = email.Trim(' ', '\t', '\n', '\r', '\0', '\v');
        var lower = string.Create(value.Length, value, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
                span[index] = source[index] is >= 'A' and <= 'Z' ? (char)(source[index] + ('a' - 'A')) : source[index];
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lower)));
    }

    /// <summary>生成头像地址。预览默认样式时可以强制使用占位图。</summary>
    public static string Create(string hash, string? name, long size, DiscussionSettings settings, bool forceDefault = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var fallback = IsDefault(settings.AvatarDefault) ? settings.AvatarDefault : "mystery";
        var rating = IsRating(settings.AvatarRating) ? settings.AvatarRating.ToLowerInvariant() : "g";
        var url = "https://secure.gravatar.com/avatar/" + hash + "?s=" + size.ToString(CultureInfo.InvariantCulture);
        if (fallback != "gravatar_default")
            url += "&d=" + (fallback == "mystery" ? "mm" : fallback);
        if (forceDefault)
            url += "&f=y";
        url += "&r=" + rating;
        if (fallback == "initials" && !string.IsNullOrWhiteSpace(name))
            url += "&initials=" + Uri.EscapeDataString(Initials(name.Trim()));
        return url;
    }

    private static string Initials(string name)
    {
        var first = StringInfo.GetNextTextElement(name);
        var lastSpace = name.LastIndexOf(' ');
        return lastSpace >= 0 && !CjkName().IsMatch(name)
            ? first + StringInfo.GetNextTextElement(name, lastSpace + 1)
            : first + StringInfo.GetNextTextElement(name, first.Length);
    }

    [GeneratedRegex(@"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsHangulSyllables}]", RegexOptions.CultureInvariant)]
    private static partial Regex CjkName();
}
