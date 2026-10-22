using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetPress.Plugins;
using NetPress.Themes;
using NuGet.Versioning;

namespace NetPress.Theming;

/// <summary>目录里的一个主题：清单与所在目录。</summary>
/// <param name="Manifest">清单。</param>
/// <param name="Directory">主题目录。</param>
public sealed record ThemeInfo(ThemeManifest Manifest, string Directory)
{
    /// <summary>主题 ID。</summary>
    public string Id => Manifest.Id;

    /// <summary>版本。</summary>
    public SemanticVersion Version => SemanticVersion.Parse(Manifest.Version);

    /// <summary>某个约定目录（<c>templates</c>、<c>layouts</c>、<c>assets</c>……）的完整路径。</summary>
    /// <param name="name">目录名。</param>
    /// <returns>路径。</returns>
    public string Path(string name) => System.IO.Path.Combine(Directory, name);
}

/// <summary>
/// 主题目录：<c>themes/{id}/theme.json</c>。宿主级单例；<see cref="ResolveChain"/> 给出子 → 父的主题链（带程序集的主题随后续阶段加入）。
/// </summary>
public sealed class ThemeDirectory : IThemeCatalog
{
    private const string ManifestFileName = "theme.json";

    /// <summary>创建目录。</summary>
    /// <param name="options">选项。</param>
    /// <param name="environment">宿主环境；没有时以当前目录为内容根。</param>
    public ThemeDirectory(IOptions<ThemingOptions> options, IHostEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        Root = ResolveRoot(options.Value.Path, environment?.ContentRootPath ?? System.IO.Directory.GetCurrentDirectory());
    }

    /// <summary>主题根目录。</summary>
    public string Root { get; }

    /// <summary>按 ID 找主题；不存在或清单不合法为 <see langword="null"/>。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>主题。</returns>
    public ThemeInfo? Find(string id)
    {
        if (!ThemeManifest.IsValidId(id))
        {
            return null;
        }

        var directory = Path.Combine(Root, id);
        var manifestPath = Path.Combine(directory, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            var manifest = ThemeManifest.Parse(File.ReadAllText(manifestPath));
            return manifest.Id == id ? new ThemeInfo(manifest, directory) : null;
        }
        catch (PluginManifestException)
        {
            return null;
        }
    }

    /// <summary>列出全部主题（清单合法的）。</summary>
    /// <returns>主题列表，按 ID 排序。</returns>
    IReadOnlyList<ThemeManifest> IThemeCatalog.List() => [.. List().Select(static t => t.Manifest)];

    ThemeManifest? IThemeCatalog.Find(string id) => Find(id)?.Manifest;

    /// <summary>全部主题（带目录）。</summary>
    /// <returns>主题信息。</returns>
    public IReadOnlyList<ThemeInfo> List()
    {
        if (!System.IO.Directory.Exists(Root))
        {
            return [];
        }

        var themes = new List<ThemeInfo>();
        foreach (var directory in System.IO.Directory.EnumerateDirectories(Root))
        {
            if (Find(Path.GetFileName(directory)) is { } theme)
            {
                themes.Add(theme);
            }
        }

        themes.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
        return themes;
    }

    /// <summary>解析主题链：子主题在前，父主题在后。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>链；主题不存在为空列表。</returns>
    /// <exception cref="InvalidOperationException">父主题不存在或成环。</exception>
    public IReadOnlyList<ThemeInfo> ResolveChain(string id)
    {
        var chain = new List<ThemeInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = Find(id);
        while (current is not null)
        {
            if (!seen.Add(current.Id))
            {
                throw new InvalidOperationException($"主题 {id} 的父主题链成环：{string.Join(" → ", chain.Select(static t => t.Id))} → {current.Id}");
            }

            chain.Add(current);
            if (current.Manifest.Parent is not { } parentId)
            {
                break;
            }

            current = Find(parentId) ?? throw new InvalidOperationException($"主题 {current.Id} 的父主题 {parentId} 不存在");
        }

        return chain;
    }

    private static string ResolveRoot(string? configured, string contentRoot)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured);
        }

        // 内容根下的 themes/；从项目目录启动时向上找仓库根；最后退到程序目录
        var directory = new DirectoryInfo(contentRoot);
        for (var i = 0; i < 6 && directory is not null; i++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "themes");
            if (System.IO.Directory.Exists(candidate) && System.IO.Directory.EnumerateFiles(candidate, ManifestFileName, SearchOption.AllDirectories).Any())
            {
                return candidate;
            }
        }

        return Path.Combine(contentRoot, "themes");
    }
}
