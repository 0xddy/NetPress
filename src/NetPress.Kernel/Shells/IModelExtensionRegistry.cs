using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;

namespace NetPress.Kernel.Shells;

/// <summary>支持在 <see cref="Plugin.Configure"/> 结束后锁定结构进入内容模型扩展阶段的注册表。</summary>
public interface IModelExtensionRegistry
{
    /// <summary>锁定内容类型、分类法及其挂接关系，进入只允许追加字段的扩展阶段。</summary>
    void EnterModelExtensionPhase();
}

/// <summary>内容类型注册表向内核扩展构建器提供的快照读取与追加字段能力。</summary>
public interface IContentTypeFieldExtender
{
    /// <summary>返回当前内容类型定义的不可变快照。</summary>
    IReadOnlyList<ContentTypeDefinition> SnapshotContentTypes();

    /// <summary>按名称查找内容类型定义。</summary>
    ContentTypeDefinition? FindContentType(string name);

    /// <summary>向既有内容类型追加字段声明。</summary>
    void AddContentFields(string contentType, Action<FieldsBuilder> configure, string pluginId);
}

/// <summary>分类法注册表向内核扩展构建器提供的快照读取与追加字段能力。</summary>
public interface ITaxonomyFieldExtender
{
    /// <summary>返回当前分类法定义的不可变快照。</summary>
    IReadOnlyList<TaxonomyDefinition> SnapshotTaxonomies();

    /// <summary>按名称查找分类法定义。</summary>
    TaxonomyDefinition? FindTaxonomy(string name);

    /// <summary>向既有分类法追加术语字段声明。</summary>
    void AddTaxonomyFields(string taxonomy, Action<FieldsBuilder> configure, string pluginId);
}
