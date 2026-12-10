using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Data.PostgreSql;

/// <summary>PostgreSQL：一等公民。jsonb + GIN、全文检索、<c>SKIP LOCKED</c> 任务队列。</summary>
public sealed class PostgreSqlDatabaseProvider : IDatabaseProvider, IDatabaseCacheRevisionProvider, IPublicPageRevisionProvider, IContentIdReservation, IDatabaseReadReplicaProvider
{
    private static readonly PostgreSqlDialect Dialect = new PostgreSqlDialect();

    /// <inheritdoc />
    public bool IsUniqueViolation(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation };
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
        return await database.Database.SqlQuery<long>(
            $"SELECT nextval(pg_get_serial_sequence('contents','id')) AS \"Value\" FROM generate_series(1, {count})").ToArrayAsync(cancellationToken);
    }

    /// <inheritdoc />
    public string Name => "postgresql";

    /// <inheritdoc />
    public IDatabaseFeatures Features { get; } = new PostgreSqlFeatures();

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);
        DatabaseDialect.Configure(options, Dialect);
        options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(PostgreSqlDatabaseProvider).Assembly.GetName().Name));
        options.EnableDatabaseRevisionTracking(trackGeneric: false, isMySql: false);
    }

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, System.Reflection.Assembly migrationsAssembly)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(migrationsAssembly);
        DatabaseDialect.Configure(options, Dialect);
        options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(migrationsHistoryTable).MigrationsAssembly(migrationsAssembly));
        options.EnableDatabaseRevisionTracking(trackGeneric: false, isMySql: false);
    }

    /// <inheritdoc />
    public async Task MigrateAsync(DbContext database, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        var hadPendingMigrations = (await database.Database.GetPendingMigrationsAsync(cancellationToken)).Any();
        await database.Database.MigrateAsync(cancellationToken);
        await PostgreSqlPublicOutputRevision.EnsureAsync(database, hadPendingMigrations, cancellationToken);
    }

    /// <inheritdoc />
    public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => new PostgresAdvisoryLock(connectionString);

    /// <inheritdoc />
    public IServiceProvider CreatePluginServiceProvider() => new ServiceCollection()
        .AddEntityFrameworkNpgsql()
        .AddDatabaseRevisionTracking()
        .BuildServiceProvider();

    /// <inheritdoc />
    public DatabaseCacheRevision CreateCacheRevision(string connectionString) =>
        new(new Npgsql.NpgsqlConnection(connectionString), "SELECT pg_current_snapshot()::text");

    /// <inheritdoc />
    public DatabaseCacheRevision CreatePageRevision(string connectionString) =>
        DatabaseCacheRevision.ForPublicPages(new Npgsql.NpgsqlConnection(connectionString));

    /// <inheritdoc />
    public async Task<IDbContextTransaction> BeginReplicaReadAsync(NetPressDbContext database, CancellationToken cancellationToken)
    {
        var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        try
        {
            await database.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", cancellationToken);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private sealed class PostgreSqlFeatures : IDatabaseFeatures
    {
        public bool SupportsJsonContainment => true;

        public bool SupportsSkipLocked => true;

        public bool SupportsConcurrentWriters => true;
    }
}
