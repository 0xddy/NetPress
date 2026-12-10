using System.Data;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

#pragma warning disable EF1001 // 仅在 SQLite 迁移锁生命周期补偿模块内访问 EF Core 内部基类，避免升级漂移散落。

namespace NetPress.Data.Sqlite;

/// <summary>记录 SQLite 迁移锁超时配置，并负责在独立服务构建路径中注册派生锁仓储与迁移器。</summary>
internal sealed class SqliteMigrationLockOptionsExtension(TimeSpan lockTimeout) : IDbContextOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;

    internal TimeSpan LockTimeout { get; } = lockTimeout;

    public DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);

    public void ApplyServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSqliteMigrationLocking();
    }

    public void Validate(IDbContextOptions options)
    {
    }

    private sealed class ExtensionInfo(SqliteMigrationLockOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => false;

        public override string LogFragment => $"SqliteMigrationLockTimeout={extension.LockTimeout.TotalSeconds:0.###}s ";

        // 不因测试覆盖不同超时时间而分裂 EF 内部服务容器缓存。
        public override int GetServiceProviderHashCode() => 0;

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) => other is ExtensionInfo;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
        {
            ArgumentNullException.ThrowIfNull(debugInfo);
            debugInfo["NetPress:SqliteMigrationLockTimeout"] = extension.LockTimeout.ToString();
        }
    }
}

/// <summary>为 SQLite 的 <see cref="DbContextOptionsBuilder"/> 与插件 EF 内部服务容器接入可控的迁移锁生命周期。</summary>
internal static class SqliteMigrationLockingExtensions
{
    internal static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromMinutes(5);

    internal static DbContextOptionsBuilder EnableSqliteMigrationLocking(this DbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Options.FindExtension<SqliteMigrationLockOptionsExtension>() is null)
        {
            ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(
                new SqliteMigrationLockOptionsExtension(DefaultLockTimeout));
        }

        return options;
    }

    internal static DbContextOptionsBuilder EnableSqliteMigrationLocking(this DbContextOptionsBuilder options, TimeSpan lockTimeout)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lockTimeout, TimeSpan.Zero);
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(
            new SqliteMigrationLockOptionsExtension(lockTimeout));
        return options;
    }

    internal static IServiceCollection AddSqliteMigrationLocking(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Scoped<IHistoryRepository, NetPressSqliteHistoryRepository>());
        services.Replace(ServiceDescriptor.Scoped<IMigrator, NetPressSqliteMigrator>());
        return services;
    }
}

