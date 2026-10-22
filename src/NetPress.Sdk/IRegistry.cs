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

/// <summary>会在 Shell 冻结时被冻结的注册表。核心注册表都实现它；插件开放的注册表实现它就能在冻结后拒绝写入。</summary>
public interface IFreezableRegistry : IRegistry
{
    /// <summary>是否已冻结。</summary>
    bool IsFrozen { get; }

    /// <summary>冻结：此后写入抛 <see cref="InvalidOperationException"/>。</summary>
    void Freeze();
}
