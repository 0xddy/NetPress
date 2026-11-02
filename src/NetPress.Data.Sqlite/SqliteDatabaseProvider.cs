using Microsoft.EntityFrameworkCore;

namespace NetPress.Data.Sqlite;

/// <summary>SQLite：零部署、单写者、JSON 存文本、全文检索用 FTS5。</summary>
public sealed class SqliteDatabaseProvider : IDatabaseProvider, IDatabaseCacheRevisionProvider
{
    /// <inheritdoc />
    public string Name => "sqlite";

    /// <inheritdoc />
    public IDatabaseFeatures Features { get; } = new SqliteFeatures();

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.UseSqlite(connectionString, sqlite => sqlite.MigrationsAssembly(typeof(SqliteDatabaseProvider).Assembly.GetName().Name));
    }

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, System.Reflection.Assembly migrationsAssembly)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(migrationsAssembly);
        options.UseSqlite(connectionString, sqlite => sqlite.MigrationsHistoryTable(migrationsHistoryTable).MigrationsAssembly(migrationsAssembly));
    }

    /// <inheritdoc />
    public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => null;   // SQLite 只有单实例：进程内锁就够

    /// <inheritdoc />
    public DatabaseCacheRevision CreateCacheRevision(string connectionString) =>
        new(new Microsoft.Data.Sqlite.SqliteConnection(connectionString), "PRAGMA main.data_version");

    private sealed class SqliteFeatures : IDatabaseFeatures
    {
        public bool SupportsJsonContainment => false;

        public bool SupportsSkipLocked => false;

        public bool SupportsConcurrentWriters => false;
    }
}