/// <summary>
/// 替代 EF Core 默认 <see cref="SqliteHistoryRepository"/>：
/// 使用唯一 owner token（<c>时间#GUID</c>）与可配置单调等待上限获取 <c>__EFMigrationsLock</c>，
/// 在最外层 <see cref="NetPressSqliteMigrator"/> 包裹下把释放延迟到迁移事务完全回滚/提交之后，彻底避免异常时删除被事务回滚。
/// </summary>
internal sealed class NetPressSqliteHistoryRepository(HistoryRepositoryDependencies dependencies)
    : SqliteHistoryRepository(dependencies)
{
    private static readonly TimeSpan CleanupCommandTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(1);

    private readonly TimeSpan _lockTimeout =
        dependencies.Options.FindExtension<SqliteMigrationLockOptionsExtension>()?.LockTimeout
        ?? SqliteMigrationLockingExtensions.DefaultLockTimeout;

    private int _migratorDepth;
    private string? _ownerToken;
    private bool _lockHeldOrUncertain;
    private bool _connectionHoldAcquired;

    internal void EnterMigratorScope()
    {
        if (_migratorDepth > 0)
        {
            throw new InvalidOperationException("同一个 SQLite 数据库上下文不允许嵌套并发执行迁移。");
        }

        _migratorDepth = 1;
    }

    internal void ExitMigratorScope(Exception? migrationFailure)
    {
        var originalTimeout = Dependencies.Connection.CommandTimeout;
        var extraOpened = false;
        Exception? releaseFailure = null;

        try
        {
            if (_lockHeldOrUncertain && _ownerToken is { } token)
            {
                if (Dependencies.Connection.CurrentTransaction is not null)
                {
                    releaseFailure = new InvalidOperationException("迁移结束时仍存在未关闭的数据库事务，无法安全释放 SQLite 迁移锁。");
                }
                else
                {
                    if (Dependencies.Connection.DbConnection.State != ConnectionState.Open && !IsPrivateInMemory())
                    {
                        Dependencies.Connection.DbConnection.Open();
                        extraOpened = true;
                    }

                    Dependencies.Connection.CommandTimeout = (int)Math.Ceiling(CleanupCommandTimeout.TotalSeconds);
                    ExecuteDeleteByToken(token);
                }
            }
        }
        catch (Exception ex)
        {
            releaseFailure = ex;
        }
        finally
        {
            try
            {
                Dependencies.Connection.CommandTimeout = originalTimeout;
            }
            catch
            {
                // 恢复超时属性不应掩盖主路径结论。
            }

            if (extraOpened)
            {
                try
                {
                    Dependencies.Connection.DbConnection.Close();
                }
                catch (Exception ex) when (migrationFailure is not null || releaseFailure is not null)
                {
                    Dependencies.MigrationsLogger.Logger.LogWarning(ex, "关闭临时重开的 SQLite 连接失败。");
                }
            }

            if (_connectionHoldAcquired)
            {
                _connectionHoldAcquired = false;
                try
                {
                    Dependencies.Connection.Close();
                }
                catch (Exception ex)
                {
                    releaseFailure ??= ex;
                    if (migrationFailure is not null)
                    {
                        Dependencies.MigrationsLogger.Logger.LogWarning(ex, "释放 SQLite 迁移连接持有计数失败。");
                    }
                }
            }

            _migratorDepth = 0;
            _ownerToken = null;
            _lockHeldOrUncertain = false;
        }

        if (releaseFailure is not null)
        {
            if (migrationFailure is not null)
            {
                Dependencies.MigrationsLogger.Logger.LogWarning(releaseFailure, "SQLite 迁移失败后清理迁移锁 {LockTable} 未能完成。", LockTableName);
                return;
            }

            throw new InvalidOperationException($"SQLite 迁移已执行完成，但未能确认释放迁移锁 \"{LockTableName}\"：{releaseFailure.Message}", releaseFailure);
        }
    }

    internal async Task ExitMigratorScopeAsync(Exception? migrationFailure)
    {
        var originalTimeout = Dependencies.Connection.CommandTimeout;
        var extraOpened = false;
        Exception? releaseFailure = null;

        try
        {
            if (_lockHeldOrUncertain && _ownerToken is { } token)
            {
                if (Dependencies.Connection.CurrentTransaction is not null)
                {
                    releaseFailure = new InvalidOperationException("迁移结束时仍存在未关闭的数据库事务，无法安全释放 SQLite 迁移锁。");
                }
                else
                {
                    using var timeoutCts = new CancellationTokenSource(CleanupCommandTimeout);
                    if (Dependencies.Connection.DbConnection.State != ConnectionState.Open && !IsPrivateInMemory())
                    {
                        await Dependencies.Connection.DbConnection.OpenAsync(timeoutCts.Token).ConfigureAwait(false);
                        extraOpened = true;
                    }

                    Dependencies.Connection.CommandTimeout = (int)Math.Ceiling(CleanupCommandTimeout.TotalSeconds);
                    await ExecuteDeleteByTokenAsync(token, timeoutCts.Token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            releaseFailure = ex;
        }
        finally
        {
            try
            {
                Dependencies.Connection.CommandTimeout = originalTimeout;
            }
            catch
            {
                // 恢复超时属性不应掩盖主路径结论。
            }

            if (extraOpened)
            {
                try
                {
                    await Dependencies.Connection.DbConnection.CloseAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (migrationFailure is not null || releaseFailure is not null)
                {
                    Dependencies.MigrationsLogger.Logger.LogWarning(ex, "异步关闭临时重开的 SQLite 连接失败。");
                }
            }

            if (_connectionHoldAcquired)
            {
                _connectionHoldAcquired = false;
                try
                {
                    await Dependencies.Connection.CloseAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    releaseFailure ??= ex;
                    if (migrationFailure is not null)
                    {
                        Dependencies.MigrationsLogger.Logger.LogWarning(ex, "异步释放 SQLite 迁移连接持有计数失败。");
                    }
                }
            }

            _migratorDepth = 0;
            _ownerToken = null;
            _lockHeldOrUncertain = false;
        }

        if (releaseFailure is not null)
        {
            if (migrationFailure is not null)
            {
                Dependencies.MigrationsLogger.Logger.LogWarning(releaseFailure, "SQLite 迁移失败后清理迁移锁 {LockTable} 未能完成。", LockTableName);
                return;
            }

            throw new InvalidOperationException($"SQLite 迁移已执行完成，但未能确认释放迁移锁 \"{LockTableName}\"：{releaseFailure.Message}", releaseFailure);
        }
    }

    public override IMigrationsDatabaseLock AcquireDatabaseLock()
    {
        Dependencies.MigrationsLogger.AcquiringMigrationLock();

        if (_migratorDepth > 0 && !_connectionHoldAcquired)
        {
            Dependencies.Connection.Open();
            _connectionHoldAcquired = true;
        }

        if (_migratorDepth > 0 && _lockHeldOrUncertain && _ownerToken is { } currentToken && HasOwnedLockRow(currentToken))
        {
            return new SqliteOwnedMigrationDatabaseLock(this, currentToken, ownedByMigrator: true);
        }

        var started = Stopwatch.GetTimestamp();
        var delay = InitialRetryDelay;
        var originalTimeout = Dependencies.Connection.CommandTimeout;

        try
        {
            while (true)
            {
                var remaining = _lockTimeout - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                {
                    throw CreateLockTimeoutException();
                }

                ApplyAttemptTimeout(remaining);
                try
                {
                    EnsureLockTableExists();
                    var token = CreateOwnerToken();
                    _ownerToken = token;
                    _lockHeldOrUncertain = true;

                    var inserted = InsertLockRow(token);
                    if (inserted)
                    {
                        return new SqliteOwnedMigrationDatabaseLock(this, token, ownedByMigrator: _migratorDepth > 0);
                    }

                    _lockHeldOrUncertain = false;
                    _ownerToken = null;
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
                {
                    // SQLITE_BUSY / SQLITE_LOCKED 下该条 INSERT 未提交，清除不确定标记并按剩余预算退避重试。
                    _lockHeldOrUncertain = false;
                    _ownerToken = null;
                    if (Stopwatch.GetElapsedTime(started) >= _lockTimeout)
                    {
                        throw CreateLockTimeoutException(ex);
                    }
                }

                remaining = _lockTimeout - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                {
                    throw CreateLockTimeoutException();
                }

                var wait = delay < remaining ? delay : remaining;
                using var waiter = new ManualResetEventSlim();
                waiter.Wait(wait);
                delay = NextDelay(delay);
            }
        }
        finally
        {
            Dependencies.Connection.CommandTimeout = originalTimeout;
        }
    }

    public override async Task<IMigrationsDatabaseLock> AcquireDatabaseLockAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Dependencies.MigrationsLogger.AcquiringMigrationLock();

        if (_migratorDepth > 0 && !_connectionHoldAcquired)
        {
            await Dependencies.Connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            _connectionHoldAcquired = true;
        }

        if (_migratorDepth > 0 && _lockHeldOrUncertain && _ownerToken is { } currentToken
            && await HasOwnedLockRowAsync(currentToken, cancellationToken).ConfigureAwait(false))
        {
            return new SqliteOwnedMigrationDatabaseLock(this, currentToken, ownedByMigrator: true);
        }

        var started = Stopwatch.GetTimestamp();
        var delay = InitialRetryDelay;
        var originalTimeout = Dependencies.Connection.CommandTimeout;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remaining = _lockTimeout - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                {
                    throw CreateLockTimeoutException();
                }

                ApplyAttemptTimeout(remaining);
                try
                {
                    await EnsureLockTableExistsAsync(cancellationToken).ConfigureAwait(false);
                    var token = CreateOwnerToken();
                    _ownerToken = token;
                    _lockHeldOrUncertain = true;

                    var inserted = await InsertLockRowAsync(token, cancellationToken).ConfigureAwait(false);
                    if (inserted)
                    {
                        return new SqliteOwnedMigrationDatabaseLock(this, token, ownedByMigrator: _migratorDepth > 0);
                    }

                    _lockHeldOrUncertain = false;
                    _ownerToken = null;
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
                {
                    _lockHeldOrUncertain = false;
                    _ownerToken = null;
                    if (Stopwatch.GetElapsedTime(started) >= _lockTimeout)
                    {
                        throw CreateLockTimeoutException(ex);
                    }
                }

                remaining = _lockTimeout - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                {
                    throw CreateLockTimeoutException();
                }

                var wait = delay < remaining ? delay : remaining;
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                delay = NextDelay(delay);
            }
        }
        finally
        {
            Dependencies.Connection.CommandTimeout = originalTimeout;
        }
    }

    private void ReleaseDirectLock(string token)
    {
        if (Dependencies.Connection.CurrentTransaction is null)
        {
            ExecuteDeleteByToken(token);
        }

        if (string.Equals(_ownerToken, token, StringComparison.Ordinal))
        {
            _ownerToken = null;
            _lockHeldOrUncertain = false;
        }
    }

    private async ValueTask ReleaseDirectLockAsync(string token)
    {
        if (Dependencies.Connection.CurrentTransaction is null)
        {
            using var timeoutCts = new CancellationTokenSource(CleanupCommandTimeout);
            await ExecuteDeleteByTokenAsync(token, timeoutCts.Token).ConfigureAwait(false);
        }

        if (string.Equals(_ownerToken, token, StringComparison.Ordinal))
        {
            _ownerToken = null;
            _lockHeldOrUncertain = false;
        }
    }

    private void EnsureLockTableExists()
    {
        var existsCommand = BuildLockTableExistsCommand();
        var exists = InterpretExistsResult(existsCommand.ExecuteScalar(CreateParameterObject()));
        if (!exists)
        {
            BuildCreateLockTableCommand().ExecuteNonQuery(CreateParameterObject());
        }
    }

    private async Task EnsureLockTableExistsAsync(CancellationToken cancellationToken)
    {
        var existsCommand = BuildLockTableExistsCommand();
        var exists = InterpretExistsResult(await existsCommand.ExecuteScalarAsync(CreateParameterObject(), cancellationToken).ConfigureAwait(false));
        if (!exists)
        {
            await BuildCreateLockTableCommand().ExecuteNonQueryAsync(CreateParameterObject(), cancellationToken).ConfigureAwait(false);
        }
    }

    private bool InsertLockRow(string token)
    {
        var command = BuildInsertLockCommand(token);
        var result = command.RelationalCommand.ExecuteScalar(CreateParameterObject(command.ParameterValues));
        return Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture) == 1L;
    }

    private async Task<bool> InsertLockRowAsync(string token, CancellationToken cancellationToken)
    {
        var command = BuildInsertLockCommand(token);
        var result = await command.RelationalCommand.ExecuteScalarAsync(CreateParameterObject(command.ParameterValues), cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture) == 1L;
    }

    private bool HasOwnedLockRow(string token)
    {
        var command = BuildCheckOwnedLockCommand(token);
        return command.RelationalCommand.ExecuteScalar(CreateParameterObject(command.ParameterValues)) is not null and not DBNull;
    }

    private async Task<bool> HasOwnedLockRowAsync(string token, CancellationToken cancellationToken)
    {
        var command = BuildCheckOwnedLockCommand(token);
        var scalar = await command.RelationalCommand.ExecuteScalarAsync(CreateParameterObject(command.ParameterValues), cancellationToken).ConfigureAwait(false);
        return scalar is not null and not DBNull;
    }

    private void ExecuteDeleteByToken(string token)
    {
        var command = BuildDeleteLockCommand(token);
        command.RelationalCommand.ExecuteNonQuery(CreateParameterObject(command.ParameterValues));
    }

    private Task<int> ExecuteDeleteByTokenAsync(string token, CancellationToken cancellationToken)
    {
        var command = BuildDeleteLockCommand(token);
        return command.RelationalCommand.ExecuteNonQueryAsync(CreateParameterObject(command.ParameterValues), cancellationToken);
    }

    private IRelationalCommand BuildLockTableExistsCommand()
    {
        var escaped = LockTableName.Replace("'", "''", StringComparison.Ordinal);
        return Dependencies.RawSqlCommandBuilder.Build(
            $"SELECT COUNT(*) FROM \"sqlite_master\" WHERE \"name\" = '{escaped}' AND \"type\" = 'table';");
    }

    private IRelationalCommand BuildCreateLockTableCommand()
    {
        var delimited = Dependencies.SqlGenerationHelper.DelimitIdentifier(LockTableName);
        var delimitedConstraint = Dependencies.SqlGenerationHelper.DelimitIdentifier("PK_" + LockTableName);
        return Dependencies.RawSqlCommandBuilder.Build(
            $"""
            CREATE TABLE IF NOT EXISTS {delimited} (
                "Id" INTEGER NOT NULL CONSTRAINT {delimitedConstraint} PRIMARY KEY,
                "Timestamp" TEXT NOT NULL
            );
            """);
    }

    private RawSqlCommand BuildInsertLockCommand(string token)
    {
        var delimited = Dependencies.SqlGenerationHelper.DelimitIdentifier(LockTableName);
        return Dependencies.RawSqlCommandBuilder.Build(
            $"INSERT OR IGNORE INTO {delimited} (\"Id\", \"Timestamp\") VALUES (1, @p0); SELECT changes();",
            [token]);
    }

    private RawSqlCommand BuildCheckOwnedLockCommand(string token)
    {
        var delimited = Dependencies.SqlGenerationHelper.DelimitIdentifier(LockTableName);
        return Dependencies.RawSqlCommandBuilder.Build(
            $"SELECT 1 FROM {delimited} WHERE \"Id\" = 1 AND \"Timestamp\" = @p0 LIMIT 1;",
            [token]);
    }

    private RawSqlCommand BuildDeleteLockCommand(string token)
    {
        var delimited = Dependencies.SqlGenerationHelper.DelimitIdentifier(LockTableName);
        return Dependencies.RawSqlCommandBuilder.Build(
            $"DELETE FROM {delimited} WHERE \"Id\" = 1 AND \"Timestamp\" = @p0;",
            [token]);
    }

    private RelationalCommandParameterObject CreateParameterObject(IReadOnlyDictionary<string, object?>? parameterValues = null) =>
        new(
            Dependencies.Connection,
            parameterValues,
            readerColumns: null,
            Dependencies.CurrentContext.Context,
            Dependencies.CommandLogger,
            CommandSource.Migrations);

    private void ApplyAttemptTimeout(TimeSpan remaining)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
        if (Dependencies.Connection.CommandTimeout is not { } current || current > seconds)
        {
            Dependencies.Connection.CommandTimeout = seconds;
        }
    }

    private bool IsPrivateInMemory() =>
        string.Equals(
            new SqliteConnectionStringBuilder(Dependencies.Connection.ConnectionString).DataSource,
            ":memory:",
            StringComparison.OrdinalIgnoreCase);

    private TimeoutException CreateLockTimeoutException(Exception? inner = null) =>
        new(
            $"等待 SQLite 迁移锁 \"{LockTableName}\" 超时（已等待 {_lockTimeout.TotalSeconds:0.#} 秒）。请确认没有其他进程正在迁移；若确认上次迁移进程异常中止造成残锁，请在停写确认后手动清理表 \"{LockTableName}\"。",
            inner);

    private static string CreateOwnerToken() =>
        $"{TimeProvider.System.GetUtcNow():O}#{Guid.NewGuid():N}";

    private static TimeSpan NextDelay(TimeSpan current)
    {
        var doubled = TimeSpan.FromTicks(current.Ticks * 2);
        return doubled < MaxRetryDelay ? doubled : MaxRetryDelay;
    }

    private sealed class SqliteOwnedMigrationDatabaseLock(
        NetPressSqliteHistoryRepository historyRepository,
        string token,
        bool ownedByMigrator) : IMigrationsDatabaseLock
    {
        private bool _disposed;

        public IHistoryRepository HistoryRepository => historyRepository;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (!ownedByMigrator)
            {
                historyRepository.ReleaseDirectLock(token);
            }
        }

        public ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            return ownedByMigrator
                ? ValueTask.CompletedTask
                : historyRepository.ReleaseDirectLockAsync(token);
        }
    }
}

