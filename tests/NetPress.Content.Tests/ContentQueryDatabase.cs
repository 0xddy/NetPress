using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;
using NetPress.Data;
using NetPress.Data.MySql;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Plugins;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>内容查询场景的独立数据库与 SQL 拦截配置。</summary>
internal sealed class ContentQueryDatabase(IDatabaseProvider provider, string? connectionString, Func<ValueTask>? cleanup = null) : IAsyncDisposable
{
    public IDatabaseProvider Provider { get; } = provider;
    public string? ConnectionString { get; } = connectionString;

    /// <summary>按引擎名称创建内容查询测试库：SQLite 使用进程内临时库，PostgreSQL / MySQL 复用外部测试实例。</summary>
    public static async Task<ContentQueryDatabase> CreateForEngineAsync(string engine, CancellationToken cancellationToken, IInterceptor? capture = null) =>
        engine switch
        {
            "sqlite" => new ContentQueryDatabase(
                capture is null ? new SqliteDatabaseProvider() : new CaptureProvider<SqliteDatabaseProvider>(new SqliteDatabaseProvider(), capture),
                null),
            "postgresql" or "postgres" => await CreateExternalPostgreSqlAsync(cancellationToken, capture),
            "mysql" => await CreateMySqlAsync(capture, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, "不支持的数据库引擎"),
        };

    /// <summary>仅当显式开启 <paramref name="switchVariable"/>=1 时提供 PostgreSQL 测试库；优先复用 <c>NETPRESS_TEST_POSTGRES</c>。</summary>
    public static async Task<ContentQueryDatabase?> CreateOptionalPostgreSqlAsync(string switchVariable, CancellationToken cancellationToken)
    {
        if (Environment.GetEnvironmentVariable(switchVariable) != "1")
            return null;

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NETPRESS_TEST_POSTGRES")))
            return await CreateExternalPostgreSqlAsync(cancellationToken);

        var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        try
        {
            await container.StartAsync(cancellationToken);
            return new ContentQueryDatabase(new PostgreSqlDatabaseProvider(), container.GetConnectionString(), container.DisposeAsync);
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }

    public ValueTask DisposeAsync() => cleanup is null ? ValueTask.CompletedTask : cleanup();

    public static async Task<ContentQueryDatabase> CreateExternalPostgreSqlAsync(CancellationToken cancellationToken, IInterceptor? capture = null)
    {
        var external = Environment.GetEnvironmentVariable("NETPRESS_TEST_POSTGRES");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(external), "设 NETPRESS_TEST_POSTGRES 才运行 PostgreSQL 内容查询场景");
        var settings = new NpgsqlConnectionStringBuilder(external!) { Pooling = false };
        if (string.IsNullOrWhiteSpace(settings.Database))
            settings.Database = "postgres";
        var server = settings.ConnectionString;
        settings.Database = $"np_content_{Guid.NewGuid():N}";
        var name = settings.Database;
        await ExecuteAsync($"CREATE DATABASE \"{name}\"", cancellationToken);
        var provider = new PostgreSqlDatabaseProvider();
        return new ContentQueryDatabase(capture is null ? provider : new CaptureProvider<PostgreSqlDatabaseProvider>(provider, capture), settings.ConnectionString,
            () => ExecuteAsync($"DROP DATABASE IF EXISTS \"{name}\"", CancellationToken.None));

        async ValueTask ExecuteAsync(string sql, CancellationToken cancellation)
        {
            await using var connection = new NpgsqlConnection(server);
            await connection.OpenAsync(cancellation);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellation);
        }
    }

    private static async Task<ContentQueryDatabase> CreateMySqlAsync(IInterceptor? capture, CancellationToken cancellationToken)
    {
        var connectionString = Environment.GetEnvironmentVariable("NETPRESS_TEST_MYSQL");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(connectionString), "设 NETPRESS_TEST_MYSQL 才运行 MySQL 内容查询场景");
        var databaseName = $"np_content_{Guid.NewGuid():N}";
        var connection = new MySqlConnectionStringBuilder(connectionString!) { Pooling = false, Database = "" };
        var server = connection.ConnectionString;
        connection.Database = databaseName;
        IDatabaseProvider provider = capture is null
            ? new MySqlDatabaseProvider()
            : new MySqlCaptureProvider(new MySqlDatabaseProvider(), capture);
        var database = new ContentQueryDatabase(provider, connection.ConnectionString,
            () => DropMySqlAsync(server, databaseName));

        await using var admin = new MySqlConnection(server);
        await admin.OpenAsync(cancellationToken);
        await using var create = new MySqlCommand($"CREATE DATABASE `{databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", admin);
        cancellationToken.ThrowIfCancellationRequested();
        // 创建命令成功后由调用方释放夹具，即使测试已取消也清理本次的库。
        await create.ExecuteNonQueryAsync(CancellationToken.None);
        return database;
    }

    private static async ValueTask DropMySqlAsync(string server, string databaseName)
    {
        await using var admin = new MySqlConnection(server);
        await admin.OpenAsync(CancellationToken.None);
        await using var drop = new MySqlCommand($"DROP DATABASE IF EXISTS `{databaseName}`", admin);
        await drop.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private class CaptureProvider<TProvider>(TProvider inner, IInterceptor capture) : IDatabaseProvider where TProvider : IDatabaseProvider
    {
        protected TProvider Inner { get; } = inner;
        public string Name => Inner.Name;
        public IDatabaseFeatures Features => Inner.Features;

        public void Configure(DbContextOptionsBuilder options, string connectionString)
        {
            Inner.Configure(options, connectionString);
            options.AddInterceptors(capture);
        }

        public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly)
        {
            Inner.Configure(options, connectionString, migrationsHistoryTable, migrationsAssembly);
            options.AddInterceptors(capture);
        }

        public Task MigrateAsync(DbContext database, CancellationToken cancellationToken = default) => Inner.MigrateAsync(database, cancellationToken);
        public bool IsUniqueViolation(DbUpdateException exception) => Inner.IsUniqueViolation(exception);
        public IDistributedLock? CreateLock(string connectionString) => Inner.CreateLock(connectionString);
        public IServiceProvider? CreatePluginServiceProvider() => Inner.CreatePluginServiceProvider();
    }

    private sealed class MySqlCaptureProvider(MySqlDatabaseProvider inner, IInterceptor capture) : CaptureProvider<MySqlDatabaseProvider>(inner, capture),
        IDatabaseCacheRevisionProvider, IContentIdReservation
    {
        public DatabaseCacheRevision CreateCacheRevision(string connectionString) => Inner.CreateCacheRevision(connectionString);

        public Task<long[]> ReserveContentIdsAsync(NetPressDbContext database, int count, CancellationToken cancellationToken) =>
            Inner.ReserveContentIdsAsync(database, count, cancellationToken);
    }
}
