using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NetPress.Diagnostics;

namespace NetPress.Data.MySql;

/// <summary>只设置当前连接的隔离级别与递归预算，不修改服务器全局配置。</summary>
internal sealed class MySqlSessionInterceptor : DbConnectionInterceptor
{
    internal static MySqlSessionInterceptor Instance { get; } = new();

    // 自动保存先锁定主内容，再读取最新修订；READ COMMITTED 避免旧快照遮蔽刚提交的修订。
    // 评论递归通过 UNION 去重终止环；允许已有深链，同时保留有限的数据库递归预算。
    private const string ConfigureSession = "SET SESSION TRANSACTION ISOLATION LEVEL READ COMMITTED; SET SESSION cte_max_recursion_depth = 1000000; SET SESSION default_storage_engine = InnoDB;";

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = ConfigureSession;
        command.ExecuteObservedNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = ConfigureSession;
        await command.ExecuteObservedNonQueryAsync(cancellationToken);
    }
}