/// <summary>
/// 在最外层迁移调用周围包一层受控 <c>try / finally</c>，
/// 确保无论迁移成功、失败、建历史表异常或取消，都在事务彻底回滚/提交后释放当前持有或状态不明的 SQLite 迁移锁。
/// </summary>
internal sealed class NetPressSqliteMigrator(
    IMigrationsAssembly migrationsAssembly,
    IHistoryRepository historyRepository,
    IDatabaseCreator databaseCreator,
    IMigrationsSqlGenerator migrationsSqlGenerator,
    IRawSqlCommandBuilder rawSqlCommandBuilder,
    IMigrationCommandExecutor migrationCommandExecutor,
    IRelationalConnection connection,
    ISqlGenerationHelper sqlGenerationHelper,
    ICurrentDbContext currentContext,
    IModelRuntimeInitializer modelRuntimeInitializer,
    IDiagnosticsLogger<DbLoggerCategory.Migrations> logger,
    IRelationalCommandDiagnosticsLogger commandLogger,
    Microsoft.EntityFrameworkCore.Storage.IDatabaseProvider databaseProvider,
    IMigrationsModelDiffer migrationsModelDiffer,
    IDesignTimeModel designTimeModel,
    IDbContextOptions contextOptions,
    IExecutionStrategy executionStrategy)
    : Migrator(
        migrationsAssembly,
        historyRepository,
        databaseCreator,
        migrationsSqlGenerator,
        rawSqlCommandBuilder,
        migrationCommandExecutor,
        connection,
        sqlGenerationHelper,
        currentContext,
        modelRuntimeInitializer,
        logger,
        commandLogger,
        databaseProvider,
        migrationsModelDiffer,
        designTimeModel,
        contextOptions,
        executionStrategy)
{
    private readonly IHistoryRepository _historyRepository = historyRepository;

    public override void Migrate(string? targetMigration = null)
    {
        if (_historyRepository is not NetPressSqliteHistoryRepository sqliteHistory)
        {
            base.Migrate(targetMigration);
            return;
        }

        sqliteHistory.EnterMigratorScope();
        Exception? migrationFailure = null;
        try
        {
            base.Migrate(targetMigration);
        }
        catch (Exception ex)
        {
            migrationFailure = ex;
            throw;
        }
        finally
        {
            sqliteHistory.ExitMigratorScope(migrationFailure);
        }
    }

    public override async Task MigrateAsync(string? targetMigration = null, CancellationToken cancellationToken = default)
    {
        if (_historyRepository is not NetPressSqliteHistoryRepository sqliteHistory)
        {
            await base.MigrateAsync(targetMigration, cancellationToken).ConfigureAwait(false);
            return;
        }

        sqliteHistory.EnterMigratorScope();
        Exception? migrationFailure = null;
        try
        {
            await base.MigrateAsync(targetMigration, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            migrationFailure = ex;
            throw;
        }
        finally
        {
            await sqliteHistory.ExitMigratorScopeAsync(migrationFailure).ConfigureAwait(false);
        }
    }
}
