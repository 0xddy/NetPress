using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Data.Sqlite;

/// <summary>SQLite：零部署、单写者、JSON 存文本、全文检索用 FTS5。</summary>
public sealed class SqliteDatabaseProvider : IDatabaseProvider, IDatabaseCacheRevisionProvider, IPublicPageRevisionProvider, IContentIdReservation
{
    private static readonly SqliteDialect Dialect = new SqliteDialect();

    /// <inheritdoc />
    public bool IsUniqueViolation(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 or 1555 or 2579 };
    }

    /// <inheritdoc />
    public bool IsUniqueViolation(DbUpdateException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.InnerException is DbException dbException && IsUniqueViolation(dbException);
    }

    /// <inheritdoc />
    public async Task<long[]> ReserveContentIdsAsync(NetPressDbContext database, int count, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        if (database.Database.CurrentTransaction is null)
            throw new InvalidOperationException("内容 ID 必须在写事务中保留。");

        // 空站可能还没有 contents 的序列行。先取得 SQLite 写锁，再推进 AUTOINCREMENT；
        // 已删除的高位 ID 和同事务内钩子新建的内容都不会占用保留区间。
        await database.Database.ExecuteSqlRawAsync(
            "INSERT INTO sqlite_sequence(name, seq) SELECT 'contents', 0 WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'contents')", cancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE sqlite_sequence SET seq = max(seq, (SELECT coalesce(max(id), 0) FROM contents)) + {count} WHERE name = 'contents'", cancellationToken);
        var last = await database.Database.SqlQueryRaw<long>("SELECT seq AS Value FROM sqlite_sequence WHERE name = 'contents'").SingleAsync(cancellationToken);
        var ids = new long[count];
        for (var index = 0; index < ids.Length; index++)
            ids[index] = checked(last - count + 1 + index);
        return ids;
    }

    /// <inheritdoc />
    public string Name => "sqlite";

    /// <inheritdoc />
    public IDatabaseFeatures Features { get; } = new SqliteFeatures();

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);
        DatabaseDialect.Configure(options, Dialect);
        options.UseSqlite(connectionString, sqlite => sqlite.MigrationsAssembly(typeof(SqliteDatabaseProvider).Assembly.GetName().Name));
        options.AddInterceptors(SqliteContentFunctions.Instance);
        options.EnableSqliteMigrationLocking();
        options.EnableDatabaseRevisionTracking(trackGeneric: false, isMySql: false);
    }

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, System.Reflection.Assembly migrationsAssembly)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(migrationsAssembly);
        DatabaseDialect.Configure(options, Dialect);
        options.UseSqlite(connectionString, sqlite => sqlite.MigrationsHistoryTable(migrationsHistoryTable).MigrationsAssembly(migrationsAssembly));
        options.AddInterceptors(SqliteContentFunctions.Instance);
        options.EnableSqliteMigrationLocking();
        options.EnableDatabaseRevisionTracking(trackGeneric: false, isMySql: false);
    }

    /// <inheritdoc />
    public async Task MigrateAsync(DbContext database, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        var hadPendingMigrations = (await database.Database.GetPendingMigrationsAsync(cancellationToken)).Any();
        await database.Database.MigrateAsync(cancellationToken);
        await SqlitePublicOutputRevision.EnsureAsync(database, hadPendingMigrations, cancellationToken);
    }

    /// <inheritdoc />
    public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => null;   // SQLite 只有单实例：进程内锁就够

    /// <inheritdoc />
    public IServiceProvider CreatePluginServiceProvider() => new ServiceCollection()
        .AddEntityFrameworkSqlite()
        .AddSqliteMigrationLocking()
        .AddDatabaseRevisionTracking()
        .BuildServiceProvider();

    /// <inheritdoc />
    public DatabaseCacheRevision CreateCacheRevision(string connectionString) =>
        new(new Microsoft.Data.Sqlite.SqliteConnection(connectionString), "PRAGMA main.data_version");

    /// <inheritdoc />
    public DatabaseCacheRevision CreatePageRevision(string connectionString) =>
        DatabaseCacheRevision.ForPublicPages(new Microsoft.Data.Sqlite.SqliteConnection(connectionString));

    private sealed class SqliteFeatures : IDatabaseFeatures
    {
        public bool SupportsJsonContainment => false;

        public bool SupportsSkipLocked => false;

        public bool SupportsConcurrentWriters => false;
    }
}
