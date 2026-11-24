using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Plugins;
using NetPress.Themes;
using NuGet.Versioning;

namespace NetPress.Theming;

/// <summary>目录里的一个主题：清单、所在目录与来源。</summary>
/// <param name="Manifest">清单。</param>
/// <param name="Directory">主题目录（装进安装根的是 <c>current</c> 指向的版本目录）。</param>
public sealed record ThemeInfo(ThemeManifest Manifest, string Directory)
{
    private readonly string? _assetVersion;

    /// <summary>主题 ID。</summary>
    public string Id => Manifest.Id;

    /// <summary>版本。</summary>
    public SemanticVersion Version => SemanticVersion.Parse(Manifest.Version);

    /// <summary>来源：随部署的（<c>Themes:Path</c>），或装进安装根的（<c>Themes:InstallDirectory</c>）。</summary>
    public ThemeOrigin Origin { get; init; } = ThemeOrigin.Bundled;

    /// <summary>
    /// 资源地址里的版本段（<c>/_themes/{id}/{AssetVersion}/…</c>，长期 immutable 缓存）：装进安装根的是版本目录名
    /// （<c>{version}_{sha8}</c>，同版本重装也换地址，浏览器不会拿旧文件），随部署的是清单里的版本。
    /// </summary>
    public string AssetVersion
    {
        get => _assetVersion ?? Manifest.Version;
        init => _assetVersion = value;
    }

    /// <summary>装进安装根的这份遮住了随部署的同 ID 主题（删掉它，随部署的那份重新出现）。</summary>
    public bool ShadowsBundled { get; init; }

    /// <summary>某个约定目录（<c>templates</c>、<c>layouts</c>、<c>assets</c>……）的完整路径。</summary>
    /// <param name="name">目录名。</param>
    /// <returns>路径。</returns>
    public string Path(string name) => System.IO.Path.Combine(Directory, name);
}

/// <summary>一个损坏的主题（WordPress 的「损坏的主题」：「下列主题已安装但不完整。」）。</summary>
/// <param name="Id">目录名（清单读不出 ID 时只有它）。</param>
/// <param name="Name">名称：清单读得出时取清单的，否则同目录名。</param>
/// <param name="Directory">目录。</param>
/// <param name="Origin">来源。</param>
/// <param name="Code">
/// 机器可读的码：<c>manifest-missing</c>（没有 <c>theme.json</c>）、<c>manifest-invalid</c>（清单不合法）、<c>id-mismatch</c>（清单的 id 与目录名不一致）、
/// <c>version-missing</c>（安装根里 <c>current</c> 指向的版本目录不存在）、<c>parent-missing</c>（父主题没装）、<c>parent-cycle</c>（父主题链成环）。
/// </param>
/// <param name="Message">说明（WordPress 有的用它的说法）。</param>
public sealed record ThemeProblem(string Id, string Name, string Directory, ThemeOrigin Origin, string Code, string Message);

/// <summary>
/// 主题目录（宿主级单例），两个根：安装根 <c>{Themes:InstallDirectory}/{id}/current</c>（一行版本目录名）→ <c>{id}/{version}_{sha8}/theme.json</c>，
/// 随部署的根 <c>{Themes:Path}/{id}/theme.json</c>。同 ID 时装进安装根的遮住随部署的；点开头的目录与文件（<c>.pending</c>、暂存目录）一律忽略，
/// 没有 <c>current</c> 指针的 ID 目录看不见（删除或装到一半的残留，启动时清掉）。不缓存：每次现读磁盘，装上、删掉立刻可见。
/// <see cref="ResolveChain"/> 给出子 → 父的主题链。
/// </summary>
public sealed class ThemeDirectory : IThemeCatalog, IBundledThemeDiagnostics
{
    /// <summary>清单文件名。</summary>
    public const string ManifestFileName = "theme.json";

    /// <summary>安装根里每个主题 ID 目录下的指针文件名（内容是生效的版本目录名）。</summary>
    public const string CurrentFileName = "current";

