using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using MySql.EntityFrameworkCore.Extensions;
using NetPress.Diagnostics;

namespace NetPress.Data.MySql;

/// <summary>官方驱动的 MySQL 8.4 提供者；使用 InnoDB、原生 JSON 与 UTC 时间。</summary>
public sealed class MySqlDatabaseProvider : IDatabaseProvider, IDatabaseCacheRevisionProvider, IPublicPageRevisionProvider, IContentIdReservation, IDatabaseReadReplicaProvider
{
    private readonly MySqlDialect _dialect = new MySqlDialect();

    /// <inheritdoc />
    public string Name => "mysql";

    /// <inheritdoc />
    public IDatabaseFeatures Features { get; } = new MySqlFeatures();

    /// <inheritdoc />
    public bool IsUniqueViolation(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is MySqlException { Number: 1062 or 1169 };
    }

    /// <inheritdoc />
    public bool IsUniqueViolation(DbUpdateException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.InnerException is DbException dbException && IsUniqueViolation(dbException);
    }

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string connectionString) =>
        Configure(options, connectionString, "__EFMigrationsHistory", typeof(MySqlDatabaseProvider).Assembly);

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(migrationsAssembly);
        var connection = new MySqlConnectionStringBuilder(connectionString) { UseAffectedRows = false };
        DatabaseDialect.Configure(options, _dialect);
        options.AddInterceptors(MySqlSessionInterceptor.Instance);
        options.UseMySQL(connection.ConnectionString, mysql => mysql
            .MigrationsAssembly(migrationsAssembly)
            .MigrationsHistoryTable(migrationsHistoryTable));
        options.EnableDatabaseRevisionTracking(trackGeneric: true, isMySql: true);
    }

    /// <inheritdoc />
    public async Task MigrateAsync(DbContext database, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        var connectionString = database.Database.GetConnectionString()!;
        await using var lease = await new MySqlAdvisoryLock(connectionString).AcquireAsync("netpress:migrate", cancellationToken);
        var settings = new MySqlConnectionStringBuilder(connectionString) { Database = "" };
        await using var server = new MySqlConnection(settings.ConnectionString);
        await server.OpenAsync(cancellationToken);
        var version = server.ServerVersion;
        if (version.Contains("MariaDB", StringComparison.OrdinalIgnoreCase) ||
            !Version.TryParse(version.Split('-')[0], out var parsed) || parsed < new Version(8, 4))
        {
            throw new InvalidOperationException("NetPress 的 MySQL 提供者要求 MySQL 8.4 或更新版本；MariaDB 需要独立验证。");
        }
        var hadPendingMigrations = (await database.Database.GetPendingMigrationsAsync(cancellationToken)).Any();
        await database.Database.MigrateAsync(cancellationToken);
        await MySqlPublicOutputRevision.EnsureAsync(database, hadPendingMigrations, cancellationToken);
    }

    /// <inheritdoc />
    public NetPress.Plugins.IDistributedLock CreateLock(string connectionString) => new MySqlAdvisoryLock(connectionString);

    /// <inheritdoc />
    public IServiceProvider CreatePluginServiceProvider() => new ServiceCollection()
        .AddEntityFrameworkMySQL()
        .AddDatabaseRevisionTracking()
        .BuildServiceProvider();

    /// <inheritdoc />
    public DatabaseCacheRevision CreateCacheRevision(string connectionString) =>
        DatabaseCacheRevision.ForCounter(new MySqlConnection(connectionString), PublicOutputRevisionTables.GenericCacheName);

    /// <inheritdoc />
    public DatabaseCacheRevision CreatePageRevision(string connectionString) =>
        DatabaseCacheRevision.ForPublicPages(new MySqlConnection(connectionString));

    /// <inheritdoc />
    public void ConfigureReplica(DbContextOptionsBuilder options, string connectionString)
    {
        // 取消可能落在设置下一事务的访问模式与 BEGIN 之间。归池后的下一个借用者使用干净会话。
        var replica = new MySqlConnectionStringBuilder(connectionString) { ConnectionReset = true };
        Configure(options, replica.ConnectionString);
        options.DisableDatabaseRevisionTracking();
    }

    /// <inheritdoc />
    public async Task<IDbContextTransaction> BeginReplicaReadAsync(NetPressDbContext database, CancellationToken cancellationToken)
    {
        // 访问模式只作用于下一次事务。驱动随后单独设置该事务的隔离级别。
        await database.Database.OpenConnectionAsync(cancellationToken);
        await database.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", cancellationToken);
        return await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<long[]> ReserveContentIdsAsync(NetPressDbContext database, int count, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var transaction = database.Database.CurrentTransaction ?? throw new InvalidOperationException("内容 ID 必须在写事务中保留。");
        var ids = new long[count];
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        // 从真实 AUTO_INCREMENT 分配；删除占位行仍持有行锁至事务结束，回滚也不会回退计数器。
        // 不假定步长为一，不读取 MAX(id)，调用钩子前所有占位行都已移除。
        command.CommandText = """
            INSERT INTO contents
                (uid, type, status, slug, title, body, fields, custom_fields, sort_order, sticky, comments_open, locale, created_at, updated_at, version)
            VALUES (@uid, '__id_reservation', 'reserved', @uid, '', '{"v":1,"blocks":[]}', '{}', '{}', 0, 0, 0, 'en', '2000-01-01', '2000-01-01', 0);
            SELECT LAST_INSERT_ID();
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@uid";
        command.Parameters.Add(parameter);
        for (var index = 0; index < count; index++)
        {
            parameter.Value = Guid.NewGuid().ToString("D");
            ids[index] = Convert.ToInt64(await command.ExecuteObservedScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        }
        await database.Contents.Where(row => ids.Contains(row.Id)).ExecuteDeleteAsync(cancellationToken);
        return ids;
    }

    private sealed class MySqlFeatures : IDatabaseFeatures
    {
        public bool SupportsJsonContainment => true;
        public bool SupportsSkipLocked => true;
        public bool SupportsConcurrentWriters => true;
    }
}
