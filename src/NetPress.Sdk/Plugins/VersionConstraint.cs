using System.Globalization;
using NuGet.Versioning;

namespace NetPress.Plugins;

/// <summary>
/// 清单里的版本约束。接受常见写法并翻译成 NuGet 的 <see cref="VersionRange"/>，比较交给 NuGet：
/// <list type="bullet">
/// <item><c>*</c> 或空：任意版本；</item>
/// <item><c>^1.2.3</c>：与 npm 相同，<c>[1.2.3, 2.0.0)</c>；主版本为 0 时锁次版本（<c>^0.2.3</c> → <c>[0.2.3, 0.3.0)</c>）；</item>
/// <item><c>~1.2.3</c>：锁次版本，<c>[1.2.3, 1.3.0)</c>；<c>~1</c> → <c>[1.0.0, 2.0.0)</c>；</item>
/// <item><c>1.x</c>、<c>1.2.x</c>：通配；</item>
/// <item><c>&gt;=1.0.0 &lt;2.0.0</c>：以空白分隔的比较符，取交集；</item>
/// <item><c>1.2.0</c>（不带比较符）：恰好这个版本；</item>
/// <item><c>[1.0, 2.0)</c>：NuGet 自己的区间记法，原样交给 <see cref="VersionRange.Parse(string)"/>。</item>
/// </list>
/// 预发布版本的核对规则：约束里没有写预发布标签时，<c>1.2.0-preview.3</c> 一律按 <c>1.2.0</c> 核对（上下界都是）——预览版实现的就是对应正式版的 API，
/// 所以 <c>&gt;=1.2.0</c> 接受它、<c>&lt;1.2.0</c> 拒绝它；否则开发期（MinVer 生成的 <c>0.1.0-preview.0.N</c>）没有任何插件能满足 <c>&gt;=0.1.0</c>。
/// 约束写了预发布标签就严格按 SemVer 比较。
/// </summary>
public static class VersionConstraint
{
    /// <summary>解析约束。</summary>
    /// <param name="constraint">约束文本。</param>
    /// <returns>对应的版本区间。</returns>
    /// <exception cref="FormatException">写法不被支持。</exception>
    public static VersionRange Parse(string constraint)
    {
        return TryParse(constraint, out var range) ? range : throw new FormatException($"版本约束「{constraint}」不合法。支持 *、^1.2.3、~1.2.3、1.x、>=1.0.0 <2.0.0、[1.0,2.0) 这些写法。");
    }

    /// <summary>尝试解析约束。</summary>
    /// <param name="constraint">约束文本。</param>
    /// <param name="range">解析结果。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    public static bool TryParse(string? constraint, [NotNullWhen(true)] out VersionRange? range)
    {
        range = null;
        var text = constraint?.Trim();
        if (string.IsNullOrEmpty(text) || text == "*")
        {
            range = VersionRange.All;
            return true;
        }

        if (text[0] is '[' or '(')
        {
            return VersionRange.TryParse(text, out range);
        }

        if (text.Contains("||", StringComparison.Ordinal))
        {
            return false;
        }

        NuGetVersion? min = null;
        NuGetVersion? max = null;
        var minInclusive = true;
        var maxInclusive = false;

        foreach (var token in text.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryParseComparator(token, out var lower, out var lowerInclusive, out var upper, out var upperInclusive))
            {
                return false;
            }

            if (lower is not null && (min is null || lower > min || (lower == min && !lowerInclusive)))
            {
                min = lower;
                minInclusive = lowerInclusive;
            }

            if (upper is not null && (max is null || upper < max || (upper == max && !upperInclusive)))
            {
                max = upper;
                maxInclusive = upperInclusive;
            }
        }

        if (min is not null && max is not null && (min > max || (min == max && !(minInclusive && maxInclusive))))
        {
            return false;
        }

