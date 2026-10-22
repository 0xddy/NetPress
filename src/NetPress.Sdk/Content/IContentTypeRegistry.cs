namespace NetPress.Contents;

/// <summary>
/// 内容类型注册表。构建期在 <see cref="Plugin.Configure"/> 里写，冻结后只读；运行期注入它读取定义。
/// 两个插件注册同名类型时构建失败；想覆盖用 <see cref="Replace"/>，想改别人的条目用 <see cref="Modify"/>
/// （相当于 WordPress 的 <c>register_post_type_args</c> 过滤器，依赖排序保证原条目先注册）。
/// </summary>
public interface IContentTypeRegistry : IRegistry
{
    /// <summary>全部定义，按注册顺序。</summary>
    IReadOnlyList<ContentTypeDefinition> All { get; }

    /// <summary>注册一个内容类型。</summary>
    /// <param name="name">类型名，如 <c>event</c>。</param>
    /// <param name="configure">配置。</param>
    /// <exception cref="InvalidOperationException">已冻结，或同名类型已由别的插件注册。</exception>
    /// <exception cref="ArgumentException">类型名不合法。</exception>
    void Add(string name, Action<ContentTypeBuilder> configure);

    /// <summary>显式覆盖别人注册的类型（整体替换定义）。诊断页会标出「被谁覆盖」。</summary>
    /// <param name="name">类型名。</param>
    /// <param name="configure">配置。</param>
    void Replace(string name, Action<ContentTypeBuilder> configure);

    /// <summary>修改别人注册的类型。目标不存在只告警。</summary>
    /// <param name="name">类型名。</param>
    /// <param name="configure">修改。</param>
    void Modify(string name, Action<ContentTypeBuilder> configure);

    /// <summary>按名字查找。</summary>
    /// <param name="name">类型名。</param>
    /// <returns>定义；不存在为 <see langword="null"/>。</returns>
    ContentTypeDefinition? Find(string name);

    /// <summary>按名字取得。</summary>
    /// <param name="name">类型名。</param>
    /// <returns>定义。</returns>
    /// <exception cref="KeyNotFoundException">不存在。</exception>
    ContentTypeDefinition Get(string name);
}
