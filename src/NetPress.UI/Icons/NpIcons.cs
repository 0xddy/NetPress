namespace NetPress.UI;

/// <summary>规范图标集的查询入口；路径表由 <c>client/npui/scripts/icons.mjs</c> 生成（<c>NpIconPaths.g.cs</c>）。</summary>
public static partial class NpIcons
{
    /// <summary>找不到的图标用它画（一个问号框）。</summary>
    public const string Missing = "missing";

    /// <summary>全部图标名，按字母序。</summary>
    public static IReadOnlyCollection<string> Names => Paths.Keys;

    /// <summary>有自画实心版（<see cref="FindFilled"/>，20 网格、evenodd）的图标名，按字母序。</summary>
    public static IReadOnlyList<string> FilledNames => Sorted.Filled;

    /// <summary>有 WordPress Dashicon（<see cref="FindDashicon"/>，20 网格）的图标名，按字母序；<c>NpIcon Filled</c> 先用这一套。</summary>
    public static IReadOnlyList<string> DashiconNames => Sorted.Dashicons;

    /// <summary>某个名字的路径；没有时为 <see langword="null"/>。</summary>
    /// <param name="name">图标名。</param>
    /// <returns>SVG 路径数据。</returns>
    public static string? Find(string? name) => name is not null && Paths.TryGetValue(name, out var path) ? path : null;

    /// <summary>某个名字的路径；没有时给「缺失」图标。</summary>
    /// <param name="name">图标名。</param>
    /// <returns>SVG 路径数据。</returns>
    public static string Get(string? name) => Find(name) ?? Paths[Missing];

    /// <summary>某个名字的 WordPress Dashicon 路径（20 网格、nonzero）；没有为 <see langword="null"/>。</summary>
    /// <param name="name">图标名。</param>
    /// <returns>SVG 路径数据。</returns>
    public static string? FindDashicon(string? name) => name is not null && DashiconPaths.TryGetValue(name, out var path) ? path : null;

    /// <summary>某个名字的实心版路径（20 网格、evenodd）；没有实心版为 <see langword="null"/>。</summary>
    /// <param name="name">图标名。</param>
    /// <returns>SVG 路径数据。</returns>
    public static string? FindFilled(string? name) => name is not null && FilledPaths.TryGetValue(name, out var path) ? path : null;

    /// <summary>是否有这个图标。</summary>
    /// <param name="name">图标名。</param>
    /// <returns>有则为 <see langword="true"/>。</returns>
    public static bool Contains(string? name) => name is not null && Paths.ContainsKey(name);

    /// <summary>排好序的名字表；放在嵌套类里，第一次用到时才建（路径表在另一个分部文件里，静态字段的初始化顺序跨文件不定）。</summary>
    private static class Sorted
    {
        public static readonly string[] Filled = [.. FilledPaths.Keys.Order(StringComparer.Ordinal)];

        public static readonly string[] Dashicons = [.. DashiconPaths.Keys.Order(StringComparer.Ordinal)];
    }
}
