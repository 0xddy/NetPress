using System.Text.RegularExpressions;
using NetPress.Contents.Fields;

namespace NetPress.Contents;

/// <summary>内容类型启用的特性。相当于 WordPress <c>register_post_type</c> 的 <c>supports</c>。</summary>
[Flags]
public enum ContentFeature
{
    /// <summary>无。</summary>
    None = 0,

    /// <summary>标题。</summary>
    Title = 1 << 0,

    /// <summary>正文（区块树）。</summary>
    Body = 1 << 1,

    /// <summary>摘要。</summary>
    Excerpt = 1 << 2,

    /// <summary>特色图。</summary>
    FeaturedImage = 1 << 3,

    /// <summary>修订。</summary>
    Revisions = 1 << 4,

    /// <summary>评论。</summary>
    Comments = 1 << 5,

    /// <summary>层级（父子）。</summary>
    Hierarchy = 1 << 6,

    /// <summary>手动排序。</summary>
    Ordering = 1 << 7,

    /// <summary>作者。</summary>
    Author = 1 << 8,

    /// <summary>可置顶（WordPress 的 sticky，只有文章有）。</summary>
    Sticky = 1 << 9,

    /// <summary>编辑器可管理作者自定义的文本键值字段。</summary>
    CustomFields = 1 << 10,

    /// <summary>编辑器私有批注及线程。</summary>
    EditorNotes = 1 << 11,
}

/// <summary>内容状态。状态本身也是注册表（阶段 3），这里是核心预置的几个。</summary>
public static class ContentStatus
{
    /// <summary>草稿。</summary>
    public const string Draft = "draft";

    /// <summary>待审核。</summary>
    public const string Pending = "pending";

    /// <summary>定时发布。</summary>
    public const string Scheduled = "scheduled";

    /// <summary>已发布。</summary>
    public const string Published = "published";

    /// <summary>仅有权限者可见。</summary>
    public const string Private = "private";

    /// <summary>回收站。</summary>
    public const string Trashed = "trashed";

    /// <summary>核心预置的全部状态。</summary>
    public static IReadOnlyList<string> All { get; } = [Draft, Pending, Scheduled, Published, Private, Trashed];

    /// <summary>是否核心预置的状态。</summary>
    /// <param name="status">状态。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    public static bool IsKnown(string? status) => status is not null && All.Contains(status, StringComparer.Ordinal);
}

/// <summary>一个内容类型的定义：名称、特性、URL 规则、分类法。字段与权限随后续阶段加入。</summary>
public sealed record ContentTypeDefinition
{
    /// <summary>类型名，如 <c>post</c>、<c>event</c>：小写字母、数字、连字符，字母开头。</summary>
    public required string Name { get; init; }

    /// <summary>显示名。</summary>
    public required string Label { get; init; }

    /// <summary>单个内容的显示名；未设置时沿用 <see cref="Label"/>。</summary>
    public string ItemLabel { get; init; } = string.Empty;

    /// <summary>启用的特性。</summary>
    public ContentFeature Supports { get; init; } = ContentFeature.Title | ContentFeature.Body;

    /// <summary>是否有前台页面（固定链接与归档）。</summary>
    public bool IsPublic { get; init; }

    /// <summary>固定链接模式，如 <c>/{slug}</c>、<c>/events/{slug}</c>；非公开类型为 <see langword="null"/>。</summary>
    public string? Permalink { get; init; }

    /// <summary>归档页的路径段，如 <c>events</c> → <c>/events</c>；没有归档页为 <see langword="null"/>。</summary>
    public string? Archive { get; init; }

    /// <summary>是否出现在首页的内容列表里（文章是，页面不是）。</summary>
    public bool ShowOnFrontPage { get; init; }

    /// <summary>可用的分类法。</summary>
    public IReadOnlyList<string> Taxonomies { get; init; } = [];

    /// <summary>字段定义，按声明顺序。</summary>
    public IReadOnlyList<FieldDefinition> Fields { get; init; } = [];

    /// <summary>保留多少条修订（不含自动保存）；0 为不限。只在支持修订时有意义。</summary>
    public int RevisionsToKeep { get; init; } = DefaultRevisionsToKeep;

    /// <summary>默认保留的修订数。</summary>
    public const int DefaultRevisionsToKeep = 20;

    /// <summary>共用哪个类型的能力组（相当于 WordPress 的 <c>capability_type</c>）；<see langword="null"/> 为自己一组。</summary>
    public string? CapabilityType { get; init; }

    /// <summary>生效的能力组名。</summary>
    public string EffectiveCapabilityType => CapabilityType ?? Name;

    /// <summary>默认能写并发布自己内容的核心角色。</summary>
    public IReadOnlyList<string> AuthorRoles { get; init; } = ["author"];

