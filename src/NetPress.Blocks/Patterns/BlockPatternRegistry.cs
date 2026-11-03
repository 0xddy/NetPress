using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Shells;
using NetPress.Localization;

namespace NetPress.Blocks.Patterns;

/// <summary>核心的样板注册表，每个 Shell 一份；冻结后只读。</summary>
public sealed partial class BlockPatternRegistry : IBlockPatternRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<BlockPattern> _patterns = [];
    private readonly List<BlockPatternCategory> _categories = [];

    /// <inheritdoc />
    public string Name => "block-patterns";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<BlockPattern> All => _patterns;

    /// <inheritdoc />
    public IReadOnlyList<BlockPatternCategory> Categories => _categories;

    /// <summary>样板名是否合法：<c>命名空间/名字</c>，名字部分可以带 <c>/</c>（主题与插件 <c>patterns/</c> 下的子目录）。</summary>
    /// <param name="name">样板名。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    public static bool IsValidName(string? name) => name is not null && name.Length <= 200 && PatternName().IsMatch(name);

    /// <inheritdoc />
    public BlockPattern? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _patterns.Find(p => p.Name == name);
    }

    /// <inheritdoc />
    public void Add(BlockPattern pattern) => Add(RegistrySet.CorePluginId, pattern);

    /// <inheritdoc />
    public bool Remove(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        EnsureWritable();
        return _patterns.RemoveAll(p => p.Name == name) > 0;
    }

    /// <inheritdoc />
    public void AddCategory(BlockPatternCategory category)
    {
        ArgumentNullException.ThrowIfNull(category);
        EnsureWritable();
        if (!CategoryName().IsMatch(category.Name ?? ""))
        {
            throw new ArgumentException($"样板分类名「{category.Name}」不合法：小写字母开头，只能含小写字母、数字、连字符", nameof(category));  // i18n: ignore
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(category.Label);
        if (_categories.Exists(c => c.Name == category.Name))
        {
            throw new InvalidOperationException($"样板分类 {category.Name} 已登记");  // i18n: ignore
        }

        _categories.Add(category);
    }

    /// <inheritdoc />
    public bool RemoveCategory(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        EnsureWritable();
        return _categories.RemoveAll(c => c.Name == name) > 0;
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    internal void Add(string pluginId, BlockPattern pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        EnsureWritable();
        if (!IsValidName(pattern.Name) || pattern.Name.StartsWith(PatternContent.UserNamespace + "/", StringComparison.Ordinal))
        {
            throw new ArgumentException($"样板名「{pattern.Name}」不合法：命名空间/名字，小写字母开头，只能含小写字母、数字、连字符（user/ 留给用户样板）", nameof(pattern));  // i18n: ignore
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(pattern.Title);
        if (_patterns.Find(p => p.Name == pattern.Name) is { } existing)
        {
            throw new InvalidOperationException($"样板 {pattern.Name} 已由 {existing.Owner} 登记");  // i18n: ignore
        }

        // 插件登记的样板只能是副本：同步是用户样板的事
        _patterns.Add(pattern with { Owner = pluginId, Source = BlockPatternSource.Plugin, ContentId = null, Synced = false });
    }

    private void EnsureWritable()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("样板注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记或移除");  // i18n: ignore
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9.-]*/[a-z0-9][a-z0-9_/-]*$")]
    private static partial Regex PatternName();

    [GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial Regex CategoryName();

    private sealed class PluginView(BlockPatternRegistry core, string pluginId) : IBlockPatternRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<BlockPattern> All => core.All;

        public IReadOnlyList<BlockPatternCategory> Categories => core.Categories;

        public BlockPattern? Find(string name) => core.Find(name);

        public void Add(BlockPattern pattern) => core.Add(pluginId, pattern);

        public bool Remove(string name) => core.Remove(name);

        public void AddCategory(BlockPatternCategory category) => core.AddCategory(category with { PluginId = pluginId });

        public bool RemoveCategory(string name) => core.RemoveCategory(name);
    }
}

/// <summary>
/// 把样板注册表交给每个 Shell：先登记核心分类（名字照 WordPress 核心的样板分类），再扫每个插件目录下的 <c>patterns/**/*.json</c>，
/// 带 <c>title</c> 的登记到该插件名下（<c>{插件 ID}/{相对路径}</c>）。某个文件坏了只记日志并跳过。
/// </summary>
internal sealed class BlockPatternRegistryContributor : IShellRegistryContributor
{
    /// <summary>插件与主题放样板文件的目录名。</summary>
    internal const string Folder = "patterns";

    /// <summary>核心样板分类。</summary>
    internal static IReadOnlyList<BlockPatternCategory> CoreCategories { get; } =
    [
        new("featured", I18n.Mark("BlockPatternRegistry.Featured")),
        new("text", I18n.Mark("BlockPatternRegistry.Text")),
        new("banner", I18n.Mark("BlockPatternRegistry.Banner")),
        new("call-to-action", I18n.Mark("BlockPatternRegistry.CallToAction")),
        new("columns", I18n.Mark("ThemeSettings.Columns")),
        new("gallery", I18n.Mark("Gallery.Gallery")),
        new("header", I18n.Mark("BlockPatternRegistry.Header")),
        new("footer", I18n.Mark("BlockPatternRegistry.Footer")),
        new("about", I18n.Mark("BlockPatternRegistry.About")),
        new("contact", I18n.Mark("BlockPatternRegistry.Contact")),
        new("posts", I18n.Mark("Linkoptions.Posts")),
        new("navigation", I18n.Mark("CommandPalette.Navigation")),
    ];

    /// <summary>
    /// 核心样板：查询循环要先有文章模板、模板里再放文章区块才看得见东西，编辑器（以后照 WordPress 重做之前）没有专门的「选一种版式」界面，
    /// 所以给几个排好的查询循环，从插入器的「样板」页签插。
    /// </summary>
    internal static IReadOnlyList<BlockPattern> CorePatterns { get; } =
    [
        new()
        {
            Name = "core/query-posts",
            Title = I18n.Mark("BlockPatternRegistry.PostListTitleDateAndExcerpt"),
            Description = I18n.Mark("BlockPatternRegistry.TheLatestPostsEachWithATitleLinkingToThe"),
            Categories = ["posts"],
            Keywords = [I18n.Mark("BlockPatternRegistry.QueryLoop"), I18n.Mark("BlockPatternRegistry.LatestPosts"), "query"],
            Content = BlockTree.Parse("""
                { "v": 1, "blocks": [ { "type": "core/query", "attrs": { "perPage": 5 }, "children": [
                  { "type": "core/post-template", "children": [
                    { "type": "core/post-title", "attrs": { "level": 3, "isLink": true } },
                    { "type": "core/post-date" },
                    { "type": "core/post-excerpt" }
                  ] }
                ] } ] }
                """),
        },
        new()
        {
            Name = "core/query-grid",
            Title = I18n.Mark("BlockPatternRegistry.PostListFeaturedImageAndTitle"),
            Description = I18n.Mark("BlockPatternRegistry.TheLatestPostsEachWithAFeaturedImageAndA"),
            Categories = ["posts"],
            Keywords = [I18n.Mark("BlockPatternRegistry.QueryLoop"), I18n.Mark("BlockPatternRegistry.MediaText"), "query"],
            Content = BlockTree.Parse("""
                { "v": 1, "blocks": [ { "type": "core/query", "attrs": { "perPage": 6 }, "children": [
                  { "type": "core/post-template", "attrs": { "className": "is-grid" }, "children": [
                    { "type": "core/post-featured-image", "attrs": { "size": "medium", "isLink": true } },
                    { "type": "core/post-title", "attrs": { "level": 3, "isLink": true } }
                  ] }
                ] } ] }
                """),
        },
        .. NavigationOverlayPatterns.All,
    ];

    public void AddRegistries(RegistrySet registries, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(registries);
        ArgumentNullException.ThrowIfNull(context);
        var registry = new BlockPatternRegistry();
        registries.Add(typeof(IBlockPatternRegistry), registry, RegistrySet.CorePluginId);
        foreach (var category in CoreCategories)
        {
            registry.AddCategory(category);
        }

        foreach (var pattern in CorePatterns)
        {
            registry.Add(pattern);
        }

        var log = context.HostServices.GetService<ILoggerFactory>()?.CreateLogger<BlockPatternRegistry>();
        foreach (var plugin in context.Plugins)
        {
            if (plugin.Directory is not { Length: > 0 } root || !Directory.Exists(Path.Combine(root, Folder)))
            {
                continue;
            }

            foreach (var (name, path) in ReadFolder(Path.Combine(root, Folder), plugin.Id))
            {
                try
                {
                    if (BlockPatternFiles.Read(File.ReadAllText(path), name, BlockPatternSource.Plugin, plugin.Id) is { } pattern)
                    {
                        registry.Add(plugin.Id, pattern);
                    }
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or IOException)
                {
                    BlocksLog.PatternSkipped(log, path, ex.Message);
                }
            }
        }
    }

    /// <summary>列一个 <c>patterns/</c> 目录：每个 <c>.json</c> 一条（名字 <c>{owner}/{相对路径，不带 .json，分隔符换成 /}</c>），按路径排序。</summary>
    /// <param name="folder">目录。</param>
    /// <param name="owner">插件或主题 ID。</param>
    /// <returns>名字与路径。</returns>
    internal static IEnumerable<(string Name, string Path)> ReadFolder(string folder, string owner)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/');
            yield return ($"{owner}/{relative[..^".json".Length]}", file);
        }
    }
}
