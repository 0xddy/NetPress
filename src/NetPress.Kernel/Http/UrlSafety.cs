namespace NetPress.Kernel.Http;

/// <summary>站内重定向与内容链接的统一安全校验。</summary>
public static class UrlSafety
{
    /// <summary>只接受站内相对路径：拒绝控制字符、反斜杠、协议相对 <c>//</c> 与非根路径。</summary>
    /// <param name="value">候选地址。</param>
    /// <returns>合法的原始地址；不合法为 <see langword="null"/>。</returns>
    public static string? TryLocal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (value[0] != '/' || HasControlOrBackslash(value))
        {
            return null;
        }

        if (value.Length > 1 && value[1] == '/')
        {
            return null;
        }

        return Uri.TryCreate(value, UriKind.Relative, out _) ? value : null;
    }

    /// <summary>是否为安全的站内路径。</summary>
    /// <param name="value">候选地址。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsLocal(string? value) => TryLocal(value) is not null;

    /// <summary>
    /// 校验可渲染链接：拒绝控制字符、反斜杠前缀与协议相对 <c>//</c>；允许站内路径、页内锚点与查询串，
    /// 绝对地址仅允许 <c>http</c>/<c>https</c>（以及可选的 <c>mailto</c>/<c>tel</c>）。
    /// </summary>
    /// <param name="value">候选地址。</param>
    /// <param name="allowRelative">是否允许以 <c>/</c>、<c>#</c>、<c>?</c> 开头的相对地址。</param>
    /// <param name="allowMailtoTel">是否允许 <c>mailto:</c> 与 <c>tel:</c>。</param>
    /// <returns>规范后的地址（保留原写法，已去掉首尾空白）；不合法为 <see langword="null"/>。</returns>
    public static string? TrySafeLink(string? value, bool allowRelative = true, bool allowMailtoTel = true)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || HasControl(trimmed))
        {
            return null;
        }

        if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("/\\", StringComparison.Ordinal) || trimmed.StartsWith('\\'))
        {
            return null;
        }

        if (trimmed[0] == '/')
        {
            return allowRelative && TryLocal(trimmed) is not null ? trimmed : null;
        }

        if (trimmed[0] is '#' or '?')
        {
            return allowRelative ? trimmed : null;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute))
        {
            if (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps)
            {
                return trimmed;
            }

            if (allowMailtoTel && (absolute.Scheme == Uri.UriSchemeMailto || string.Equals(absolute.Scheme, "tel", StringComparison.OrdinalIgnoreCase)))
            {
                return trimmed;
            }

            return null;
        }

        if (!allowRelative || trimmed.Contains(':', StringComparison.Ordinal) || trimmed.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        return Uri.TryCreate(trimmed, UriKind.Relative, out _) ? trimmed : null;
    }

    private static bool HasControlOrBackslash(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsControl(ch) || ch == '\\')
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasControl(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                return true;
            }
        }

        return false;
    }
}
