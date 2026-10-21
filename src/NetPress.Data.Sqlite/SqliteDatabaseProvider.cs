using Microsoft.EntityFrameworkCore;

namespace NetPress.Data.Sqlite;

/// <summary>SQLite：零部署、单写者、JSON 存文本、全文检索用 FTS5。</summary>
public sealed class SqliteDatabaseProvider : IDatabaseProvider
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

    private sealed class SqliteFeatures : IDatabaseFeatures
    {
        public bool SupportsJsonContainment => false;

        public bool SupportsSkipLocked => false;

        public bool SupportsConcurrentWriters => false;
    }
}
