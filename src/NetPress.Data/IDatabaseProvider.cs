using System.Data.Common;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Plugins;

namespace NetPress.Data;

/// <summary>数据库提供者：数据库差异收敛在实现里，上层按 <see cref="Features"/> 选择做法。</summary>
public interface IDatabaseProvider
{
    /// <summary>执行迁移及提供者所需的初始化；核心与插件上下文使用相同入口。</summary>
    /// <param name="database">数据库上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task MigrateAsync(DbContext database, CancellationToken cancellationToken = default) =>
        database.Database.MigrateAsync(cancellationToken);

    /// <summary>是否为数据库报告的唯一约束冲突；其他保存失败不能当作重复写入吞掉。</summary>
    /// <param name="exception">保存异常。</param>
    /// <returns>是否唯一约束冲突；未知提供者默认不恢复。</returns>
    bool IsUniqueViolation(DbUpdateException exception) => false;

    /// <summary>是否为数据库报告的唯一约束冲突；其他命令失败不能当作重复写入吞掉。</summary>
    /// <param name="exception">数据库驱动异常。</param>
    /// <returns>是否唯一约束冲突；默认兼容回落到 <see cref="IsUniqueViolation(DbUpdateException)"/>。</returns>
    bool IsUniqueViolation(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return IsUniqueViolation(new DbUpdateException(string.Empty, exception));
    }

    /// <summary>提供者名，如 <c>postgresql</c>、<c>sqlite</c>。</summary>
    string Name { get; }

    /// <summary>能力描述。</summary>
    IDatabaseFeatures Features { get; }

    /// <summary>配置 EF Core 选项（连接、迁移程序集、提供者特有设置）。</summary>
    /// <param name="options">选项构建器。</param>
    /// <param name="connectionString">连接串。</param>
    void Configure(DbContextOptionsBuilder options, string connectionString);

    /// <summary>配置一个插件的 <c>DbContext</c>：独立的迁移历史表、迁移所在的程序集。</summary>
    /// <param name="options">选项构建器。</param>
    /// <param name="connectionString">连接串。</param>
    /// <param name="migrationsHistoryTable">迁移历史表名。</param>
    /// <param name="migrationsAssembly">迁移所在的程序集。</param>
    void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly);

    /// <summary>跨实例的互斥锁实现；返回 <see langword="null"/> 表示用进程内锁（单实例数据库，如 SQLite）。</summary>
    /// <param name="connectionString">连接串。</param>
    /// <returns>锁或 <see langword="null"/>。</returns>
    IDistributedLock? CreateLock(string connectionString);

    /// <summary>为当前 Shell 创建隔离的 EF Core 内部服务容器；插件上下文共用它并随 Shell 释放，兼顾模型缓存与程序集回收。</summary>
    /// <returns>内部服务容器，或 <see langword="null"/> 表示退回关闭内部容器缓存。</returns>
    IServiceProvider? CreatePluginServiceProvider() => null;
}

/// <summary>数据库能力。</summary>
public interface IDatabaseFeatures
{
    /// <summary>是否支持 JSON 包含查询（PostgreSQL jsonb <c>@&gt;</c>）。</summary>
    bool SupportsJsonContainment { get; }

    /// <summary>是否支持 <c>FOR UPDATE SKIP LOCKED</c>，任务队列据此选择租约实现。</summary>
    bool SupportsSkipLocked { get; }

    /// <summary>是否支持多个并发写入者；SQLite 为单写者。</summary>
    bool SupportsConcurrentWriters { get; }
}

/// <summary>支持在同类数据库的副本连接上开始只读的可重复读取快照。</summary>
public interface IDatabaseReadReplicaProvider : IDatabaseProvider
{
    /// <summary>配置副本连接及其池化约定。默认沿用当前数据库提供者的选项并关闭版本追踪。</summary>
    /// <param name="options">选项构建器。</param>
    /// <param name="connectionString">副本连接串。</param>
    void ConfigureReplica(DbContextOptionsBuilder options, string connectionString)
    {
        Configure(options, connectionString);
        options.DisableDatabaseRevisionTracking();
    }

    /// <summary>为读取版本、站点和业务结果建立同一个只读事务。</summary>
    /// <param name="database">任务独占且绑定副本连接的上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<IDbContextTransaction> BeginReplicaReadAsync(NetPressDbContext database, CancellationToken cancellationToken);
}