    /// <summary>创建目录。</summary>
    /// <param name="options">选项。</param>
    /// <param name="environment">宿主环境；没有时以当前目录为内容根。</param>
    public ThemeDirectory(IOptions<ThemingOptions> options, IHostEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = options.Value;
        InstallRoot = string.IsNullOrWhiteSpace(value.InstallDirectory) ? null : System.IO.Path.GetFullPath(value.InstallDirectory);
        Root = ResolveRoot(value.Path, environment?.ContentRootPath ?? System.IO.Directory.GetCurrentDirectory(), InstallRoot);
    }

    private ThemeDirectory(string bundledRoot) => Root = bundledRoot;

    /// <summary>安全模式从随部署根读取整条主题链，普通 Shell 继续使用安装目录。</summary>
    internal ThemeDirectory ForShell(ShellBuildContext context) =>
        context.IsSafeMode && InstallRoot is not null ? new ThemeDirectory(Root) : this;

    /// <summary>随部署的主题根目录（只读）。</summary>
    public string Root { get; }

    /// <summary>安装根；没配为 <see langword="null"/>（不能装主题，也就只有随部署的）。</summary>
    public string? InstallRoot { get; }

    /// <summary>按 ID 找主题：先安装根、再随部署的；不存在或清单不合法为 <see langword="null"/>。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>主题。</returns>
    public ThemeInfo? Find(string id)
    {
        if (!ThemeManifest.IsValidId(id))
        {
            return null;
        }

        if (FindInstalled(id) is not { } installed)
        {
            return FindBundled(id);
        }

        return FindBundled(id) is null ? installed : installed with { ShadowsBundled = true };
    }

    /// <summary>只在随部署的根里找。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>主题；没有为 <see langword="null"/>。</returns>
    public ThemeInfo? FindBundled(string id) =>
        ThemeManifest.IsValidId(id) ? Load(System.IO.Path.Combine(Root, id), id, ThemeOrigin.Bundled, null, out _) : null;

    /// <summary>只在安装根里找（<c>current</c> 指向的版本目录）。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>主题；没装为 <see langword="null"/>。</returns>
    public ThemeInfo? FindInstalled(string id) =>
        CurrentDirectory(id) is { } versionDirectory ? Load(versionDirectory, id, ThemeOrigin.Installed, System.IO.Path.GetFileName(versionDirectory), out _) : null;

    /// <summary>安装根里某个主题 <c>current</c> 指向的版本目录（完整路径，不检查是否存在）；没装、没有指针或指针不合法为 <see langword="null"/>。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>版本目录。</returns>
    public string? CurrentDirectory(string id)
    {
        if (InstallRoot is null || !ThemeManifest.IsValidId(id))
        {
            return null;
        }

        var themeDirectory = System.IO.Path.Combine(InstallRoot, id);
        return ReadPointer(themeDirectory) is { } name ? System.IO.Path.Combine(themeDirectory, name) : null;
    }

    /// <summary>
    /// 读安装根里一个 ID 目录的 <c>current</c> 指针：一行版本目录名；没有、读不出或不合法（含路径分隔符、点开头）为 <see langword="null"/>。
    /// 读的时候允许别人同时写、删它（<see cref="FileShare.ReadWrite"/> | <see cref="FileShare.Delete"/>），句柄只占一瞬：删除主题不会因为这里正读着而失败；
    /// Windows 上覆盖移动（换指针）仍会撞上正开着的句柄，由安装器隔一会儿重试。读的时候正好撞上换的那一下就再读一次。
    /// </summary>
    /// <param name="themeDirectory">ID 目录（<c>{InstallRoot}/{id}</c>）。</param>
    /// <returns>版本目录名。</returns>
    public static string? ReadPointer(string themeDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeDirectory);
        var pointer = System.IO.Path.Combine(themeDirectory, CurrentFileName);
        string? name = null;
        for (var attempt = 0; attempt < 3 && name is null; attempt++)
        {
            try
            {
                if (!File.Exists(pointer))
                {
                    return null;
                }

                using var stream = new FileStream(pointer, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                name = reader.ReadToEnd().Trim();
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 正被换（共享冲突）：再读一次
            }
        }

        return IsValidVersionDirectoryName(name) ? name : null;
    }

