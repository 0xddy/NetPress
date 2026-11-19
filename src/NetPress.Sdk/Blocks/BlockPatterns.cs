using System.Text.Json;
using NetPress.Contents;

namespace NetPress.Blocks;

/// <summary>样板从哪来。</summary>
public enum BlockPatternSource
{
    /// <summary>插件（或核心）在 <see cref="Plugin.Configure"/> 里登记，或插件目录下的 <c>patterns/*.json</c>。</summary>
    Plugin,

    /// <summary>当前主题（含父主题）的 <c>patterns/*.json</c>，带 <c>title</c> 的才进插入器。</summary>
    Theme,

    /// <summary>用户在后台或编辑器里存的样板（内容类型 <see cref="PatternContent.Type"/>）。</summary>
    User,

    /// <summary>WordPress.org 样板目录中标为 Core 的样板。</summary>
    WordPressCore,

    /// <summary>WordPress.org 样板目录中标为 Featured 的样板。</summary>
    WordPressFeatured,
}

/// <summary>
/// 一个样板：一段预先排好的区块树，插入器的「样板」页签里点一下就插进来。相当于 WordPress 的 <c>register_block_pattern</c> 登记的样板。
/// 插件与主题的样板插进来是一份副本；用户样板可以是同步的（插进来是 <see cref="PatternContent.RefBlock"/> 引用，改一处处处变）。
/// </summary>
public sealed record BlockPattern
{
    /// <summary>名字：<c>命名空间/名字</c>，如 <c>aurora/hero</c>；用户样板是 <c>user/{内容 ID}</c>。</summary>
    public required string Name { get; init; }

    /// <summary>显示名。</summary>
    public required string Title { get; init; }

    /// <summary>一句话说明；插入器里做提示与搜索。</summary>
    public string? Description { get; init; }

    /// <summary>分类名（<see cref="BlockPatternCategory.Name"/>）。</summary>
    public IReadOnlyList<string> Categories { get; init; } = [];

    /// <summary>搜索关键词。</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>只在这些内容类型的编辑器里出现（相当于 WordPress 的 <c>postTypes</c>）；空为不限。</summary>
    public IReadOnlyList<string> ContentTypes { get; init; } = [];

    /// <summary>适配的区块或模板区域，例如 core/template-part/navigation-overlay。</summary>
    public IReadOnlyList<string> BlockTypes { get; init; } = [];

    /// <summary>可以使用此样板替换整页设计的模板类型，例如 <c>home</c>。</summary>
    public IReadOnlyList<string> TemplateTypes { get; init; } = [];

    /// <summary>缩略预览的排版宽度（CSS 像素）；为空时使用编辑器默认值。</summary>
    public int? ViewportWidth { get; init; }

    /// <summary>目录默认排序使用的原始相对路径；为空时使用样板名。</summary>
    public string? CatalogOrderKey { get; init; }

    /// <summary>是否出现在插入器里；<see langword="false"/> 的只给模板用（<c>{% blocks 'pattern:名字' %}</c>）。</summary>
    public bool Inserter { get; init; } = true;

    /// <summary>区块树。</summary>
    public required BlockTree Content { get; init; }

    /// <summary>来源。</summary>
    public BlockPatternSource Source { get; init; } = BlockPatternSource.Plugin;

    /// <summary>登记者：插件 ID、主题 ID；用户样板为空。</summary>
    public string Owner { get; init; } = "";

    /// <summary>用户样板的内容 ID；别的来源为 <see langword="null"/>。</summary>
    public long? ContentId { get; init; }

    /// <summary>是否同步样板（只有用户样板可以是）。</summary>
    public bool Synced { get; init; }
}

/// <summary>样板分类。相当于 WordPress 的 <c>register_block_pattern_category</c>。</summary>
/// <param name="Name">分类名。插件注册使用小写字母、数字、连字符，主题可保留上游分类标识。</param>
/// <param name="Label">显示名。</param>
/// <param name="Description">说明。</param>
public sealed record BlockPatternCategory(string Name, string Label, string? Description = null)
{
    /// <summary>资源所属插件，空值使用核心资源。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>
/// 样板注册表（<c>shell.Patterns</c>）：插件在 <c>Configure</c> 里登记样板与分类，同名只能登记一次，想换先 <see cref="Remove"/>。冻结后只读。
/// 插件目录下的 <c>patterns/*.json</c> 自动登记到该插件名下（名字 <c>{插件 ID}/{文件名}</c>）；主题与用户的样板不在这里，运行期由 <see cref="IBlockPatterns"/> 汇总。
/// </summary>
public interface IBlockPatternRegistry : IRegistry
{
    /// <summary>全部样板，按登记顺序。</summary>
    IReadOnlyList<BlockPattern> All { get; }