        range = new VersionRange(min, minInclusive, max, maxInclusive);
        return true;
    }

    /// <summary>某个版本是否满足约束（预发布版本的规则见类型说明）。</summary>
    /// <param name="range">约束。</param>
    /// <param name="version">版本。</param>
    /// <returns>满足时为 <see langword="true"/>。</returns>
    public static bool Satisfies(VersionRange range, SemanticVersion version)
    {
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(version);
        var strict = range.MinVersion?.IsPrerelease == true || range.MaxVersion?.IsPrerelease == true;
        var candidate = version.IsPrerelease && !strict
            ? new NuGetVersion(version.Major, version.Minor, version.Patch)
            : ToNuGetVersion(version);
        return range.Satisfies(candidate);
    }

    /// <summary>把 <see cref="SemanticVersion"/> 转成 <see cref="NuGetVersion"/>（NuGet 的区间只比较后者）。</summary>
    /// <param name="version">语义化版本。</param>
    /// <returns>等价的 NuGet 版本。</returns>
    public static NuGetVersion ToNuGetVersion(SemanticVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version as NuGetVersion ?? new NuGetVersion(version.Major, version.Minor, version.Patch, version.ReleaseLabels, version.Metadata);
    }

    private static bool TryParseComparator(string token, out NuGetVersion? lower, out bool lowerInclusive, out NuGetVersion? upper, out bool upperInclusive)
    {
        lower = upper = null;
        lowerInclusive = true;
        upperInclusive = false;

        if (token[0] is '^' or '~')
        {
            if (!TryParsePartial(token[1..], out var major, out var minor, out var patch, out var labels))
            {
                return false;
            }

            lower = new NuGetVersion(major, minor ?? 0, patch ?? 0, labels, null);
            upper = token[0] == '^'
                ? major > 0 || minor is null ? new NuGetVersion(major + 1, 0, 0) :
                    minor > 0 || patch is null ? new NuGetVersion(0, minor.Value + 1, 0) :
                    new NuGetVersion(0, 0, patch.Value + 1)
                : minor is null ? new NuGetVersion(major + 1, 0, 0) : new NuGetVersion(major, minor.Value + 1, 0);
            return true;
        }

        string op;
        string rest;
        if (token.StartsWith(">=", StringComparison.Ordinal) || token.StartsWith("<=", StringComparison.Ordinal))
        {
            op = token[..2];
            rest = token[2..];
        }
        else if (token[0] is '>' or '<' or '=')
        {
            op = token[..1];
            rest = token[1..];
        }
        else
        {
            op = "";
            rest = token;
        }

        if (!TryParsePartial(rest, out var m, out var n, out var p, out var pre))
        {
            return false;
        }

        var wildcard = n is null || p is null;
        var exact = new NuGetVersion(m, n ?? 0, p ?? 0, pre, null);
        switch (op)
        {
            case ">=":
                lower = exact;
                return true;
            case ">":
                if (wildcard)
                {
                    // >1.2 即 >=1.3.0；>1 即 >=2.0.0
                    lower = n is null ? new NuGetVersion(m + 1, 0, 0) : new NuGetVersion(m, n.Value + 1, 0);
                    return true;
                }

                lower = exact;
                lowerInclusive = false;
                return true;
            case "<":
                upper = exact;
                return true;
            case "<=":
                if (wildcard)
                {
                    upper = n is null ? new NuGetVersion(m + 1, 0, 0) : new NuGetVersion(m, n.Value + 1, 0);
                    return true;
                }

                upper = exact;
                upperInclusive = true;
                return true;
            default:
                // 不带比较符：恰好这个版本；带通配时是对应的区间
                lower = exact;
                if (wildcard)
                {
                    upper = n is null ? new NuGetVersion(m + 1, 0, 0) : new NuGetVersion(m, n.Value + 1, 0);
                }
                else
                {
                    upper = exact;
                    upperInclusive = true;
                }

                return true;
        }
    }

    /// <summary>解析 <c>1</c>、<c>1.2</c>、<c>1.2.3</c>、<c>1.x</c>、<c>1.2.*</c>、<c>1.2.3-beta.1</c>。</summary>
    private static bool TryParsePartial(string text, out int major, out int? minor, out int? patch, out IEnumerable<string>? releaseLabels)
    {
        major = 0;
        minor = patch = null;
        releaseLabels = null;
        if (text.Length == 0)
        {
            return false;
        }

        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var numbers = dash < 0 ? text : text[..dash];
        var labels = dash < 0 ? null : text[(dash + 1)..];
        var parts = numbers.Split('.');
        if (parts.Length is 0 or > 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major))
        {
            return false;
        }

        if (parts.Length > 1)
        {
            if (IsWildcard(parts[1]))
            {
                return parts.Length == 2 || IsWildcard(parts[2]);
            }

            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                return false;
            }

            minor = n;
        }

        if (parts.Length > 2)
        {
            if (IsWildcard(parts[2]))
            {
                return true;
            }

            if (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var p))
            {
                return false;
            }

            patch = p;
        }

        if (labels is not null)
        {
            if (patch is null || labels.Length == 0 || !SemanticVersion.TryParse($"{major}.{minor}.{patch}-{labels}", out var parsed))
            {
                return false;
            }

            releaseLabels = parsed.ReleaseLabels;
        }

        return true;
    }

    private static bool IsWildcard(string part) => part is "x" or "X" or "*";
}