    /// <summary>版本目录名是否合法：非空、不以点开头、不含路径分隔符与 <c>..</c>、不是指针文件名本身。</summary>
    /// <param name="name">目录名。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsValidVersionDirectoryName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 200
        && !name.StartsWith('.')
        && name != CurrentFileName
        && name.IndexOfAny([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar, ':']) < 0
        && !name.Contains("..", StringComparison.Ordinal)
        && name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0;

    /// <summary>列出全部主题（清单合法的）。</summary>
    /// <returns>主题列表，按 ID 排序。</returns>
    IReadOnlyList<ThemeManifest> IThemeCatalog.List() => [.. List().Select(static t => t.Manifest)];

    ThemeManifest? IThemeCatalog.Find(string id) => Find(id)?.Manifest;

    /// <summary>全部主题（带目录与来源）：两个根的并集，同 ID 取安装根的。</summary>
    /// <returns>主题信息，按 ID 排序。</returns>
    public IReadOnlyList<ThemeInfo> List()
    {
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in Roots())
        {
            foreach (var directory in System.IO.Directory.EnumerateDirectories(root))
            {
                var name = System.IO.Path.GetFileName(directory);
                if (ThemeManifest.IsValidId(name))
                {
                    ids.Add(name);
                }
            }
        }

        var themes = new List<ThemeInfo>(ids.Count);
        foreach (var id in ids)
        {
            if (Find(id) is { } theme)
            {
                themes.Add(theme);
            }
        }