    /// <summary>全部分类，按登记顺序。</summary>
    IReadOnlyList<BlockPatternCategory> Categories { get; }

    /// <summary>按名字找。</summary>
    /// <param name="name">样板名。</param>
    /// <returns>样板；没有为 <see langword="null"/>。</returns>
    BlockPattern? Find(string name);

    /// <summary>登记一个样板（<see cref="BlockPattern.Owner"/> 由注册表按登记者填）。相当于 WordPress 的 <c>register_block_pattern</c>。</summary>
    /// <param name="pattern">样板。</param>
    void Add(BlockPattern pattern);

    /// <summary>移除一个样板（核心与别的插件登记的也能移除）。相当于 WordPress 的 <c>unregister_block_pattern</c>。</summary>
    /// <param name="name">样板名。</param>
    /// <returns>是否存在并移除。</returns>
    bool Remove(string name);

    /// <summary>登记一个分类；同名的已有就报错。</summary>
    /// <param name="category">分类。</param>
    void AddCategory(BlockPatternCategory category);

    /// <summary>移除一个分类（用到它的样板不动，只是插入器里不再按它分组）。</summary>
    /// <param name="name">分类名。</param>
    /// <returns>是否存在并移除。</returns>
    bool RemoveCategory(string name);
}

/// <summary>
/// 接入 <see cref="IBlockPatterns"/> 的样板来源（Shell 服务，可以有多个）：主题子系统用它交出当前主题的 <c>patterns/*.json</c>。
/// 插件一般不用它，直接登记到 <see cref="IBlockPatternRegistry"/>。
/// </summary>
public interface IBlockPatternSource
{
    /// <summary>这个来源现在有的样板。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>样板。</returns>
    ValueTask<IReadOnlyList<BlockPattern>> GetPatternsAsync(CancellationToken cancellationToken = default);

    /// <summary>这个来源声明的分类。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分类。</returns>
    ValueTask<IReadOnlyList<BlockPatternCategory>> GetCategoriesAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult<IReadOnlyList<BlockPatternCategory>>([]);
}

/// <summary>为块插入器提供可按需加载的 WordPress.org 样板目录。</summary>
public interface IBlockPatternDirectory
{
    /// <summary>活动主题是否启用远程目录。</summary>
    bool Enabled { get; }

    /// <summary>读取指定编辑语言的目录。暂时无法获取的远程来源返回空列表。</summary>
    /// <param name="locale">编辑界面语言。</param>
    /// <param name="cancellationToken">取消等待的令牌。</param>
    /// <returns>可以作为副本插入的样板。</returns>
    ValueTask<IReadOnlyList<BlockPattern>> GetPatternsAsync(string locale, CancellationToken cancellationToken = default);
}

/// <summary>运行期的样板汇总（请求作用域）：注册表 + 各个 <see cref="IBlockPatternSource"/>（主题）+ 已发布的用户样板。编辑器的插入器与 REST 读它。</summary>
public interface IBlockPatterns
{
    /// <summary>插入器里能用的样板：插件、主题、用户，各自按登记 / 文件名 / 标题排序；<see cref="BlockPattern.Inserter"/> 为假的不在里面。</summary>
    /// <param name="contentType">正在编辑的内容类型；给了就去掉 <see cref="BlockPattern.ContentTypes"/> 不含它的；空为不筛。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>样板。</returns>
    ValueTask<IReadOnlyList<BlockPattern>> ListAsync(string? contentType = null, CancellationToken cancellationToken = default);

    /// <summary>分类：登记的分类，加上用户样板分类法（<see cref="PatternContent.CategoryTaxonomy"/>）里登记表没有的术语。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分类。</returns>
    ValueTask<IReadOnlyList<BlockPatternCategory>> CategoriesAsync(CancellationToken cancellationToken = default);
}

/// <summary>用户样板的约定：内容类型、分类法、同步字段、引用区块。相当于 WordPress 的 <c>wp_block</c>、<c>wp_pattern_category</c>、<c>wp_pattern_sync_status</c>、<c>core/block</c>。</summary>
public static class PatternContent
{
    /// <summary>内容类型名。</summary>
    public const string Type = "pattern";

