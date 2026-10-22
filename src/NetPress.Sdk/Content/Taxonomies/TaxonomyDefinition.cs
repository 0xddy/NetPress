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

    /// <summary>显示名。</summary>
    public string Label { get; init; } = "";

    /// <summary>是否分层（术语可有父术语）。</summary>
    public bool Hierarchical { get; init; }

    /// <summary>是否有前台术语归档页。</summary>
    public bool IsPublic { get; init; }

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

    /// <summary>显示名。</summary>
    /// <param name="label">显示名。</param>
    /// <returns>构建器。</returns>
    public TaxonomyBuilder Label(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        _definition = _definition with { Label = label };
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
        _definition = _definition with { Fields = fields };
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
