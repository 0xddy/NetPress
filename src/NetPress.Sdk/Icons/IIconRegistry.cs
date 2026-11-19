namespace NetPress.Icons;

/// <summary>可供编辑器与主题使用的 SVG 图标集合；名称与图标的完整命名空间保持稳定。</summary>
/// <param name="Slug">集合标识，小写字母数字及内部连字符、下划线。</param>
/// <param name="Label">显示名称，可为本地化资源键。</param>
/// <param name="Description">集合说明，可为本地化资源键。</param>
public sealed record IconCollectionDefinition(string Slug, string Label, string Description = "")
{
    /// <summary>登记插件；由注册表覆盖填入，调用方不能冒认其他插件。</summary>
    public string PluginId { get; init; } = "netpress";
}

/// <summary>一个安全的 SVG 图标；只保存内容，不保留运行期文件访问能力。</summary>
/// <param name="Name">完整名称，如 core/arrow-down。</param>
/// <param name="Label">显示名称，可为本地化资源键。</param>
/// <param name="Content">SVG 源码；登记时按白名单清洗。</param>
public sealed record IconDefinition(string Name, string Label, string Content)
{
    /// <summary>登记插件；由注册表覆盖填入。</summary>
    public string PluginId { get; init; } = "netpress";

    /// <summary>所属集合，由完整名称的首段取得。</summary>
    public string Collection => Name.Split('/')[0];
}

/// <summary>SVG 图标目录；构建期先登记集合再登记图标，Shell 冻结后只读。</summary>
public interface IIconRegistry : IRegistry
{
    /// <summary>全部集合，按登记顺序。</summary>
    IReadOnlyList<IconCollectionDefinition> Collections { get; }

    /// <summary>全部图标，按登记顺序。</summary>
    IReadOnlyList<IconDefinition> All { get; }

    /// <summary>按标识查集合；不存在为空。</summary>
    /// <param name="slug">集合标识。</param>
    /// <returns>集合。</returns>
    IconCollectionDefinition? FindCollection(string slug);

    /// <summary>按完整名称查图标；不存在为空。</summary>
    /// <param name="name">图标完整名称。</param>
    /// <returns>图标。</returns>
    IconDefinition? Find(string name);

    /// <summary>登记一个集合；重复标识抛异常。</summary>
    /// <param name="collection">集合。</param>
    void AddCollection(IconCollectionDefinition collection);

    /// <summary>登记一个图标；集合必须存在，内容须能安全解析为 SVG。</summary>
    /// <param name="icon">图标。</param>
    void Add(IconDefinition icon);

    /// <summary>移除图标。</summary>
    /// <param name="name">完整名称。</param>
    /// <returns>是否已移除。</returns>
    bool Remove(string name);

    /// <summary>移除集合及其所有图标。</summary>
    /// <param name="slug">集合标识。</param>
    /// <returns>是否已移除。</returns>
    bool RemoveCollection(string slug);
}