    /// <summary>样板分类法名。</summary>
    public const string CategoryTaxonomy = "pattern-category";

    /// <summary>同步状态字段名。</summary>
    public const string SyncStatusField = "sync_status";

    /// <summary>同步状态：同步（缺省）。</summary>
    public const string Synced = "synced";

    /// <summary>同步状态：不同步（插进去是副本）。</summary>
    public const string Unsynced = "unsynced";

    /// <summary>同步样板的引用区块名；属性 <c>ref</c> 是样板的内容 ID。</summary>
    public const string RefBlock = "core/pattern-ref";

    /// <summary>用户样板名的命名空间：<c>user/{内容 ID}</c>。</summary>
    public const string UserNamespace = "user";

    /// <summary>一条样板内容是不是同步的：字段 <see cref="SyncStatusField"/> 不是 <see cref="Unsynced"/> 就是。</summary>
    /// <param name="content">样板内容。</param>
    /// <returns>同步时为 <see langword="true"/>。</returns>
    public static bool IsSynced(Content content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return !(content.Fields.TryGetValue(SyncStatusField, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() == Unsynced);
    }
}

/// <summary>
/// 样板文件（插件与主题的 <c>patterns/*.json</c>）：一棵区块树（<c>v</c>、<c>blocks</c>）加几个可选的元数据键——
/// <c>title</c>、<c>description</c>、<c>categories</c>、<c>keywords</c>、<c>contentTypes</c>、<c>blockTypes</c>、<c>templateTypes</c>、<c>viewportWidth</c>、<c>catalogOrderKey</c>、<c>inserter</c>。
/// 有 <c>title</c> 的进插入器；没有的只给模板用（<c>{% blocks 'pattern:名字' %}</c>）。
/// </summary>
public static class BlockPatternFiles
{
    /// <summary>读一个样板文件。</summary>
    /// <param name="json">文件内容。</param>
    /// <param name="name">样板名（<c>{插件或主题 ID}/{相对 patterns/ 的路径，不带 .json}</c>）。</param>
    /// <param name="source">来源。</param>
    /// <param name="owner">插件或主题 ID。</param>
    /// <returns>样板；没有 <c>title</c> 为 <see langword="null"/>。</returns>
    /// <exception cref="JsonException">不是合法的区块树。</exception>
    public static BlockPattern? Read(string json, string name, BlockPatternSource source, string owner)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(owner);
        var tree = BlockTree.Parse(json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(title.GetString()))
        {
            return null;
        }

        var templateMetadata = !root.TryGetProperty("templateTypes", out _) &&
            root.TryGetProperty("upstream", out var upstream) && upstream.ValueKind == JsonValueKind.Object ? upstream : root;
        return new BlockPattern
        {
            Name = name,
            Title = title.GetString()!.Trim(),
            Description = root.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String ? description.GetString() : null,
            Categories = Strings(root, "categories"),
            Keywords = Strings(root, "keywords"),
            BlockTypes = Strings(root, "blockTypes"),
            TemplateTypes = Strings(templateMetadata, "templateTypes"),
            ContentTypes = Strings(root, "contentTypes"),
            ViewportWidth = root.TryGetProperty("viewportWidth", out var width) && width.ValueKind == JsonValueKind.Number && width.TryGetInt32(out var pixels) && pixels > 0 ? pixels : null,
            CatalogOrderKey = root.TryGetProperty("catalogOrderKey", out var orderKey) && orderKey.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(orderKey.GetString()) ? orderKey.GetString() : null,
            Inserter = !root.TryGetProperty("inserter", out var inserter) || inserter.ValueKind != JsonValueKind.False,
            Content = tree,
            Source = source,
            Owner = owner,
        };
    }

    private static string[] Strings(JsonElement root, string property)
        => root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(static v => v.ValueKind == JsonValueKind.String).Select(static v => v.GetString()!.Trim()).Where(static v => v.Length > 0).Distinct(StringComparer.Ordinal)]
            : [];
}
