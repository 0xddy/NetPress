using Microsoft.EntityFrameworkCore;

namespace NetPress.Data.PostgreSql;

/// <summary>PostgreSQL：一等公民。jsonb + GIN、全文检索、<c>SKIP LOCKED</c> 任务队列。</summary>
public sealed class PostgreSqlDatabaseProvider : IDatabaseProvider
{
    /// <inheritdoc />
    public string Name => "postgresql";

    /// <inheritdoc />
    public IDatabaseFeatures Features { get; } = new PostgreSqlFeatures();

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(PostgreSqlDatabaseProvider).Assembly.GetName().Name));
    }

    private sealed class PostgreSqlFeatures : IDatabaseFeatures
    {
        public bool SupportsJsonContainment => true;

        public bool SupportsSkipLocked => true;

        public bool SupportsConcurrentWriters => true;
    }
}
