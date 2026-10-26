using NetPress.Kernel.Plugins;
using NetPress.Plugins;
using NetPress.Shells;
using NetPress.Themes;
using NuGet.Versioning;

namespace NetPress.Kernel.Shells;

/// <summary>一条没满足的主题要求。</summary>
/// <param name="Code">
/// 机器可读的码：<c>theme-missing</c>（主题本身不存在）、<c>parent-missing</c>（父主题没装）、<c>parent-cycle</c>（父主题链成环）、
/// <c>host-version</c>（<c>requires.netpress</c> 不满足）、<c>plugin-missing</c>（必需插件没装）、<c>plugin-version</c>（装着的版本都不满足约束）、
/// <c>plugin-inactive</c>（装着满足的版本，但调用方不能随主题启用插件：没有 <c>site:plugins</c>）。
/// </param>
/// <param name="ThemeId">提出这条要求的主题（链上的哪一个）。</param>
/// <param name="Subject">缺的东西：父主题 ID、插件 ID；宿主版本为 <c>netpress</c>。</param>
/// <param name="Constraint">版本约束（有时）。</param>
/// <param name="Message">说明（WordPress 的说法）。</param>
public sealed record ThemeRequirementProblem(string Code, string ThemeId, string Subject, string? Constraint, string Message);

/// <summary>切到某个主题前对它的要求的核对结果。</summary>
/// <param name="ThemeId">要切到的主题。</param>
/// <param name="Chain">主题链（子 → 父，到第一个缺失或成环处为止）。</param>
/// <param name="Missing">没满足的要求；为空即可以切。</param>
/// <param name="AutoEnabled">要随主题一并启用的插件（已装、版本满足、当前没启用或启用的版本不满足；取满足约束的最高版本）。</param>
/// <param name="Next">切换后的描述：主题换成 <paramref name="ThemeId"/>，插件并入 <paramref name="AutoEnabled"/>（同 ID 的换版本），版本号 + 1。</param>
public sealed record ThemeRequirementResolution(string ThemeId, IReadOnlyList<string> Chain, IReadOnlyList<ThemeRequirementProblem> Missing, IReadOnlyList<PluginRef> AutoEnabled, ShellDescriptor Next)
{
    /// <summary>要求都满足（可以切）。</summary>
    public bool Satisfied => Missing.Count == 0;