    /// <summary>默认只能写自己草稿、不能发布的核心角色。</summary>
    public IReadOnlyList<string> ContributorRoles { get; init; } = ["contributor"];

    /// <summary>注册它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";

    /// <summary>是否在后台侧栏出现（相当于 WordPress 的 <c>show_ui</c>）：出现时自动得到「全部」「新建」与挂接分类法的术语页。</summary>
    public bool ShowInAdmin { get; init; } = true;

    /// <summary>后台菜单项的图标名（规范图标集里的名字，如 <c>calendar</c>）。</summary>
    public string Icon { get; init; } = "posts";

    /// <summary>后台菜单「内容」组里的顺序，越小越靠前（文章 10、页面 20、插件类型缺省 100）。</summary>
    public int MenuOrder { get; init; } = 100;

    /// <summary>后台「新建」项与按钮的文字（如「写文章」）；<see langword="null"/> 为「新建{显示名}」。</summary>
    public string? NewLabel { get; init; }

    /// <summary>挂在哪个后台菜单项下（如 <c>AdminMenuIds.Appearance</c>，相当于 WordPress 的 <c>show_in_menu</c> 给父菜单）：只出一个子项「{显示名}」；<see langword="null"/> 为「内容」组里自成一项（带全部 / 新建 / 分类法子项）。</summary>
    public string? AdminParent { get; init; }

    /// <summary>只用区块编辑器：后台不给经典编辑器与纯文本的切换（样板这类正文就是区块树的类型）。</summary>
    public bool BlockEditorOnly { get; init; }

    /// <summary>某个特性是否启用。</summary>
    /// <param name="feature">特性。</param>
    /// <returns>启用时为 <see langword="true"/>。</returns>
    public bool Has(ContentFeature feature) => (Supports & feature) == feature;

    /// <summary>按名找字段定义。</summary>
    /// <param name="name">字段名。</param>
    /// <returns>定义；没有为 <see langword="null"/>。</returns>
    public FieldDefinition? Field(string name)
    {
        foreach (var field in Fields)
        {
            if (field.Name == name)
            {
                return field;
            }
        }

        return null;
    }
}

/// <summary>流式构造 <see cref="ContentTypeDefinition"/>。</summary>
public sealed class ContentTypeBuilder
{
    private ContentTypeDefinition _definition;

    /// <summary>从已有定义开始构造。</summary>
    /// <param name="definition">起点。</param>
    public ContentTypeBuilder(ContentTypeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _definition = definition;
    }

    /// <summary>当前定义。</summary>
    public ContentTypeDefinition Definition => _definition;