        return themes;
    }

    /// <summary>
    /// 损坏的主题（后台「损坏的主题」表）：没有或读不出 <c>theme.json</c>、清单不合法、id 与目录名不一致、安装根里指向的版本目录不存在，
    /// 以及（生效的那份）父主题缺失或成环。点开头的目录与没有 <c>current</c> 指针的安装残留不算。
    /// </summary>
    /// <returns>问题，按目录名排序（同名时安装根的在前）。</returns>
    public IReadOnlyList<ThemeProblem> Problems()
    {
        var problems = new List<ThemeProblem>();
        if (InstallRoot is not null && System.IO.Directory.Exists(InstallRoot))
        {
            foreach (var directory in System.IO.Directory.EnumerateDirectories(InstallRoot))
            {
                var name = System.IO.Path.GetFileName(directory);
                if (name.StartsWith('.') || ReadPointer(directory) is not { } pointer)
                {
                    continue;
                }

                var versionDirectory = System.IO.Path.Combine(directory, pointer);
                if (!System.IO.Directory.Exists(versionDirectory))
                {
                    problems.Add(new ThemeProblem(name, name, versionDirectory, ThemeOrigin.Installed, "version-missing", $"主题目录「{pointer}」不存在。"));
                }
                else if (Load(versionDirectory, name, ThemeOrigin.Installed, pointer, out var problem) is null && problem is not null)
                {
                    problems.Add(problem);
                }
            }
        }

        problems.AddRange(BundledProblems());

        // 父主题：只看生效的那份（安装根遮住随部署的）
        foreach (var theme in List())
        {
            if (theme.Manifest.Parent is null)
            {
                continue;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var visited = new List<string>();
            var current = theme;
            while (current is not null)
            {
                if (!seen.Add(current.Id))
                {
                    problems.Add(new ThemeProblem(
                        theme.Id,
                        NameOf(theme.Manifest),
                        theme.Directory,
                        theme.Origin,
                        "parent-cycle",
                        $"主题 {theme.Id} 的父主题链成环：{string.Join(" → ", visited)} → {current.Id}"));
                    break;
                }

                visited.Add(current.Id);
                if (current.Manifest.Parent is not { } ancestorId)
                {
                    break;
                }

                if (Find(ancestorId) is not { } ancestor)
                {
                    problems.Add(new ThemeProblem(
                        theme.Id,
                        NameOf(theme.Manifest),
                        theme.Directory,
                        theme.Origin,
                        "parent-missing",
                        $"缺失父级主题。请安装「{ancestorId}」父级主题。"));
                    break;
                }

                current = ancestor;
            }
        }

        problems.Sort(static (a, b) =>
        {
            var byId = string.CompareOrdinal(a.Id, b.Id);
            return byId != 0 ? byId : a.Origin == b.Origin ? string.CompareOrdinal(a.Code, b.Code) : a.Origin == ThemeOrigin.Installed ? -1 : 1;
        });
        return problems;
    }

    IEnumerable<BundledThemeProblem> IBundledThemeDiagnostics.InvalidBundledManifests() =>
        BundledProblems().Select(static problem => new BundledThemeProblem(problem.Id, problem.Name));

    private IEnumerable<ThemeProblem> BundledProblems()
    {
        if (!System.IO.Directory.Exists(Root))
        {
            yield break;
        }

        foreach (var directory in System.IO.Directory.EnumerateDirectories(Root))
        {
            var name = System.IO.Path.GetFileName(directory);
            if (!name.StartsWith('.') && Load(directory, name, ThemeOrigin.Bundled, null, out var problem) is null && problem is not null)
            {
                yield return problem;
            }
        }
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

    /// <summary>主题链上的 ID（子 → 父），父主题缺失或成环时停在那里、不抛。</summary>
    /// <param name="id">主题 ID；空为空列表。</param>
    /// <returns>ID。</returns>
    public IReadOnlyList<string> ChainIds(string? id)
    {
        var chain = new List<string>();
        var current = id is null ? null : Find(id);
        while (current is not null && !chain.Contains(current.Id, StringComparer.Ordinal))
        {
            chain.Add(current.Id);
            current = current.Manifest.Parent is { } parentId ? Find(parentId) : null;
        }

        return chain;
    }

    private IEnumerable<string> Roots()
    {
        if (InstallRoot is not null && System.IO.Directory.Exists(InstallRoot))
        {
            yield return InstallRoot;
        }

        if (System.IO.Directory.Exists(Root))
        {
            yield return Root;
        }
    }

    private static ThemeInfo? Load(string directory, string id, ThemeOrigin origin, string? assetVersion, out ThemeProblem? problem)
    {
        problem = null;
        var manifestPath = System.IO.Path.Combine(directory, ManifestFileName);
        ThemeManifest manifest;
        try
        {
            if (!File.Exists(manifestPath))
            {
                problem = new ThemeProblem(id, id, directory, origin, "manifest-missing", $"缺少 {ManifestFileName}。");
                return null;
            }

            manifest = ThemeManifest.Parse(File.ReadAllText(manifestPath));
        }
        catch (PluginManifestException ex)
        {
            problem = new ThemeProblem(id, id, directory, origin, "manifest-invalid", string.Join("", ex.Errors));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = new ThemeProblem(id, id, directory, origin, "manifest-invalid", $"读不了 {ManifestFileName}：{ex.Message}");
            return null;
        }

        if (manifest.Id != id)
        {
            problem = new ThemeProblem(id, NameOf(manifest), directory, origin, "id-mismatch", $"{ManifestFileName} 里的 id「{manifest.Id}」与目录名「{id}」不一致。");
            return null;
        }

        return new ThemeInfo(manifest, directory) { Origin = origin, AssetVersion = assetVersion ?? manifest.Version };
    }

    private static string NameOf(ThemeManifest manifest) => string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Id : manifest.Name;

    private static string ResolveRoot(string? configured, string contentRoot, string? installRoot)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return System.IO.Path.GetFullPath(configured);
        }

        // 内容根下的 themes/；从项目目录启动时向上找仓库根；最后退到程序目录。安装根不算（它下面也有 theme.json，但那是装进来的）
        var directory = new DirectoryInfo(contentRoot);
        for (var i = 0; i < 6 && directory is not null; i++, directory = directory.Parent)
        {
            var candidate = System.IO.Path.Combine(directory.FullName, "themes");
            if (installRoot is not null && string.Equals(System.IO.Path.GetFullPath(candidate).TrimEnd(System.IO.Path.DirectorySeparatorChar), installRoot.TrimEnd(System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (System.IO.Directory.Exists(candidate) && System.IO.Directory.EnumerateFiles(candidate, ManifestFileName, SearchOption.AllDirectories).Any())
            {
                return candidate;
            }
        }

        return System.IO.Path.Combine(contentRoot, "themes");
    }
}
