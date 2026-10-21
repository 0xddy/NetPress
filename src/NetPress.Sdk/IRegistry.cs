namespace NetPress;

/// <summary>
/// 注册表：某类可扩展对象的登记处。构建期可写（只能在 <see cref="Plugin.Configure"/> 里），冻结后只读。
/// 每个条目记录注册它的插件；两个插件注册同一个键时构建失败，想覆盖必须显式替换。
/// </summary>
public interface IRegistry
{
    /// <summary>注册表名字，用于诊断页与冲突报告，如 <c>content-types</c>。</summary>
    string Name { get; }
}
