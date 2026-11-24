namespace NetPress.Plugins.TotalCache;

/// <summary>排除项匹配站内路径。末尾的 <c>/*</c> 同时匹配目录本身和后代。</summary>
internal static class CachePathRules
{
    public static bool IsSitePath(string? path) => path is { Length: > 0 and <= 1024 } && path[0] == '/'
        && !path.Contains("//", StringComparison.Ordinal) && path.AsSpan().IndexOfAny('?', '#', '\\') < 0
        && !path.Contains('%', StringComparison.Ordinal) && !path.Any(char.IsControl)
        && !path.Split('/').Any(static part => part is "." or "..");

    public static bool IsExclusion(string? rule)
    {
        if (rule is null || rule.Length > 200)
            return false;
        var path = rule.EndsWith("/*", StringComparison.Ordinal) ? rule[..^1] : rule;
        return IsSitePath(path) && !path.Contains('*', StringComparison.Ordinal);
    }

    public static string CanonicalizePath(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return segments.Length == 0 ? "/" : "/" + string.Join('/', segments);
    }

    public static bool IsExcluded(string path, string[] rules)
    {
        var normalized = CanonicalizePath(path);
        foreach (var rule in rules)
        {
            if (rule.EndsWith("/*", StringComparison.Ordinal))
            {
                var stem = CanonicalizePath(rule[..^2]);
                if (normalized.Equals(stem, StringComparison.OrdinalIgnoreCase)
                    || normalized.StartsWith(stem == "/" ? "/" : stem + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (normalized.Equals(CanonicalizePath(rule), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
