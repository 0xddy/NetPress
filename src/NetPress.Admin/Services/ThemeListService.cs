using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>
/// 主题页（35 P16）的数据：主题目录快照 + 截图地址 + 当前主题 / 正在预览的主题；当前主题置顶。请求作用域。
/// 第 5 周加上主题包（<see cref="IThemeInstaller"/>）：来源（在安装根里的是装上的，其余随部署）、能不能删、有没有可用更新、
/// 「损坏的主题」（同 WordPress <c>wp_get_themes( array( 'errors' =&gt; true ) )</c>），以及启用被主题要求挡住时的提示；
/// 每张卡片照启用时的规则核对要求（<see cref="ThemeRequirementResolver"/>，没有 <c>site:plugins</c> 时装着没启用的插件也算没满足），没满足的给不兼容提示（<see cref="ThemeRow.Incompatible"/>）。
/// </summary>
/// <param name="catalog">主题目录。</param>
/// <param name="screenshots">截图地址。</param>
/// <param name="preview">主题预览。</param>
/// <param name="admin">后台上下文。</param>
/// <param name="plugins">插件目录（核对主题要求）。</param>
/// <param name="pluginOptions">插件选项（主题源与插件源是同一组）。</param>
/// <param name="translator">翻译器。</param>
/// <param name="installer">主题安装器；没有主题子系统的宿主为 <see langword="null"/>（当成不能装）。</param>
public sealed class ThemeListService(
    IThemeCatalog catalog,
    IThemeScreenshots screenshots,
    IThemePreview preview,
    AdminContext admin,
    IPluginCatalog plugins,
    IOptions<PluginOptions> pluginOptions,
    IStringLocalizer translator,
    IThemeInstaller? installer = null)
{
    /// <summary>读一页。</summary>
    /// <param name="http">当前请求（预览判定要看它的 cookie）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public Task<ThemesPageModel> GetAsync(HttpContext http, CancellationToken cancellationToken) => GetAsync(http, unmet: null, cancellationToken);

    /// <summary>读一页。</summary>
    /// <param name="http">当前请求（预览判定要看它的 cookie）。</param>
    /// <param name="unmet">刚才启用没成的主题（<c>?unmet={id}</c>）：重新核对一遍它的要求，列出没满足的。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<ThemesPageModel> GetAsync(HttpContext http, string? unmet, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var current = admin.Descriptor.Theme;
        var previewing = await preview.ResolveAsync(http, cancellationToken);
        var all = catalog.List();
        var ids = new HashSet<string>(all.Select(static t => t.Id), StringComparer.Ordinal);
        var canInstall = installer?.CanInstall == true;
        var installed = installer?.Installed() ?? [];
        var installedIds = new HashSet<string>(installed.Select(static i => i.Id), StringComparer.Ordinal);
        // 当前主题与它的父主题链：不能删（WordPress 只挡直接父主题，NetPress 挡整条链，服务端也挡）
        var chain = new HashSet<string>(ThemeChains.Resolve(catalog, current).Select(static m => m.Id), StringComparer.Ordinal);
        var updates = (installer?.Available ?? []).ToDictionary(static u => u.Id, StringComparer.Ordinal);
        var broken = new List<BrokenThemeRow>();
        var rows = new List<ThemeRow>(all.Count);

        // 每张卡片照启用时的规则核对一遍要求（同 WordPress 的 compatibleWP / compatiblePHP）：没满足的不给「启用」「实时预览」
        await plugins.RefreshAsync(cancellationToken);
        var enablePlugins = await admin.HasAsync(Capabilities.SitePlugins, cancellationToken);
        foreach (var theme in all)
        {
            var isActive = theme.Id == current;
            var deletable = canInstall && installedIds.Contains(theme.Id) && !chain.Contains(theme.Id);
            var problem = ParentProblem(theme);
            if (problem is { } found && !isActive)
            {
                // 同 WordPress：父主题缺失或成环的主题不进网格，列在「损坏的主题」里（当前主题坏了也照样留在网格里，免得页面上找不到它）
                broken.Add(new BrokenThemeRow(theme.Id, NameOf(theme), found.Message, deletable, found.MissingParent));
                continue;
            }

            var incompatible = problem is null ? Incompatible(ThemeRequirementResolver.Resolve(admin.Descriptor, theme.Id, catalog, plugins, enablePlugins), translator) : null;

            rows.Add(new ThemeRow(
                theme.Id,
                NameOf(theme),
                theme.Version,
                theme.Description,
                theme.Parent,
                theme.Parent is { } parent && !ids.Contains(parent),
                theme.Assembly is not null,
                screenshots.Url(theme.Id),
                isActive,
                theme.Id == previewing)
            {
                Author = theme.Author is { Length: > 0 } author ? author : null,
                AuthorUri = SafeUri(theme.AuthorUri),
                Origin = installedIds.Contains(theme.Id) ? ThemeOrigin.Installed : ThemeOrigin.Bundled,
                Deletable = deletable,
                LatestVersion = updates.TryGetValue(theme.Id, out var update) ? update.Latest.ToNormalizedString() : null,
                CanUpdate = canInstall && updates.ContainsKey(theme.Id),
                Incompatible = incompatible,
            });
        }

        // 随部署主题没有安装记录，清单损坏时由目录报告，只允许在部署目录中修复。
        if (catalog is IBundledThemeDiagnostics diagnostics)
        {
            foreach (var problem in diagnostics.InvalidBundledManifests())
            {
                broken.Add(new BrokenThemeRow(problem.Id, problem.Name, translator["ThemeList.TheThemeManifestThemeJsonIsMissingOrInvalid"].Value, false, null));
            }
        }

        // 安装副本缺失清单时仍可从安装记录里发现。
        foreach (var info in installed.Where(i => !ids.Contains(i.Id)))
        {
            broken.Add(new BrokenThemeRow(info.Id, info.Id, translator["ThemeList.TheThemeManifestThemeJsonIsMissingOrInvalid"].Value, canInstall && !chain.Contains(info.Id), null));
        }

        var ordered = rows
            .OrderByDescending(static r => r.IsActive)
            .ThenBy(static r => r.Name, StringComparer.Ordinal)
            .ToList();
        return new ThemesPageModel(ordered, previewing)
        {
            CanInstall = canInstall,
            HasSources = pluginOptions.Value.Sources.Count > 0,
            Broken = [.. broken.OrderBy(static b => b.Id, StringComparer.Ordinal)],
            Unmet = unmet is { Length: > 0 } ? Unmet(unmet, enablePlugins) : null,
        };
    }

    /// <summary>
    /// 卡片与浮层上的不兼容提示（WordPress themes.php 的 notice-error，「此主题未适配您当前的 WordPress 版本。」）：
    /// NetPress 版本不够、必需插件缺失或没启用（没有 <c>site:plugins</c> 时装着没启用的也算）；父主题的问题另走「损坏的主题」。都满足为 <see langword="null"/>。
    /// </summary>
    private static string? Incompatible(ThemeRequirementResolution resolution, IStringLocalizer translator)
    {
        var host = resolution.Missing.Any(static m => m.Code == "host-version");
        var plugin = resolution.Missing.Any(static m => m.Code is "plugin-missing" or "plugin-version" or "plugin-inactive");
        return (host, plugin) switch
        {
            (true, true) => translator["Themes.IncompatibleVersionAndDependencies"].Value,
            (true, false) => translator["ThemeList.ThisThemeIsNotCompatibleWithYourCurrentVersionOf"].Value,
            (false, true) => translator["ThemeList.ThisThemeCannotBeActivatedBecauseARequiredPluginIs"].Value,
            _ => null,
        };
    }

    /// <summary>启用被主题要求挡住时的提示：照启用时的规则（含调用者能不能随主题启用插件）重新核对一遍（<see cref="ThemeRequirementResolver"/>）；现在满足了就不出。插件目录调用方已刷新。</summary>
    private ThemeUnmetNotice? Unmet(string themeId, bool enablePlugins)
    {
        var resolution = ThemeRequirementResolver.Resolve(admin.Descriptor, themeId, catalog, plugins, enablePlugins);
        if (resolution.Satisfied)
        {
            return null;
        }

        var name = catalog.Find(themeId) is { } manifest ? NameOf(manifest) : themeId;
        return new ThemeUnmetNotice(themeId, name, [.. resolution.Missing.Select(static m => m.Message).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>父主题链的问题：第一个找不到的父主题，或成环；没问题为 <see langword="null"/>。</summary>
    private (string Message, string? MissingParent)? ParentProblem(ThemeManifest theme)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { theme.Id };
        var path = new List<string> { theme.Id };
        var parent = theme.Parent;
        while (parent is { Length: > 0 })
        {
            if (!seen.Add(parent))
            {
                return parent == theme.Id && path.Count == 1
                    ? (translator["ThemeList.ThisThemeNamesItselfAsItsOwnParentThemePlease"].Value, null)
                    : (translator["ThemeList.ParentThemeChainFormsALoop", string.Join(" → ", path), parent].Value, null);
            }

            path.Add(parent);
            if (catalog.Find(parent) is not { } found)
            {
                return (translator["ThemeList.TheParentThemeIsMissingPleaseInstallTheParentTheme", parent].Value, parent);
            }

            parent = found.Parent;
        }

        return null;
    }

    private static string NameOf(ThemeManifest theme) => string.IsNullOrWhiteSpace(theme.Name) ? theme.Id : theme.Name;

    /// <summary>作者主页只认 http(s) 的绝对地址（清单是上传包里来的，<c>javascript:</c> 之类不出成链接）。</summary>
    private static string? SafeUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri.ToString() : null;
}

/// <summary>卡片网格里的一张主题。</summary>
/// <param name="Id">主题 ID。</param>
/// <param name="Name">显示名。</param>
/// <param name="Version">版本。</param>
/// <param name="Description">一句说明。</param>
/// <param name="Parent">父主题 ID；没有为 <see langword="null"/>。</param>
/// <param name="ParentMissing">声明了父主题但目录里找不到：不能预览或启用（这样的主题只有是当前主题时才留在网格里）。</param>
/// <param name="HasAssembly">带程序集：启用会重建站点运行时，需要确认。</param>
/// <param name="Screenshot">截图地址；没有为 <see langword="null"/>（画占位）。</param>
/// <param name="IsActive">是当前站点在用的主题。</param>
/// <param name="IsPreviewing">当前用户正在预览这个主题。</param>
public sealed record ThemeRow(
    string Id,
    string Name,
    string Version,
    string? Description,
    string? Parent,
    bool ParentMissing,
    bool HasAssembly,
    string? Screenshot,
    bool IsActive,
    bool IsPreviewing)
{
    /// <summary>作者（清单的 <c>author</c>）；没写为 <see langword="null"/>。</summary>
    public string? Author { get; init; }

    /// <summary>作者主页（http(s) 绝对地址）；没有为 <see langword="null"/>。</summary>
    public string? AuthorUri { get; init; }

    /// <summary>来源：装进安装根的，还是随部署的。</summary>
    public ThemeOrigin Origin { get; init; }

    /// <summary>能删：装进安装根的、不是当前主题也不在当前主题的父主题链上，而且能在运行时装删（同 WordPress <c>actions.delete</c>）。</summary>
    public bool Deletable { get; init; }

    /// <summary>可用更新的版本（上次检查的结果）；没有为 <see langword="null"/>。</summary>
    public string? LatestVersion { get; init; }

    /// <summary>能就地更新（有可用更新且能在运行时装；不能时提示只写「新版本现在可用。」，同 WordPress 没有包时）。</summary>
    public bool CanUpdate { get; init; }

    /// <summary>
    /// 要求没满足时的提示（NetPress 版本不够、必需插件缺失或没启用）：卡片与浮层出红色提示，「启用」换成灰掉的「无法启用」、「实时预览」灰掉（同 WordPress 不兼容的主题）；
    /// 满足为 <see langword="null"/>。
    /// </summary>
    public string? Incompatible { get; init; }
}

/// <summary>「损坏的主题」表里的一行。</summary>
/// <param name="Id">主题 ID（目录名）。</param>
/// <param name="Name">名称；清单读不出来时就是 ID。</param>
/// <param name="Description">问题（WordPress 的说法）。</param>
/// <param name="Deletable">能删（装进安装根的、不在当前主题链上）。</param>
/// <param name="MissingParent">缺的父主题 ID（给「安装父主题」）；不是缺父主题为 <see langword="null"/>。</param>
public sealed record BrokenThemeRow(string Id, string Name, string Description, bool Deletable, string? MissingParent);

/// <summary>启用被主题要求挡住时页面顶上的错误提示。</summary>
/// <param name="ThemeId">主题 ID。</param>
/// <param name="Name">主题名称。</param>
/// <param name="Problems">没满足的要求（父主题、NetPress 版本、必需插件），每条一句。</param>
public sealed record ThemeUnmetNotice(string ThemeId, string Name, IReadOnlyList<string> Problems);

/// <summary>主题页的数据。</summary>
/// <param name="Themes">卡片，当前主题已置顶。</param>
/// <param name="Previewing">正在预览的主题 ID；没有为 <see langword="null"/>。</param>
public sealed record ThemesPageModel(IReadOnlyList<ThemeRow> Themes, string? Previewing)
{
    /// <summary>能在运行时装主题（安装根有值、没开不可变部署）：标题旁的「安装主题」与网格末尾的虚线卡只在这时出。</summary>
    public bool CanInstall { get; init; }

    /// <summary>配了主题源（「安装父主题」从源装）。</summary>
    public bool HasSources { get; init; }

    /// <summary>损坏的主题。</summary>
    public IReadOnlyList<BrokenThemeRow> Broken { get; init; } = [];

    /// <summary>刚才启用没成时没满足的要求；没有为 <see langword="null"/>。</summary>
    public ThemeUnmetNotice? Unmet { get; init; }
}
