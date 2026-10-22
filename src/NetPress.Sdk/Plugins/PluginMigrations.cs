namespace NetPress.Plugins;

/// <summary>
/// 插件登记的迁移执行者：Shell 构建时（插件 <c>ConfigureServices</c> 之后、容器建好之后）在分布式锁里依次执行，失败让 Shell 构建失败。
/// 用 <c>NetPress.Sdk.Data</c> 的 <c>services.AddPluginDbContext&lt;T&gt;()</c> 会自动登记一个；也可以自己实现（比如只建索引、写种子数据）。
/// </summary>
public interface IPluginMigrator
{
    /// <summary>所属插件 ID（日志与错误归属）。</summary>
    string PluginId { get; }

    /// <summary>执行迁移（幂等：已经是最新就什么都不做）。</summary>
    /// <param name="services">Shell 容器的一个作用域。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task MigrateAsync(IServiceProvider services, CancellationToken cancellationToken = default);
}

/// <summary>跨实例的互斥锁（迁移只由一个节点执行）。单实例或 SQLite 下是进程内锁；PostgreSQL 由数据层用咨询锁实现。</summary>
public interface IDistributedLock
{
    /// <summary>拿锁；拿不到就等，直到取消。</summary>
    /// <param name="name">锁名（如 <c>migrations</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>释放即放锁。</returns>
    Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken = default);
}