    /// <summary>主题链合并后的 <c>requires.plugins</c>：插件 ID → 约束，子主题的写法优先。</summary>
    public IReadOnlyDictionary<string, string> RequiredPlugins { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>
/// 主题的 <c>requires.*</c>：沿父主题链（防成环）核对父主题是否在、<c>requires.netpress</c> 是否满足当前 NetPress 版本，
/// 合并链上的 <c>requires.plugins</c>（子主题优先）：已启用且版本满足的不用管；装着满足的版本就随主题一并启用（取最高的满足版本）；否则算没满足。
/// <see cref="ShellChanges.ActivateThemeAsync(string, bool, CancellationToken)"/> 与主题预览（<see cref="ShellHost.GetPreviewAsync(string, IReadOnlyList{PluginRef}, CancellationToken)"/>）用它。
/// </summary>
public static class ThemeRequirementResolver
{
    /// <summary>核对。插件目录要调用方先刷新（<see cref="IPluginCatalog.RefreshAsync"/>）。</summary>
    /// <param name="current">当前描述。</param>
    /// <param name="themeId">要切到的主题。</param>
    /// <param name="themes">主题目录。</param>
    /// <param name="plugins">插件目录。</param>
    /// <param name="enablePlugins">
    /// 能不能随主题启用插件（或换启用的版本）：启用插件等于在站点上执行它的代码，要 <c>site:plugins</c>。为 <see langword="false"/> 时
    /// 本来要一并启用的插件记成 <c>plugin-inactive</c>（没满足），<see cref="ThemeRequirementResolution.AutoEnabled"/> 为空。
    /// </param>
    /// <returns>结果。</returns>
    public static ThemeRequirementResolution Resolve(ShellDescriptor current, string themeId, IThemeCatalog themes, IPluginCatalog plugins, bool enablePlugins = true)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(plugins);

        var missing = new List<ThemeRequirementProblem>();
        var chain = Walk(themeId, themes, missing);
        if (chain.Count == 0)
        {
            missing.Add(new ThemeRequirementProblem("theme-missing", themeId, themeId, null, $"主题 {themeId} 不存在。"));
        }

        // 宿主版本：链上每个主题都要满足
        foreach (var theme in chain)
        {
            if (theme.Requires.NetPress is { Length: > 0 } constraint && VersionConstraint.TryParse(constraint, out var range) && !VersionConstraint.Satisfies(range, NetPressVersion.Current))
            {
                missing.Add(new ThemeRequirementProblem("host-version", theme.Id, "netpress", constraint, $"当前 NetPress 版本（{NetPressVersion.Current}）未能达到 {NameOf(theme)} 的最低版本要求。此主题需要 NetPress {constraint}。"));
            }
        }

        var required = Merge(chain);
        var enabled = current.Plugins.ToList();
        var autoEnabled = new List<PluginRef>();
        foreach (var (pluginId, (constraint, declaredBy)) in required)
        {
            var range = VersionConstraint.TryParse(constraint, out var parsed) ? parsed : VersionRange.All;
            var active = current.Plugins.FirstOrDefault(p => p.Id == pluginId);
            if (active.Id is not null && VersionConstraint.Satisfies(range, active.Version))
            {
                continue;
            }

            var candidates = plugins.Find(pluginId);
            var best = candidates.Where(c => VersionConstraint.Satisfies(range, c.Version)).MaxBy(static c => c.Version);
            if (best is not null && !enablePlugins)
            {
                // 调用方没有管理插件的权限：装着也不替它启用（不然管主题的人能借主题清单启用任意已装插件）
                missing.Add(active.Id is null
                    ? new ThemeRequirementProblem("plugin-inactive", declaredBy.Id, pluginId, constraint, $"{NameOf(declaredBy)} 所需的插件 {pluginId} 已安装但没有启用：要有管理插件的权限（site:plugins）才能随主题一并启用。")
                    : new ThemeRequirementProblem("plugin-inactive", declaredBy.Id, pluginId, constraint, $"{NameOf(declaredBy)} 所需的插件 {pluginId} 要求 {constraint}，启用的是 {active.Version.ToNormalizedString()}：要有管理插件的权限（site:plugins）才能换成满足要求的版本。"));
                continue;
            }

            if (best is not null)
            {
                var reference = new PluginRef(pluginId, best.Version);
                autoEnabled.Add(reference);
                var index = enabled.FindIndex(p => p.Id == pluginId);
                if (index >= 0)
                {
                    enabled[index] = reference;
                }
                else
                {
                    enabled.Add(reference);
                }

                continue;
            }

            var shown = IsAny(constraint) ? pluginId : $"{pluginId}（{constraint}）";
            missing.Add(candidates.Count == 0
                ? new ThemeRequirementProblem("plugin-missing", declaredBy.Id, pluginId, constraint, $"缺少 {NameOf(declaredBy)} 所需的插件 {shown}。")
                : new ThemeRequirementProblem("plugin-version", declaredBy.Id, pluginId, constraint, $"{NameOf(declaredBy)} 所需的插件 {pluginId} 要求 {constraint}，已安装的是 {string.Join("、", candidates.Select(static c => c.Version.ToNormalizedString()).Distinct())}。"));
        }

        var next = current with { Version = current.Version + 1, Theme = themeId, Plugins = enabled };
        return new ThemeRequirementResolution(themeId, [.. chain.Select(static t => t.Id)], missing, autoEnabled, next)
        {
            RequiredPlugins = required.ToDictionary(static p => p.Key, static p => p.Value.Constraint, StringComparer.Ordinal),
        };
    }

    /// <summary>主题链要求的插件（合并 <c>requires.plugins</c>，子主题优先）以及提出要求的主题；停用插件前用它挡住当前主题链要的插件。</summary>
    /// <param name="themeId">主题。</param>
    /// <param name="themes">主题目录。</param>
    /// <returns>插件 ID → 提出要求的主题清单。</returns>
    public static IReadOnlyDictionary<string, ThemeManifest> RequiredPluginsOf(string themeId, IThemeCatalog themes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentNullException.ThrowIfNull(themes);
        return Merge(Walk(themeId, themes, [])).ToDictionary(static p => p.Key, static p => p.Value.DeclaredBy, StringComparer.Ordinal);
    }

    /// <summary>沿父主题链走（子 → 父）：父主题缺失或成环时记问题并停下。</summary>
    private static List<ThemeManifest> Walk(string themeId, IThemeCatalog themes, List<ThemeRequirementProblem> missing)
    {
        var chain = new List<ThemeManifest>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var theme = themes.Find(themeId);
        while (theme is not null && seen.Add(theme.Id))
        {
            chain.Add(theme);
            if (theme.Parent is not { Length: > 0 } parentId)
            {
                break;
            }

            if (seen.Contains(parentId))
            {
                missing.Add(new ThemeRequirementProblem("parent-cycle", theme.Id, parentId, null, $"主题 {themeId} 的父主题链成环：{string.Join(" → ", chain.Select(static t => t.Id))} → {parentId}。"));
                break;
            }

            var parent = themes.Find(parentId);
            if (parent is null)
            {
                missing.Add(new ThemeRequirementProblem("parent-missing", theme.Id, parentId, null, $"未能找到父主题。您需要安装父主题 {parentId} 后才能使用这个子主题。"));
                break;
            }

            theme = parent;
        }

        return chain;
    }

    /// <summary>合并链上的 <c>requires.plugins</c>：从子到父，先出现的（子主题的）为准。</summary>
    private static Dictionary<string, (string Constraint, ThemeManifest DeclaredBy)> Merge(IReadOnlyList<ThemeManifest> chain)
    {
        var merged = new Dictionary<string, (string Constraint, ThemeManifest DeclaredBy)>(StringComparer.Ordinal);
        foreach (var theme in chain)
        {
            foreach (var (pluginId, constraint) in theme.Requires.Plugins)
            {
                merged.TryAdd(pluginId, (constraint, theme));
            }
        }

        return merged;
    }

    private static bool IsAny(string? constraint) => string.IsNullOrWhiteSpace(constraint) || constraint.Trim() == "*";

    private static string NameOf(ThemeManifest theme) => string.IsNullOrWhiteSpace(theme.Name) ? theme.Id : theme.Name;
}
