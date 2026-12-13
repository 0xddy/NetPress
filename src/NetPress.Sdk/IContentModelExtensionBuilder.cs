using NetPress.Admin;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;

namespace NetPress;

/// <summary>
/// 内容模型扩展构建器：在全部插件完成 <see cref="Plugin.Configure"/> 后、注册表冻结前由 <see cref="Plugin.ExtendContentModel"/> 传入。
/// 可读取所有插件已声明的完整内容类型与分类法，并只允许为既有内容类型和分类法追加字段或配置后台列表。
/// </summary>
public interface IContentModelExtensionBuilder
{
    /// <summary>当前插件的 ID、版本与目录。所有登记自动记到它名下。</summary>
    PluginContext Plugin { get; }

    /// <summary>全部内容类型定义的当前快照（每次读取包含此前已完成的扩展）。</summary>
    IReadOnlyList<ContentTypeDefinition> ContentTypes { get; }

    /// <summary>全部分类法定义的当前快照（每次读取包含此前已完成的扩展）。</summary>
    IReadOnlyList<TaxonomyDefinition> Taxonomies { get; }

    /// <summary>按名称查找内容类型定义。</summary>
    /// <param name="name">内容类型名。</param>
    /// <returns>定义；不存在时为 <see langword="null"/>。</returns>
    ContentTypeDefinition? FindContentType(string name);

    /// <summary>按名称查找分类法定义。</summary>
    /// <param name="name">分类法名。</param>
    /// <returns>定义；不存在时为 <see langword="null"/>。</returns>
    TaxonomyDefinition? FindTaxonomy(string name);

    /// <summary>为既有内容类型追加字段声明（只允许新增字段，不能修改类型结构或移除既有字段）。</summary>
    /// <param name="contentType">内容类型名。</param>
    /// <param name="configure">字段声明回调。</param>
    /// <exception cref="KeyNotFoundException">内容类型不存在。</exception>
    void AddContentFields(string contentType, Action<FieldsBuilder> configure);

    /// <summary>为既有分类法追加术语字段声明（只允许新增字段，不能修改分类法结构或移除既有字段）。</summary>
    /// <param name="taxonomy">分类法名。</param>
    /// <param name="configure">字段声明回调。</param>
    /// <exception cref="KeyNotFoundException">分类法不存在。</exception>
    void AddTaxonomyFields(string taxonomy, Action<FieldsBuilder> configure);

    /// <summary>为既有内容类型配置后台列表列、筛选与批量操作。</summary>
    /// <param name="contentType">内容类型名。</param>
    /// <param name="configure">列表配置回调。</param>
    /// <exception cref="KeyNotFoundException">内容类型不存在。</exception>
    void ConfigureAdminList(string contentType, Action<AdminListBuilder> configure);
}
