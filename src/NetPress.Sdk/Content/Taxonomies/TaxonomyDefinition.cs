using NetPress.Contents.Fields;

namespace NetPress.Contents.Taxonomies;

/// <summary>
/// 一个分类法的定义（17「内容模型的四个概念」）：给内容分组的维度，分层（分类）或扁平（标签），可挂到多个内容类型上；
/// 术语也可以有字段。挂接关系两边都能声明：分类法的 <see cref="ContentTypes"/>，或内容类型的 <c>Taxonomies</c>，取并集。
/// </summary>
public sealed record TaxonomyDefinition
{
    /// <summary>分类法名：小写字母开头，只含小写字母、数字、连字符，如 <c>category</c>、<c>tag</c>、<c>event-category</c>。</summary>
    public required string Name { get; init; }

    /// <summary>显示名：页面标题、菜单、编辑页的框标题、列表的列名（WordPress 的分类法名 <c>name</c>，如「分类目录」）。</summary>
    public string Label { get; init; } = "";

    /// <summary>短语里用的名词：「添加分类」「所有分类」「搜索分类」「父级分类」里的「分类」（WordPress 的分类目录在这些短语里说「分类」）；空时同 <see cref="Label"/>。</summary>
    public string ItemLabel { get; init; } = "";

    /// <summary>默认术语（同 WordPress 的「默认文章分类」与 <c>register_taxonomy</c> 的 <c>default_term</c>）；没有为 <see langword="null"/>。</summary>
    public TaxonomyDefaultTerm? DefaultTerm { get; init; }

    /// <summary>是否分层（术语可有父术语）。</summary>
    public bool Hierarchical { get; init; }

    /// <summary>是否有前台术语归档页。</summary>
    public bool IsPublic { get; init; }

    /// <summary>是否在后台提供通用的术语菜单、编辑面板和列表控件。</summary>
    public bool ShowInAdmin { get; init; } = true;

    /// <summary>是否提供标签云选择入口；未指定时沿用 <see cref="ShowInAdmin"/>，不限制已有区块的渲染。</summary>
    public bool? ShowTagCloud { get; init; }

    /// <summary>是否在后台内容列表页提供该分类法的筛选下拉；未指定时仅分层分类法（<see cref="Hierarchical"/>）提供，扁平分类法（如标签）仍可通过 URL 与列表术语链接筛选。</summary>
    public bool? FilterInList { get; init; }

    /// <summary>术语归档的路径段，如 <c>category</c> → <c>/category/{slug}</c>；不公开为 <see langword="null"/>。</summary>
    public string? Archive { get; init; }

    /// <summary>挂到哪些内容类型上（内容类型自己声明的 <c>Taxonomies</c> 同样算）。</summary>
    public IReadOnlyList<string> ContentTypes { get; init; } = [];

    /// <summary>术语的字段定义。</summary>
    public IReadOnlyList<FieldDefinition> Fields { get; init; } = [];

    /// <summary>注册它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";

    /// <summary>按名找字段定义。</summary>
    /// <param name="name">字段名。</param>
    /// <returns>定义；没有为 <see langword="null"/>。</returns>
    public FieldDefinition? Field(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var field in Fields)
        {
            if (field.Name == name)
            {
                return field;
            }
        }

        return null;
    }

    /// <summary>是否挂在某个内容类型上。</summary>
    /// <param name="type">内容类型定义。</param>
    /// <returns>挂着为 <see langword="true"/>。</returns>
    public bool AppliesTo(ContentTypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return ContentTypes.Contains(type.Name, StringComparer.Ordinal) || type.Taxonomies.Contains(Name, StringComparer.Ordinal);
    }
}

/// <summary>分类法的流式构建器。</summary>
public sealed class TaxonomyBuilder
{
    private TaxonomyDefinition _definition;

    /// <summary>从一份定义开始。</summary>
    /// <param name="definition">定义。</param>
    public TaxonomyBuilder(TaxonomyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _definition = definition;
    }

    /// <summary>当前定义。</summary>
    public TaxonomyDefinition Definition => _definition;

    /// <summary>由专用控件管理此分类法。</summary>
    public TaxonomyBuilder HideFromAdmin()
    {
        _definition = _definition with { ShowInAdmin = false };
        return this;
    }

    /// <summary>指定是否出现在标签云的分类法选择器中。</summary>
    /// <param name="show">是否提供标签云入口。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder TagCloud(bool show = true)
    {
        _definition = _definition with { ShowTagCloud = show };
        return this;
    }

    /// <summary>指定是否在后台内容列表页提供该分类法的筛选下拉（未调用时默认仅分层分类法提供）。</summary>
    /// <param name="show">是否提供列表筛选下拉。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder FilterInList(bool show = true)
    {
        _definition = _definition with { FilterInList = show };
        return this;
    }

