using NetPress.Themes;

namespace NetPress.Kernel.Themes;

/// <summary>
/// 沿当前主题的父主题链合并 <c>theme.json</c> 里的声明，规则与前台 Liquid 运行时（<c>ThemeRuntime.CreateThemeView</c>）一致：
/// 从最上层的父主题往下叠，子主题同名的覆盖（显示名以子主题为准），新加的接在后面。
/// 后台菜单页（「菜单位置」与「管理位置」）和 REST <c>/api/v1/menus/locations</c> 都用它，与前台 <c>{% menu %}</c> 看到的位置一致
/// （Admin、Api 引用不到 Theming，所以放在 Kernel，只靠 SDK 的 <see cref="IThemeCatalog"/>）。
/// </summary>
public static class ThemeChains
{
    /// <summary>链最多走几层：坏数据（成环、父主题缺失）时截断，不抛（启用主题时 ThemeDirectory 已经把过关）。</summary>
    private const int MaxDepth = 16;

    /// <summary>主题链：子主题在前，父主题在后；父主题找不到或成环就停在那里。</summary>
    /// <param name="catalog">主题目录。</param>
    /// <param name="themeId">当前主题 ID；没有主题为 <see langword="null"/>。</param>
    /// <returns>链；没有主题或主题不在目录里为空。</returns>
    public static IReadOnlyList<ThemeManifest> Resolve(IThemeCatalog catalog, string? themeId)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var chain = new List<ThemeManifest>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var id = themeId;
        while (!string.IsNullOrEmpty(id) && chain.Count < MaxDepth && seen.Add(id) && catalog.Find(id) is { } manifest)
        {
            chain.Add(manifest);
            id = manifest.Parent;
        }

        return chain;
    }

    /// <summary>合并后的菜单位置（位置名 → 显示名）：父主题声明的在前，子主题新加的在后；同名时用子主题的显示名。</summary>
    /// <param name="catalog">主题目录。</param>
    /// <param name="themeId">当前主题 ID；没有主题为 <see langword="null"/>。</param>
    /// <returns>位置；没有主题为空。</returns>
    public static IReadOnlyDictionary<string, string> MenuLocations(IThemeCatalog catalog, string? themeId)
    {
        var chain = Resolve(catalog, themeId);
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            foreach (var (location, label) in chain[i].Menus)
            {
                merged[location] = label;
            }
        }

        return merged;
    }
}
