using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>
/// <see cref="IThemeFileCatalog"/>：按主题链（子 → 父）扫目录里可覆盖的模板文件，再补上核心兜底里还没被遮住的那些，
/// 并标出这个主题已经有覆盖的路径。路径范围与 <see cref="ITemplateOverrideStore"/> 一致（<see cref="TemplateValidator.AllowedPaths"/>）。请求作用域（要读用户覆盖）。
/// </summary>
public sealed class ThemeFileCatalog : IThemeFileCatalog
{
    // 核心兜底模板是嵌入资源，一次扫完整个进程都不变
    private static readonly EmbeddedTemplateProvider CoreTemplates = new();

    private readonly ThemeDirectory _directory;
    private readonly ITemplateOverrideStore _overrides;

    /// <summary>创建清单。</summary>
    /// <param name="directory">主题目录。</param>
    /// <param name="overrides">用户覆盖的存储。</param>
    public ThemeFileCatalog(ThemeDirectory directory, ITemplateOverrideStore overrides)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(overrides);
        _directory = directory;
        _overrides = overrides;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ThemeFile>> ListAsync(string themeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var chain = Chain(themeId);
        if (chain.Count == 0)
        {
            return [];
        }

        var overridden = new HashSet<string>((await _overrides.ListAsync(themeId, cancellationToken)).Select(static o => o.Path), StringComparer.Ordinal);
        var files = new Dictionary<string, ThemeFile>(StringComparer.Ordinal);
        for (var i = 0; i < chain.Count; i++)
        {
            var theme = chain[i];
            var layer = i == 0 ? ThemeFileLayer.Theme : ThemeFileLayer.Parent;
            foreach (var path in Enumerate(theme.Directory))
            {
                // 子主题的同名文件遮住父主题的，层按遮住它的那一个算
                _ = files.TryAdd(path, new ThemeFile(path, layer, theme.Id, overridden.Contains(path)));
            }
        }

        foreach (var path in CoreTemplates.Paths)
        {
            if (TemplateValidator.IsAllowedPath(path))
            {
                _ = files.TryAdd(path, new ThemeFile(path, ThemeFileLayer.Core, null, overridden.Contains(path)));
            }
        }

        // 覆盖了主题里本来没有的路径（手输出来的新模板）：也要列出来，否则后台看不见它
        foreach (var path in overridden)
        {
            _ = files.TryAdd(path, new ThemeFile(path, ThemeFileLayer.Theme, themeId, true));
        }

        return [.. files.Values.OrderBy(static f => f.Path, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public async Task<string?> ReadAsync(string themeId, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var normalized = LayeredFileProvider.Normalize(path ?? "");
        if (!TemplateValidator.IsAllowedPath(normalized))
        {
            return null;
        }

        foreach (var theme in Chain(themeId))
        {
            var full = Path.Combine(theme.Directory, normalized.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full))
            {
                return await File.ReadAllTextAsync(full, cancellationToken);
            }
        }

        var core = CoreTemplates.GetFileInfo(normalized);
        if (!core.Exists)
        {
            return null;
        }

        using var stream = core.CreateReadStream();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private IReadOnlyList<ThemeInfo> Chain(string themeId)
    {
        try
        {
            return _directory.ResolveChain(themeId);
        }
        catch (InvalidOperationException)
        {
            // 父主题缺失或成环：只当这个主题自己在
            return _directory.Find(themeId) is { } theme ? [theme] : [];
        }
    }

    private static IEnumerable<string> Enumerate(string themeDirectory)
    {
        foreach (var (prefix, extension) in TemplateValidator.AllowedPaths)
        {
            var root = Path.Combine(themeDirectory, prefix.TrimEnd('/'));
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*" + extension, SearchOption.AllDirectories))
            {
                var relative = prefix + Path.GetRelativePath(root, file).Replace('\\', '/');
                if (TemplateValidator.IsAllowedPath(relative))
                {
                    yield return relative;
                }
            }
        }
    }
}
