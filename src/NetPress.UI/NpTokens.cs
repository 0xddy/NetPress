using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace NetPress.UI;

/// <summary>
/// 设计令牌的查询入口：语义令牌名（<c>client/npui/src/tokens/semantic.css</c> 顶层 <c>:root</c> 里的 <c>--npa-*</c>，按源文件顺序）、
/// 令牌文件里的写法，以及把 <c>var()</c> 一路换到色板（<c>palette.css</c>）之后的值。两份令牌文件作为嵌入资源随程序集附带，
/// 第一次用到时解析一次。媒体查询里的覆盖（窄屏的管理栏高度等）不算在内。
/// </summary>
public static partial class NpTokens
{
    private static readonly Lazy<Table> Data = new(Load);

    /// <summary>全部语义令牌名（带 <c>--npa-</c> 前缀），按源文件顺序；色板令牌不在里面。</summary>
    public static IReadOnlyList<string> Names => Data.Value.Names;

    /// <summary>某个令牌（语义或色板）在令牌文件里的写法，如 <c>var(--npa-gray-700)</c>。</summary>
    /// <param name="name">令牌名，带 <c>--npa-</c> 前缀。</param>
    /// <returns>写法；没有这个令牌为 <see langword="null"/>。</returns>
    public static string? Find(string? name) => name is not null && Data.Value.Raw.TryGetValue(name, out var value) ? value : null;

    /// <summary>某个令牌的值：<c>var()</c> 换成被引用令牌的值（逐层展开到色板），如 <c>#3C434A</c>。</summary>
    /// <param name="name">令牌名，带 <c>--npa-</c> 前缀。</param>
    /// <returns>值；没有这个令牌为 <see langword="null"/>。</returns>
    public static string? Resolve(string? name) => name is not null && Data.Value.Resolved.TryGetValue(name, out var value) ? value : null;

    private static Table Load()
    {
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new List<string>();
        Read("palette.css", raw, null);
        Read("semantic.css", raw, names);
        var resolved = raw.ToDictionary(static pair => pair.Key, pair => Expand(pair.Value, raw, 0), StringComparer.Ordinal);
        return new Table(names, raw.ToFrozenDictionary(StringComparer.Ordinal), resolved.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static void Read(string file, Dictionary<string, string> raw, List<string>? names)
    {
        using var stream = typeof(NpTokens).Assembly.GetManifestResourceStream("NetPress.UI.Tokens." + file);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        var css = Comment().Replace(reader.ReadToEnd(), " ");
        foreach (var block in RootBlocks(css))
        {
            foreach (Match match in Declaration().Matches(block))
            {
                var name = match.Groups["name"].Value;
                if (raw.TryAdd(name, match.Groups["value"].Value.Trim()))
                {
                    names?.Add(name);
                }
            }
        }
    }

    /// <summary>顶层 <c>:root { … }</c> 的内容；<c>@media</c> 之类的块整个跳过。</summary>
    private static IEnumerable<string> RootBlocks(string css)
    {
        var at = 0;
        while (at < css.Length)
        {
            var open = css.IndexOf('{', at);
            if (open < 0)
            {
                yield break;
            }

            var depth = 0;
            var close = open;
            for (; close < css.Length; close++)
            {
                if (css[close] == '{')
                {
                    depth++;
                }
                else if (css[close] == '}' && --depth == 0)
                {
                    break;
                }
            }

            if (css.AsSpan(at, open - at).Trim().SequenceEqual(":root"))
            {
                yield return css[(open + 1)..Math.Min(close, css.Length)];
            }

            at = close + 1;
        }
    }

    private static string Expand(string value, Dictionary<string, string> raw, int depth) =>
        depth > 8 ? value : Reference().Replace(value, match => raw.TryGetValue(match.Groups["name"].Value, out var inner) ? Expand(inner, raw, depth + 1) : match.Value);

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"(?<name>--npa-[a-z0-9-]+)\s*:\s*(?<value>[^;]+);")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"var\(\s*(?<name>--npa-[a-z0-9-]+)\s*\)")]
    private static partial Regex Reference();

    private sealed record Table(IReadOnlyList<string> Names, FrozenDictionary<string, string> Raw, FrozenDictionary<string, string> Resolved);
}