    /// <summary>显示名。</summary>
    /// <param name="label">显示名。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Label(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        _definition = _definition with { Label = label };
        return this;
    }

    /// <summary>设置单个内容的显示名。</summary>
    /// <param name="label">单个内容的显示名。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder ItemLabel(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        _definition = _definition with { ItemLabel = label };
        return this;
    }

    /// <summary>设置启用的特性（整体替换）。</summary>
    /// <param name="features">特性。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Supports(ContentFeature features)
    {
        _definition = _definition with { Supports = features };
        return this;
    }

    /// <summary>开启或关闭一个特性。相当于 WordPress 的 <c>add_post_type_support</c> / <c>remove_post_type_support</c>。</summary>
    /// <param name="feature">特性。</param>
    /// <param name="enabled">是否启用。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Supports(ContentFeature feature, bool enabled)
    {
        _definition = _definition with { Supports = enabled ? _definition.Supports | feature : _definition.Supports & ~feature };
        return this;
    }

    /// <summary>公开到前台：固定链接与可选的归档页。</summary>
    /// <param name="permalink">固定链接模式，必须含 <c>{slug}</c>，如 <c>/events/{slug}</c>。</param>
    /// <param name="archive">归档页路径段，如 <c>events</c>；<see langword="null"/> 表示没有归档页。</param>
    /// <param name="showOnFrontPage">是否进首页列表。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Public(string permalink = "/{slug}", string? archive = null, bool showOnFrontPage = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permalink);
        if (!permalink.StartsWith('/') || !permalink.Contains("{slug}", StringComparison.Ordinal))
        {
            throw new ArgumentException("固定链接模式必须以 / 开头并包含 {slug}，如 /events/{slug}", nameof(permalink));
        }

        if (archive is not null && !ContentTypeNames.IsValidSegment(archive))
        {
            throw new ArgumentException("归档路径段只能是小写字母、数字和连字符", nameof(archive));
        }

        _definition = _definition with { IsPublic = true, Permalink = permalink, Archive = archive, ShowOnFrontPage = showOnFrontPage };
        return this;
    }

    /// <summary>不公开到前台（只在后台与 API 里）。</summary>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Internal()
    {
        _definition = _definition with { IsPublic = false, Permalink = null, Archive = null, ShowOnFrontPage = false };
        return this;
    }

    /// <summary>可用的分类法。</summary>
    /// <param name="taxonomies">分类法名。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Taxonomies(params IReadOnlyList<string> taxonomies)
    {
        ArgumentNullException.ThrowIfNull(taxonomies);
        _definition = _definition with { Taxonomies = [.. taxonomies] };
        return this;
    }

    /// <summary>声明字段（追加到已有字段之后；同名字段报错）。</summary>
    /// <param name="configure">字段声明。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Fields(Action<FieldsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var fields = new List<FieldDefinition>(_definition.Fields);
        configure(new FieldsBuilder(fields));
        _definition = _definition with { Fields = [.. fields] };
        return this;
    }

    /// <summary>去掉一个字段（修改别人的类型时用）。</summary>
    /// <param name="name">字段名。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder RemoveField(string name)
    {
        _definition = _definition with { Fields = [.. _definition.Fields.Where(f => f.Name != name)] };
        return this;
    }

    /// <summary>能力：共用别的类型的能力组，或改默认授予（19「能力」）。</summary>
    /// <param name="shareWith">共用哪个类型的能力组；<see langword="null"/> 为自己一组。</param>
    /// <param name="authors">默认能写并发布自己内容的核心角色；<see langword="null"/> 不改（缺省只有作者）。</param>
    /// <param name="contributors">默认只能写自己草稿的核心角色；<see langword="null"/> 不改（缺省只有投稿者）。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Capabilities(string? shareWith = null, IReadOnlyList<string>? authors = null, IReadOnlyList<string>? contributors = null)
    {
        if (shareWith is not null && !ContentTypeNames.IsValid(shareWith))
        {
            throw new ArgumentException($"能力组名「{shareWith}」不合法", nameof(shareWith));
        }

        _definition = _definition with
        {
            CapabilityType = shareWith,
            AuthorRoles = authors is null ? _definition.AuthorRoles : [.. authors],
            ContributorRoles = contributors is null ? _definition.ContributorRoles : [.. contributors],
        };
        return this;
    }

    /// <summary>后台菜单：图标、顺序、「新建」文字、是否出现（19「后台外壳」）。</summary>
    /// <param name="icon">图标名；<see langword="null"/> 不改。</param>
    /// <param name="order">「内容」组里的顺序；<see langword="null"/> 不改。</param>
    /// <param name="newLabel">「新建」项的文字（如「写文章」）；<see langword="null"/> 不改。</param>
    /// <param name="show">是否在侧栏出现。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Admin(string? icon = null, int? order = null, string? newLabel = null, bool show = true)
    {
        _definition = _definition with
        {
            Icon = icon ?? _definition.Icon,
            MenuOrder = order ?? _definition.MenuOrder,
            NewLabel = newLabel ?? _definition.NewLabel,
            ShowInAdmin = show,
        };
        return this;
    }

    /// <summary>挂到某个后台菜单项下，而不是在「内容」组里自成一项。</summary>
    /// <param name="menuId">父菜单项 ID（如 <c>appearance</c>）；<see langword="null"/> 恢复自成一项。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder AdminParent(string? menuId)
    {
        _definition = _definition with { AdminParent = string.IsNullOrWhiteSpace(menuId) ? null : menuId };
        return this;
    }

    /// <summary>只用区块编辑器。</summary>
    /// <param name="only">是否只用区块编辑器。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder BlockEditorOnly(bool only = true)
    {
        _definition = _definition with { BlockEditorOnly = only };
        return this;
    }

    /// <summary>支持修订并设置保留条数。</summary>
    /// <param name="keep">保留多少条（不含自动保存）；0 为不限。</param>
    /// <returns>构建器。</returns>
    public ContentTypeBuilder Revisions(int keep = ContentTypeDefinition.DefaultRevisionsToKeep)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(keep);
        _definition = _definition with { Supports = _definition.Supports | ContentFeature.Revisions, RevisionsToKeep = keep };
        return this;
    }
}

/// <summary>内容类型名与路径段的规则。</summary>
public static partial class ContentTypeNames
{
    /// <summary>类型名是否合法：小写字母开头，只含小写字母、数字、连字符。</summary>
    /// <param name="name">类型名。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    public static bool IsValid([NotNullWhen(true)] string? name) => name is not null && name.Length <= 50 && Pattern().IsMatch(name);

    /// <summary>路径段是否合法（规则同类型名，允许更长）。</summary>
    /// <param name="segment">路径段。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    public static bool IsValidSegment([NotNullWhen(true)] string? segment) => segment is not null && segment.Length <= 100 && Pattern().IsMatch(segment);

    [GeneratedRegex(@"^[a-z][a-z0-9-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