    /// <summary>显示名。</summary>
    /// <param name="label">显示名。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder Label(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        _definition = _definition with { Label = label };
        return this;
    }

    /// <summary>短语里用的名词（「添加分类」「所有分类」里的「分类」）；不设时同显示名。</summary>
    /// <param name="label">名词。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder ItemLabel(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        _definition = _definition with { ItemLabel = label };
        return this;
    }

    /// <summary>
    /// 默认术语：站点里总有这一条（没有就按站点语言的名称建）；挂着这个分类法的内容保存时一个术语都没选就挂上它；它不能删；
    /// 删别的术语时只挂着那一条的内容改挂它。站点设置可以换成别的术语（设置 → 撰写）。
    /// </summary>
    /// <param name="slug">缺省术语的 slug：小写字母开头，只含小写字母、数字、连字符，如 <c>uncategorized</c>。</param>
    /// <param name="name">缺省名称（站点语言在 <paramref name="names"/> 里找不到时用）。</param>
    /// <param name="names">各语言的名称：键是区域性（<c>zh-TW</c>）或语言（<c>en</c>）。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder DefaultTerm(string slug, string name, IReadOnlyDictionary<string, string>? names = null)
    {
        if (!ContentTypeNames.IsValidSegment(slug))
        {
            throw new ArgumentException($"默认术语的 slug「{slug}」不合法：小写字母开头，只能含小写字母、数字、连字符", nameof(slug));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _definition = _definition with
        {
            DefaultTerm = new TaxonomyDefaultTerm(slug, name)
            {
                Names = names is null ? TaxonomyDefaultTerm.NoNames : new Dictionary<string, string>(names, StringComparer.OrdinalIgnoreCase),
            },
        };
        return this;
    }

    /// <summary>分层（术语可有父术语）。</summary>
    /// <param name="hierarchical">是否分层。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder Hierarchical(bool hierarchical = true)
    {
        _definition = _definition with { Hierarchical = hierarchical };
        return this;
    }

    /// <summary>公开：术语归档在 <c>/{archive}/{slug}</c>。</summary>
    /// <param name="archive">路径段。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder Public(string archive)
    {
        if (!ContentTypeNames.IsValidSegment(archive))
        {
            throw new ArgumentException($"归档路径段「{archive}」不合法：小写字母开头，只能含小写字母、数字、连字符", nameof(archive));
        }

        _definition = _definition with { IsPublic = true, Archive = archive };
        return this;
    }

    /// <summary>不公开：没有术语归档页。</summary>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder Internal()
    {
        _definition = _definition with { IsPublic = false, Archive = null };
        return this;
    }

    /// <summary>挂到这些内容类型上（累加）。</summary>
    /// <param name="types">内容类型名。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder For(params IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        _definition = _definition with { ContentTypes = [.. _definition.ContentTypes.Union(types, StringComparer.Ordinal)] };
        return this;
    }

    /// <summary>声明术语字段（累加；同名覆盖）。</summary>
    /// <param name="configure">配置。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder Fields(Action<FieldsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var fields = new List<FieldDefinition>(_definition.Fields);
        configure(new FieldsBuilder(fields));
        _definition = _definition with { Fields = [.. fields] };
        return this;
    }

    /// <summary>去掉一个术语字段。</summary>
    /// <param name="name">字段名。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder RemoveField(string name)
    {
        _definition = _definition with { Fields = [.. _definition.Fields.Where(f => f.Name != name)] };
        return this;
    }
}

/// <summary>分类法的默认术语声明（见 <see cref="TaxonomyBuilder.DefaultTerm"/>）。站点实际用哪一条由设置决定，经 <see cref="ITermStore.DefaultAsync"/> 取。</summary>
/// <param name="Slug">缺省术语的 slug。</param>
/// <param name="Name">缺省名称。</param>
public sealed record TaxonomyDefaultTerm(string Slug, string Name)
{
    /// <summary>没有译名。</summary>
    public static IReadOnlyDictionary<string, string> NoNames { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>各语言的名称：键是区域性（<c>zh-TW</c>）或语言（<c>en</c>），不分大小写。</summary>
    public IReadOnlyDictionary<string, string> Names { get; init; } = NoNames;

    /// <summary>按站点语言取名称：先找完整区域性（<c>en-GB</c>），再找语言（<c>en</c>），都没有用 <see cref="Name"/>。</summary>
    /// <param name="locale">站点语言，如 <c>zh-CN</c>。</param>
    /// <returns>名称。</returns>
    public string NameFor(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return Name;
        }

        if (Names.TryGetValue(locale, out var exact))
        {
            return exact;
        }

        var dash = locale.IndexOf('-', StringComparison.Ordinal);
        return dash > 0 && Names.TryGetValue(locale[..dash], out var language) ? language : Name;
    }

    /// <summary>按值比较（译名按内容比）。</summary>
    /// <param name="other">另一份声明。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(TaxonomyDefaultTerm? other) =>
        other is not null && Slug == other.Slug && Name == other.Name
        && Names.Count == other.Names.Count && Names.All(p => other.Names.TryGetValue(p.Key, out var value) && value == p.Value);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Slug, Name, Names.Count);
}

/// <summary>分类法注册表：核心预置由文章模块注册的分类与标签；插件在 <c>Configure</c> 里加自己的。冻结后只读。</summary>
public interface ITaxonomyRegistry : IRegistry
{
    /// <summary>全部分类法。</summary>
    IReadOnlyList<TaxonomyDefinition> All { get; }

    /// <summary>注册一个分类法；同名已存在则失败。</summary>
    /// <param name="name">分类法名。</param>
    /// <param name="configure">配置。</param>
    void Add(string name, Action<TaxonomyBuilder> configure);

    /// <summary>修改已有分类法（比如把自己的内容类型挂上去）；不存在则忽略并告警。</summary>
    /// <param name="name">分类法名。</param>
    /// <param name="configure">配置。</param>
    void Modify(string name, Action<TaxonomyBuilder> configure);

    /// <summary>按名查找。</summary>
    /// <param name="name">分类法名。</param>
    /// <returns>定义；没有为 <see langword="null"/>。</returns>
    TaxonomyDefinition? Find(string name);

    /// <summary>按名取得。</summary>
    /// <param name="name">分类法名。</param>
    /// <returns>定义。</returns>
    /// <exception cref="KeyNotFoundException">没有注册。</exception>
    TaxonomyDefinition Get(string name);

    /// <summary>挂在某个内容类型上的分类法，按注册顺序。</summary>
    /// <param name="type">内容类型定义。</param>
    /// <returns>分类法。</returns>
    IReadOnlyList<TaxonomyDefinition> ForContentType(ContentTypeDefinition type);
}
