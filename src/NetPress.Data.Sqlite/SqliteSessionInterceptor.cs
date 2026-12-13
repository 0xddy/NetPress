using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NetPress.Diagnostics;
using SQLitePCL;

namespace NetPress.Data.Sqlite;

/// <summary>核心、插件与缓存观察连接共用的 SQLite 文件库设置。</summary>
internal sealed class SqliteSessionInterceptor : DbConnectionInterceptor
{
    private readonly bool _enableWal;
    private readonly int _busyTimeoutMilliseconds;
    private readonly ConditionalWeakTable<sqlite3, object> _walHandles = new();

    internal SqliteSessionInterceptor(bool enableWal, int busyTimeoutMilliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(busyTimeoutMilliseconds);
        _enableWal = enableWal;
        _busyTimeoutMilliseconds = busyTimeoutMilliseconds;
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        Configure((SqliteConnection)connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Configure((SqliteConnection)connection);
        return Task.CompletedTask;
    }

    internal SqliteConnection CreateObserver(string connectionString)
    {
        // 观察者不经过 EF，断线重开时也要恢复连接级设置。
        var connection = new SqliteConnection(connectionString);
        connection.StateChange += (_, args) =>
        {
            if (args.CurrentState == ConnectionState.Open)
                Configure(connection);
        };
        return connection;
    }

    private void Configure(SqliteConnection connection)
    {
        // 用实际打开的主库判断，覆盖 URI、命名内存库和驱动回退到只读的情况。
        var handle = connection.Handle!;
        if (raw.sqlite3_db_readonly(handle, "main") != 0 || string.IsNullOrEmpty(raw.sqlite3_db_filename(handle, "main").utf8_to_string()))
            return;

        SqliteException.ThrowExceptionForRC(raw.sqlite3_busy_timeout(handle, _busyTimeoutMilliseconds), handle);
        if (!_enableWal)
            return;

        // 日志模式持久化到文件。池中物理连接复用时不重复探测，更不在每次读请求上切换模式。
        if (!_walHandles.TryGetValue(handle, out _))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA main.journal_mode";
            if (command.ExecuteObservedScalar() is not "wal")
            {
                command.CommandText = "PRAGMA main.journal_mode=WAL";
                if (command.ExecuteObservedScalar() is not "wal")
                    throw new InvalidOperationException("SQLite 文件库无法启用 WAL，请检查文件系统或关闭 Database:Sqlite:EnableWal。");
            }
            _walHandles.Add(handle, new object());
        }

        SqliteException.ThrowExceptionForRC(raw.sqlite3_exec(handle, "PRAGMA main.synchronous=NORMAL"), handle);
    }
}
