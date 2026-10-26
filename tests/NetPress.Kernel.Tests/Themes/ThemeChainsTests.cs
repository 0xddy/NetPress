using NetPress.Kernel.Themes;
using NetPress.Themes;

namespace NetPress.Kernel.Tests.Themes;

/// <summary>沿父主题链合并菜单位置（后台菜单页与 REST 用，规则同前台 ThemeRuntime）：父主题的位置在前、子主题的显示名生效；没有主题、父主题缺失或成环时不抛。</summary>
public sealed class ThemeChainsTests
{
    [Fact]
    public void 父主题的位置在前子主题的显示名生效_没有主题父主题缺失或成环时不抛()
    {
        // —— 步骤：父主题的位置在前，子主题的显示名生效 ——
        var catalog = new Catalog(
            Theme("base", null, ("primary", "主导航"), ("footer", "页脚")),
            Theme("kid", "base", ("social", "社交"), ("primary", "顶部导航")));

        Assert.Equal(["kid", "base"], ThemeChains.Resolve(catalog, "kid").Select(static t => t.Id));
        var merged = ThemeChains.MenuLocations(catalog, "kid");
        Assert.Equal(["primary", "footer", "social"], merged.Keys);
        Assert.Equal(["顶部导航", "页脚", "社交"], merged.Values);
        Assert.Equal(["primary", "footer"], ThemeChains.MenuLocations(catalog, "base").Keys);

        // —— 步骤：没有主题、父主题缺失或成环时不抛 ——
        var broken = new Catalog(
            Theme("orphan", "missing", ("primary", "主导航")),
            Theme("a", "b", ("one", "一")),
            Theme("b", "a", ("two", "二")));

        Assert.Empty(ThemeChains.MenuLocations(broken, null));
        Assert.Empty(ThemeChains.MenuLocations(broken, "nope"));
        Assert.Equal(["primary"], ThemeChains.MenuLocations(broken, "orphan").Keys);
        Assert.Equal(["a", "b"], ThemeChains.Resolve(broken, "a").Select(static t => t.Id));
        Assert.Equal(["two", "one"], ThemeChains.MenuLocations(broken, "a").Keys);
    }

    private static ThemeManifest Theme(string id, string? parent, params (string Key, string Label)[] menus) => new()
    {
        Id = id,
        Name = id,
        Version = "1.0.0",
        Parent = parent,
        Menus = menus.ToDictionary(static m => m.Key, static m => m.Label, StringComparer.Ordinal),
    };

    private sealed class Catalog(params ThemeManifest[] themes) : IThemeCatalog
    {
        public IReadOnlyList<ThemeManifest> List() => themes;

        public ThemeManifest? Find(string id) => themes.FirstOrDefault(t => t.Id == id);
    }
}
