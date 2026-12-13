using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Data.Sqlite;

/// <summary>SQLite：零部署、单写者、JSON 存文本、全文检索用 FTS5。</summary>
public sealed class SqliteDatabaseProvider : IDatabaseProvider, IDatabaseCacheRevisionProvider, IPublicPageRevisionProvider, IContentIdReservation
{
    private static readonly SqliteDialect Dialect = new SqliteDialect();
    private readonly SqliteSessionInterceptor _session;

    /// <summary>使用文件库默认的 WAL 与 5 秒忙等待。</summary>
    public SqliteDatabaseProvider() : this(null) { }

    /// <summary>从宿主或命令行的 <c>Database:Sqlite</c> 配置读取文件库选项。</summary>
    /// <param name="configuration">站点配置；为空时使用默认值。</param>
    public SqliteDatabaseProvider(IConfiguration? configuration)
    {
        var settings = configuration?.GetSection("Database:Sqlite");
        _session = new SqliteSessionInterceptor(
            settings?.GetValue<bool?>("EnableWal") ?? true,
            settings?.GetValue<int?>("BusyTimeoutMilliseconds") ?? 5000);
    }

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
        options.AddInterceptors(_session, SqliteContentFunctions.Instance);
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
        options.AddInterceptors(_session, SqliteContentFunctions.Instance);
        options.EnableSqliteMigrationLocking();
        options.EnableDatabaseRevisionTracking(trackGeneric: false, isMySql: false);
    }

    /// <inheritdoc />
    public async Task MigrateAsync(DbContext database, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        // 由提供者先打开文件并复用连接。否则 EF 创建新文件时会无条件启用 WAL，绕过站点配置。
        await database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            // EF 即使没有待执行迁移也会写入再删除迁移锁。无迁移类的插件只在首次建历史表时进入 EF。
            var hasMigrations = database.Database.GetMigrations().Any();
            var hadPendingMigrations = hasMigrations && (await database.Database.GetPendingMigrationsAsync(cancellationToken)).Any();
            if (hadPendingMigrations || (!hasMigrations && !await database.GetService<IHistoryRepository>().ExistsAsync(cancellationToken)))
            {
                await database.Database.MigrateAsync(cancellationToken);
            }

            await SqlitePublicOutputRevision.EnsureAsync(database, hadPendingMigrations, cancellationToken);
        }
        finally
        {
            await database.Database.CloseConnectionAsync();
        }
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
        new(_session.CreateObserver(connectionString), "PRAGMA main.data_version");

    /// <inheritdoc />
    public DatabaseCacheRevision CreatePageRevision(string connectionString) =>
        DatabaseCacheRevision.ForPublicPages(_session.CreateObserver(connectionString));

    private sealed class SqliteFeatures : IDatabaseFeatures
    {
        public bool SupportsJsonContainment => false;

        public bool SupportsSkipLocked => false;

        public bool SupportsConcurrentWriters => false;
    }
}
