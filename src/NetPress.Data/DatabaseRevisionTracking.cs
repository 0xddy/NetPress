using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Contents;
using NetPress.Diagnostics;

namespace NetPress.Data;

/// <summary>单次写入对公开输出缓存版本的影响级别。</summary>
internal enum PublicRevisionImpact : byte
{
    /// <summary>不影响公开输出。</summary>
    None = 0,

    /// <summary>已发布且无密码文章的普通文案编辑（允许 SWR 后台刷新）。</summary>
    Editorial = 1,

    /// <summary>必须立即失效旧输出的严格变更。</summary>
    Strict = 2,
}

/// <summary>一次写入对公开输出版本与 MySQL 通用缓存版本的合并影响。</summary>
internal readonly record struct RevisionImpact(PublicRevisionImpact Public, bool TrackGeneric)
{
    public static RevisionImpact Empty => default;

    public bool IsEmpty => Public == PublicRevisionImpact.None && !TrackGeneric;

    public RevisionImpact Merge(RevisionImpact other) => new(
        Public >= other.Public ? Public : other.Public,
        TrackGeneric || other.TrackGeneric);
}

/// <summary>在 <see cref="DbContextOptions"/> 上承载同事务应用层版本追踪开关与进程内本地写提示器。</summary>
internal sealed class RevisionTrackingOptionsExtension : IDbContextOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;

    public RevisionTrackingOptionsExtension(bool trackGeneric, bool isMySql, LocalDatabaseWriteTracker? tracker, bool disabled)
    {
        TrackGeneric = trackGeneric;
        IsMySql = isMySql;
        Tracker = tracker;
        Disabled = disabled;
    }

    public bool TrackGeneric { get; }

    public bool IsMySql { get; }

    public LocalDatabaseWriteTracker? Tracker { get; }

    public bool Disabled { get; }

    public DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);

    public RevisionTrackingOptionsExtension WithTracker(LocalDatabaseWriteTracker? tracker) =>
        new(TrackGeneric, IsMySql, tracker, Disabled);

    public RevisionTrackingOptionsExtension WithDisabled() =>
        new(TrackGeneric, IsMySql, Tracker, disabled: true);

    public void ApplyServices(IServiceCollection services)
    {
        if (!Disabled)
        {
            services.Replace(ServiceDescriptor.Scoped<IDatabase, RevisionTrackingDatabase>());
            services.AddSingleton<ISingletonInterceptor>(DatabaseRevisionMaterializationInterceptor.Instance);
        }
    }

    public void Validate(IDbContextOptions options)
    {
    }

    private sealed class ExtensionInfo(RevisionTrackingOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => false;

        public override string LogFragment => extension.Disabled
            ? "RevisionTracking=Disabled "
            : $"RevisionTracking=(Generic={extension.TrackGeneric}, MySql={extension.IsMySql}) ";

        // 仅按结构性开关参与 EF 内部服务容器缓存，不因 Shell 级 LocalDatabaseWriteTracker 实例不同分裂缓存。
        public override int GetServiceProviderHashCode() => HashCode.Combine(extension.TrackGeneric, extension.IsMySql, extension.Disabled);

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) =>
            other is ExtensionInfo info
            && extension.TrackGeneric == info.Extension.TrackGeneric
            && extension.IsMySql == info.Extension.IsMySql
            && extension.Disabled == info.Extension.Disabled;

        private new RevisionTrackingOptionsExtension Extension => (RevisionTrackingOptionsExtension)base.Extension;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
        {
            debugInfo["NetPress:RevisionTracking:TrackGeneric"] = extension.TrackGeneric.ToString();
            debugInfo["NetPress:RevisionTracking:IsMySql"] = extension.IsMySql.ToString();
            debugInfo["NetPress:RevisionTracking:Disabled"] = extension.Disabled.ToString();
        }
    }
}

/// <summary>在 <see cref="DbContextOptionsBuilder"/> 与插件内部容器上配置应用层同事务版本追踪的扩展方法。</summary>
public static class DatabaseRevisionTrackingExtensions
{
    /// <summary>为数据库提供者的可写上下文启用应用层同事务版本追踪。</summary>
    /// <param name="options">选项构建器。</param>
    /// <param name="trackGeneric">是否同时维护 MySQL 通用缓存计数表。</param>
    /// <param name="isMySql">是否为 MySQL 提供者（用于 DDL 事务边界判定）。</param>
    /// <returns>同一构建器。</returns>
    public static DbContextOptionsBuilder EnableDatabaseRevisionTracking(this DbContextOptionsBuilder options, bool trackGeneric, bool isMySql)
    {
        ArgumentNullException.ThrowIfNull(options);
        var existing = options.Options.FindExtension<RevisionTrackingOptionsExtension>();
        var extension = new RevisionTrackingOptionsExtension(trackGeneric, isMySql, existing?.Tracker, disabled: false);
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(extension);
        options.AddInterceptors(
            DatabaseRevisionCommandInterceptor.Instance,
            DatabaseRevisionTransactionInterceptor.Instance);
        return options;
    }

    /// <summary>为可写上下文绑定当前宿主或 Shell 的本地写提示器。</summary>
    /// <param name="options">选项构建器。</param>
    /// <param name="tracker">本地写提示器。</param>
    /// <returns>同一构建器。</returns>
    public static DbContextOptionsBuilder WithLocalWriteTracker(this DbContextOptionsBuilder options, LocalDatabaseWriteTracker tracker)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(tracker);
        if (options.Options.FindExtension<RevisionTrackingOptionsExtension>() is { } existing)
        {
            ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(existing.WithTracker(tracker));
        }
        return options;
    }

    /// <summary>在副本或只读插件上下文上显式关闭版本追踪，避免误开写事务。</summary>
    /// <param name="options">选项构建器。</param>
    /// <returns>同一构建器。</returns>
    public static DbContextOptionsBuilder DisableDatabaseRevisionTracking(this DbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var existing = options.Options.FindExtension<RevisionTrackingOptionsExtension>();
        var disabled = existing?.WithDisabled() ?? new RevisionTrackingOptionsExtension(trackGeneric: false, isMySql: false, tracker: null, disabled: true);
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(disabled);
        return options;
    }

    /// <summary>向插件隔离的 EF Core 内部服务容器注册应用层版本追踪数据库包装器。</summary>
    /// <param name="services">插件 EF 内部服务集合。</param>
    /// <returns>同一服务集合。</returns>
    public static IServiceCollection AddDatabaseRevisionTracking(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Scoped<IDatabase, RevisionTrackingDatabase>());
        services.AddSingleton<ISingletonInterceptor>(DatabaseRevisionMaterializationInterceptor.Instance);
        return services;
    }

    /// <summary>在已知不影响匿名公开输出的核心写入作用域内跳过公开输出版本推进（仍保留 MySQL 通用缓存版本追踪）。</summary>
    /// <returns>离开作用域时恢复追踪的释放句柄。</returns>
    public static IDisposable SuppressPublicOutputRevision() => RevisionSuppressionScope.SuppressPublic();
}

/// <summary>在已知纯运维批量删除路径（如运营插件文档删除）内跳过公开输出版本推进，避免脆弱的 SQL WHERE 参数解析。</summary>
internal static class RevisionSuppressionScope
{
    private static readonly AsyncLocal<int> PublicDepth = new();

    public static bool IsPublicSuppressed => PublicDepth.Value > 0;

    public static Scope SuppressPublic()
    {
        PublicDepth.Value++;
        return new Scope(active: true);
    }

    internal readonly struct Scope(bool active) : IDisposable
    {
        public void Dispose()
        {
            if (active && PublicDepth.Value > 0)
            {
                PublicDepth.Value--;
            }
        }
    }
}

/// <summary>按底层 <see cref="DbTransaction"/> 暂存事务内累计的版本影响及保存点栈。</summary>
internal sealed class RevisionTransactionState
{
    private static readonly ConditionalWeakTable<DbTransaction, RevisionTransactionState> States = new();

    private readonly Lock _gate = new();
    private RevisionImpact _pending;
    private Stack<RevisionImpact>? _savepoints;
    private bool _flushedPublic;

    public static void Merge(DbTransaction transaction, RevisionImpact impact)
    {
        if (impact.IsEmpty)
            return;
        var state = States.GetOrCreateValue(transaction);
        lock (state._gate)
        {
            state._pending = state._pending.Merge(impact);
        }
    }

    public static void Flush(DbConnection connection, DbTransaction transaction, bool trackGeneric)
    {
        if (!States.TryGetValue(transaction, out var state))
            return;

        RevisionImpact pending;
        lock (state._gate)
        {
            pending = state._pending;
        }

        if (pending.IsEmpty)
            return;

        // 严格按「先公开表、后通用表」逐项落库后再清除对应待推标记，确保取消或失败重试既不漏推也不重推。
        if (pending.Public != PublicRevisionImpact.None)
        {
            DatabaseRevisionWriter.WritePublic(connection, transaction, pending.Public);
            lock (state._gate)
            {
                state._pending = state._pending with { Public = PublicRevisionImpact.None };
                state._flushedPublic = true;
            }
        }

        if (trackGeneric && pending.TrackGeneric)
        {
            DatabaseRevisionWriter.WriteGeneric(connection, transaction);
            lock (state._gate)
            {
                state._pending = state._pending with { TrackGeneric = false };
            }
        }

        lock (state._gate)
        {
            if (state._pending.IsEmpty)
            {
                state._savepoints?.Clear();
            }
        }
    }

    public static async Task FlushAsync(DbConnection connection, DbTransaction transaction, bool trackGeneric, CancellationToken cancellationToken)
    {
        if (!States.TryGetValue(transaction, out var state))
            return;

        RevisionImpact pending;
        lock (state._gate)
        {
            pending = state._pending;
        }

        if (pending.IsEmpty)
            return;

        if (pending.Public != PublicRevisionImpact.None)
        {
            await DatabaseRevisionWriter.WritePublicAsync(connection, transaction, pending.Public, cancellationToken);
            lock (state._gate)
            {
                state._pending = state._pending with { Public = PublicRevisionImpact.None };
                state._flushedPublic = true;
            }
        }

        if (trackGeneric && pending.TrackGeneric)
        {
            await DatabaseRevisionWriter.WriteGenericAsync(connection, transaction, cancellationToken);
            lock (state._gate)
            {
                state._pending = state._pending with { TrackGeneric = false };
            }
        }

        lock (state._gate)
        {
            if (state._pending.IsEmpty)
            {
                state._savepoints?.Clear();
            }
        }
    }

    public static bool ConsumeFlushedPublic(DbTransaction transaction)
    {
        if (!States.TryGetValue(transaction, out var state))
            return false;
        lock (state._gate)
        {
            var flushed = state._flushedPublic;
            state._flushedPublic = false;
            return flushed;
        }
    }

    public static void Clear(DbTransaction transaction)
    {
        if (!States.TryGetValue(transaction, out var state))
            return;
        lock (state._gate)
        {
            state._pending = RevisionImpact.Empty;
            state._savepoints?.Clear();
            state._flushedPublic = false;
        }
    }

    public static void PushSavepoint(DbTransaction transaction)
    {
        var state = States.GetOrCreateValue(transaction);
        lock (state._gate)
        {
            (state._savepoints ??= new Stack<RevisionImpact>()).Push(state._pending);
        }
    }

    public static void RestoreSavepoint(DbTransaction transaction)
    {
        if (!States.TryGetValue(transaction, out var state))
            return;
        lock (state._gate)
        {
            if (state._savepoints is { Count: > 0 })
            {
                // SQL 保存点回滚后该保存点仍然有效，直到显式释放才弹栈。
                state._pending = state._savepoints.Peek();
            }
        }
    }

    public static void PopSavepoint(DbTransaction transaction)
    {
        if (!States.TryGetValue(transaction, out var state))
            return;
        lock (state._gate)
        {
            if (state._savepoints is { Count: > 0 })
            {
                state._savepoints.Pop();
            }
        }
    }
}

/// <summary>向持久版本表执行同事务原子递增。MySQL 固定先公开表后通用表以防死锁，并严格断言命中 1 行。</summary>
internal static class DatabaseRevisionWriter
{
    private const string PublicEditorialSql = $"UPDATE {PublicOutputRevisionTables.Name} SET revision = revision + 1 WHERE id = 1";

    // MySQL 的 SET 从左到右求值，SQLite/PG 按旧值求值；last_strict_revision 置于 revision 之前在三库上语义完全一致。
    private const string PublicStrictSql = $"UPDATE {PublicOutputRevisionTables.Name} SET last_strict_revision = revision + 1, revision = revision + 1 WHERE id = 1";

    private const string GenericCacheSql = $"UPDATE {PublicOutputRevisionTables.GenericCacheName} SET revision = revision + 1 WHERE id = 1";

    public static void Write(DbConnection connection, DbTransaction? transaction, RevisionImpact impact, bool trackGeneric)
    {
        if (impact.Public == PublicRevisionImpact.None && !(trackGeneric && impact.TrackGeneric))
            return;

        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
            connection.Open();
        try
        {
            if (impact.Public != PublicRevisionImpact.None)
            {
                WritePublic(connection, transaction, impact.Public);
            }

            if (trackGeneric && impact.TrackGeneric)
            {
                WriteGeneric(connection, transaction);
            }
        }
        finally
        {
            if (shouldClose)
                connection.Close();
        }
    }

    public static async Task WriteAsync(DbConnection connection, DbTransaction? transaction, RevisionImpact impact, bool trackGeneric, CancellationToken cancellationToken)
    {
        if (impact.Public == PublicRevisionImpact.None && !(trackGeneric && impact.TrackGeneric))
            return;

        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
            await connection.OpenAsync(cancellationToken);
        try
        {
            if (impact.Public != PublicRevisionImpact.None)
            {
                await WritePublicAsync(connection, transaction, impact.Public, cancellationToken);
            }

            if (trackGeneric && impact.TrackGeneric)
            {
                await WriteGenericAsync(connection, transaction, cancellationToken);
            }
        }
        finally
        {
            if (shouldClose)
                await connection.CloseAsync();
        }
    }

    public static void WritePublic(DbConnection connection, DbTransaction? transaction, PublicRevisionImpact publicImpact)
    {
        if (publicImpact == PublicRevisionImpact.None)
            return;
        ExecuteSingleRowUpdate(connection, transaction, publicImpact == PublicRevisionImpact.Editorial ? PublicEditorialSql : PublicStrictSql, PublicOutputRevisionTables.Name);
    }

    public static Task WritePublicAsync(DbConnection connection, DbTransaction? transaction, PublicRevisionImpact publicImpact, CancellationToken cancellationToken)
    {
        if (publicImpact == PublicRevisionImpact.None)
            return Task.CompletedTask;
        return ExecuteSingleRowUpdateAsync(connection, transaction, publicImpact == PublicRevisionImpact.Editorial ? PublicEditorialSql : PublicStrictSql, PublicOutputRevisionTables.Name, cancellationToken);
    }

    public static void WriteGeneric(DbConnection connection, DbTransaction? transaction) =>
        ExecuteSingleRowUpdate(connection, transaction, GenericCacheSql, PublicOutputRevisionTables.GenericCacheName);

    public static Task WriteGenericAsync(DbConnection connection, DbTransaction? transaction, CancellationToken cancellationToken) =>
        ExecuteSingleRowUpdateAsync(connection, transaction, GenericCacheSql, PublicOutputRevisionTables.GenericCacheName, cancellationToken);

    private static void ExecuteSingleRowUpdate(DbConnection connection, DbTransaction? transaction, string sql, string tableName)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var affected = command.ExecuteObservedNonQuery();
        if (affected != 1)
        {
            throw new InvalidOperationException($"更新缓存版本表 {tableName} 期望命中 1 行，实际命中 {affected} 行。");
        }
    }

    private static async Task ExecuteSingleRowUpdateAsync(DbConnection connection, DbTransaction? transaction, string sql, string tableName, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var affected = await command.ExecuteObservedNonQueryAsync(cancellationToken);
        if (affected != 1)
        {
            throw new InvalidOperationException($"更新缓存版本表 {tableName} 期望命中 1 行，实际命中 {affected} 行。");
        }
    }
}

/// <summary>在 EF Core 关系保存服务内接管同事务版本推进，位于 Execute/AcceptAllChanges 之前，彻底规避并发异常事务泄漏与内存分叉。</summary>
internal sealed class RevisionTrackingDatabase(
    DatabaseDependencies dependencies,
    RelationalDatabaseDependencies relationalDependencies,
    IRelationalConnection connection,
    ICurrentDbContext currentContext,
    IDbContextOptions options) : RelationalDatabase(dependencies, relationalDependencies)
{
    public override int SaveChanges(IList<IUpdateEntry> entries)
    {
        var extension = options.FindExtension<RevisionTrackingOptionsExtension>();
        if (extension is null || extension.Disabled)
            return base.SaveChanges(entries);

        var impact = DatabaseRevisionClassifier.ClassifyEntries(currentContext.Context, entries, extension.TrackGeneric);
        if (impact.IsEmpty)
        {
            var savedEmpty = base.SaveChanges(entries);
            DatabaseRevisionMaterializationInterceptor.MarkAddedEntriesTrusted(currentContext.Context, entries);
            return savedEmpty;
        }

        if (connection.CurrentTransaction is { } currentTx)
        {
            var saved = base.SaveChanges(entries);
            DatabaseRevisionMaterializationInterceptor.MarkAddedEntriesTrusted(currentContext.Context, entries);
            RevisionTransactionState.Merge(currentTx.GetDbTransaction(), impact);
            return saved;
        }

        if (Transaction.Current is { } ambient)
        {
            var saved = base.SaveChanges(entries);
            DatabaseRevisionMaterializationInterceptor.MarkAddedEntriesTrusted(currentContext.Context, entries);
            WriteAmbient(connection.DbConnection, ambient, impact, extension.TrackGeneric, extension.Tracker);
            return saved;
        }

        using var ownedTx = connection.BeginTransaction();
        try
        {
            var saved = base.SaveChanges(entries);
            RevisionTransactionState.Merge(ownedTx.GetDbTransaction(), impact);
            ownedTx.Commit();
            DatabaseRevisionMaterializationInterceptor.MarkAddedEntriesTrusted(currentContext.Context, entries);
            return saved;
        }
        catch
        {
            RollbackSilently(ownedTx);
            throw;
        }
    }

    public override async Task<int> SaveChangesAsync(IList<IUpdateEntry> entries, CancellationToken cancellationToken = default)
    {
        var extension = options.FindExtension<RevisionTrackingOptionsExtension>();
        if (extension is null || extension.Disabled)
            return await base.SaveChangesAsync(entries, cancellationToken);

        var impact = DatabaseRevisionClassifier.ClassifyEntries(currentContext.Context, entries, extension.TrackGeneric);
        if (impact.IsEmpty)
        {
            var savedEmpty = await base.SaveChangesAsync(entries, cancellationToken);
            DatabaseRevisionMaterializationInterceptor.MarkAddedEntriesTrusted(currentContext.Context, entries);
            return savedEmpty;
        }

        if (connection.CurrentTransaction is { } currentTx)
        {
            var saved = await base.SaveChangesAsync(entries, cancellationToken);
            DatabaseRevisionMaterializationInterceptor.MarkAddedEntriesTrusted(currentContext.Context, entries);
            RevisionTransactionState.Merge(currentTx.GetDbTransaction(), impact);
            return saved;
        }

        if (Transaction.Current is { } ambient)
        {
            var saved = await base.SaveChangesAsync(entries, cancellationToken);
            DatabaseRevisionMaterializationInterceptor.MarkAddedEntriesTrusted(currentContext.Context, entries);
            await WriteAmbientAsync(connection.DbConnection, ambient, impact, extension.TrackGeneric, extension.Tracker, cancellationToken);
            return saved;
        }

        await using var ownedTx = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            var saved = await base.SaveChangesAsync(entries, cancellationToken);
            RevisionTransactionState.Merge(ownedTx.GetDbTransaction(), impact);
            await ownedTx.CommitAsync(cancellationToken);
            DatabaseRevisionMaterializationInterceptor.MarkAddedEntriesTrusted(currentContext.Context, entries);
            return saved;
        }
        catch
        {
            await RollbackSilentlyAsync(ownedTx);
            throw;
        }
    }

    private void RollbackSilently(IDbContextTransaction transaction)
    {
        try
        {
            if (ReferenceEquals(connection.CurrentTransaction, transaction))
            {
                transaction.Rollback();
            }
        }
        catch
        {
            // 保留原始业务或版本异常。
        }
    }

    private async Task RollbackSilentlyAsync(IDbContextTransaction transaction)
    {
        try
        {
            if (ReferenceEquals(connection.CurrentTransaction, transaction))
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }
        catch
        {
            // 保留原始业务或版本异常。
        }
    }

    internal static void WriteAmbient(DbConnection dbConnection, Transaction ambient, RevisionImpact impact, bool trackGeneric, LocalDatabaseWriteTracker? tracker)
    {
        try
        {
            DatabaseRevisionWriter.Write(dbConnection, null, impact, trackGeneric);
        }
        catch (Exception ex)
        {
            try
            {
                ambient.Rollback(ex);
            }
            catch
            {
                // 保留原始版本写入异常。
            }
            throw;
        }

        HookAmbientNotification(ambient, impact, tracker);
    }

    internal static async Task WriteAmbientAsync(DbConnection dbConnection, Transaction ambient, RevisionImpact impact, bool trackGeneric, LocalDatabaseWriteTracker? tracker, CancellationToken cancellationToken)
    {
        try
        {
            await DatabaseRevisionWriter.WriteAsync(dbConnection, null, impact, trackGeneric, cancellationToken);
        }
        catch (Exception ex)
        {
            try
            {
                ambient.Rollback(ex);
            }
            catch
            {
                // 保留原始版本写入异常。
            }
            throw;
        }

        HookAmbientNotification(ambient, impact, tracker);
    }

    internal static void HookAmbientNotification(Transaction ambient, RevisionImpact impact, LocalDatabaseWriteTracker? tracker)
    {
        if (impact.Public == PublicRevisionImpact.None || tracker is null)
            return;
        ambient.TransactionCompleted += (_, args) =>
        {
            if (args.Transaction?.TransactionInformation.Status == TransactionStatus.Committed)
            {
                tracker.NotifyWrite();
            }
        };
    }
}

/// <summary>记录经跟踪查询或本上下文已落盘的可信实体快照，防止离线/AsNoTracking 实体重附后错误降级分类。</summary>
internal sealed class DatabaseRevisionMaterializationInterceptor : IMaterializationInterceptor
{
    public static DatabaseRevisionMaterializationInterceptor Instance { get; } = new();

    private static readonly ConditionalWeakTable<DbContext, ConditionalWeakTable<object, object>> TrustedEntities = new();
    private static readonly object Marker = new();

    public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
    {
        if (materializationData.Context is { } context
            && materializationData.QueryTrackingBehavior == QueryTrackingBehavior.TrackAll)
        {
            GetOrCreateTrustedSet(context).AddOrUpdate(entity, Marker);
        }
        return entity;
    }

    public static void MarkAddedEntriesTrusted(DbContext context, IList<IUpdateEntry> entries)
    {
        ConditionalWeakTable<object, object>? set = null;
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].EntityState == EntityState.Added)
            {
                set ??= GetOrCreateTrustedSet(context);
                set.AddOrUpdate(entries[i].ToEntityEntry().Entity, Marker);
            }
        }
    }

    public static bool IsTrustedSnapshot(DbContext context, IUpdateEntry entry)
    {
        var entity = entry.ToEntityEntry().Entity;
        return TrustedEntities.TryGetValue(context, out var set) && set.TryGetValue(entity, out _);
    }

    private static ConditionalWeakTable<object, object> GetOrCreateTrustedSet(DbContext context) =>
        TrustedEntities.GetValue(context, static ctx =>
        {
            var set = new ConditionalWeakTable<object, object>();
            ctx.ChangeTracker.StateChanged += (_, args) =>
            {
                if (args.NewState == EntityState.Detached)
                {
                    set.Remove(args.Entry.Entity);
                }
            };
            return set;
        });
}

/// <summary>在显式事务提交前统一落库版本号、维护保存点栈，并在提交成功后提示本进程极速缓存。</summary>
internal sealed class DatabaseRevisionTransactionInterceptor : DbTransactionInterceptor
{
    public static DatabaseRevisionTransactionInterceptor Instance { get; } = new();

    public override InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        if (!result.IsSuppressed
            && TryGetActiveExtension(eventData.Context) is { } extension
            && transaction.Connection is { } connection)
        {
            RevisionTransactionState.Flush(connection, transaction, extension.TrackGeneric);
        }
        return base.TransactionCommitting(transaction, eventData, result);
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (!result.IsSuppressed
            && TryGetActiveExtension(eventData.Context) is { } extension
            && transaction.Connection is { } connection)
        {
            await RevisionTransactionState.FlushAsync(connection, transaction, extension.TrackGeneric, cancellationToken);
        }
        return await base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (RevisionTransactionState.ConsumeFlushedPublic(transaction) && TryGetActiveExtension(eventData.Context) is { Tracker: { } tracker })
        {
            tracker.NotifyWrite();
        }
        base.TransactionCommitted(transaction, eventData);
    }

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (RevisionTransactionState.ConsumeFlushedPublic(transaction) && TryGetActiveExtension(eventData.Context) is { Tracker: { } tracker })
        {
            tracker.NotifyWrite();
        }
        return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
    {
        RevisionTransactionState.Clear(transaction);
        base.TransactionRolledBack(transaction, eventData);
    }

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        RevisionTransactionState.Clear(transaction);
        return base.TransactionRolledBackAsync(transaction, eventData, cancellationToken);
    }

    public override void CreatedSavepoint(DbTransaction transaction, TransactionEventData eventData)
    {
        RevisionTransactionState.PushSavepoint(transaction);
        base.CreatedSavepoint(transaction, eventData);
    }

    public override Task CreatedSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        RevisionTransactionState.PushSavepoint(transaction);
        return base.CreatedSavepointAsync(transaction, eventData, cancellationToken);
    }

    public override void RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData)
    {
        RevisionTransactionState.RestoreSavepoint(transaction);
        base.RolledBackToSavepoint(transaction, eventData);
    }

    public override Task RolledBackToSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        RevisionTransactionState.RestoreSavepoint(transaction);
        return base.RolledBackToSavepointAsync(transaction, eventData, cancellationToken);
    }

    public override void ReleasedSavepoint(DbTransaction transaction, TransactionEventData eventData)
    {
        RevisionTransactionState.PopSavepoint(transaction);
        base.ReleasedSavepoint(transaction, eventData);
    }

    public override Task ReleasedSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        RevisionTransactionState.PopSavepoint(transaction);
        return base.ReleasedSavepointAsync(transaction, eventData, cancellationToken);
    }

    internal static RevisionTrackingOptionsExtension? TryGetActiveExtension(DbContext? context)
    {
        var extension = context?.GetService<IDbContextOptions>().FindExtension<RevisionTrackingOptionsExtension>();
        return extension is { Disabled: false } ? extension : null;
    }
}

/// <summary>覆盖 <c>ExecuteUpdate</c>、<c>ExecuteDelete</c> 与 <c>ExecuteSqlRaw</c> 的同事务版本推进。</summary>
internal sealed class DatabaseRevisionCommandInterceptor : DbCommandInterceptor
{
    public static DatabaseRevisionCommandInterceptor Instance { get; } = new();

    private static readonly ConditionalWeakTable<DbCommand, PendingCommandState> CommandStates = new();

    private sealed class PendingCommandState(
        DatabaseRevisionClassifier.CommandKind kind,
        RevisionImpact impact,
        RevisionTrackingOptionsExtension extension,
        DbTransaction? ownedTransaction,
        bool reliableRowCount)
    {
        public DatabaseRevisionClassifier.CommandKind Kind { get; } = kind;
        public RevisionImpact Impact { get; } = impact;
        public RevisionTrackingOptionsExtension Extension { get; } = extension;
        public DbTransaction? OwnedTransaction { get; set; } = ownedTransaction;
        public bool ReliableRowCount { get; } = reliableRowCount;
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        if (!result.HasResult && TryPrepare(command, eventData, out var state))
        {
            if (state.Kind is DatabaseRevisionClassifier.CommandKind.Dml or DatabaseRevisionClassifier.CommandKind.TransactionalDdl
                && command.Transaction is null
                && Transaction.Current is null
                && command.Connection is { } connection)
            {
                var tx = connection.BeginTransaction();
                command.Transaction = tx;
                state.OwnedTransaction = tx;
            }
            CommandStates.AddOrUpdate(command, state);
        }
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (!result.HasResult && TryPrepare(command, eventData, out var state))
        {
            if (state.Kind is DatabaseRevisionClassifier.CommandKind.Dml or DatabaseRevisionClassifier.CommandKind.TransactionalDdl
                && command.Transaction is null
                && Transaction.Current is null
                && command.Connection is { } connection)
            {
                var tx = await connection.BeginTransactionAsync(cancellationToken);
                command.Transaction = tx;
                state.OwnedTransaction = tx;
            }
            CommandStates.AddOrUpdate(command, state);
        }
        return await base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        if (TryTakeState(command, out var state))
        {
            FinishExecuted(command, state, result);
        }
        return base.NonQueryExecuted(command, eventData, result);
    }

    public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (TryTakeState(command, out var state))
        {
            await FinishExecutedAsync(command, state, result, cancellationToken);
        }
        return await base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
    {
        if (TryTakeState(command, out var state))
        {
            CleanupOwnedTransaction(command, state);
        }
        base.CommandFailed(command, eventData);
    }

    public override async Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        if (TryTakeState(command, out var state))
        {
            await CleanupOwnedTransactionAsync(command, state);
        }
        await base.CommandFailedAsync(command, eventData, cancellationToken);
    }

    public override void CommandCanceled(DbCommand command, CommandEndEventData eventData)
    {
        if (TryTakeState(command, out var state))
        {
            CleanupOwnedTransaction(command, state);
        }
        base.CommandCanceled(command, eventData);
    }

    public override async Task CommandCanceledAsync(DbCommand command, CommandEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (TryTakeState(command, out var state))
        {
            await CleanupOwnedTransactionAsync(command, state);
        }
        await base.CommandCanceledAsync(command, eventData, cancellationToken);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        if (!result.HasResult)
        {
            GuardMutatingReader(command, eventData);
        }
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (!result.HasResult)
        {
            GuardMutatingReader(command, eventData);
        }
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    private static void GuardMutatingReader(DbCommand command, CommandEventData eventData)
    {
        if (eventData.CommandSource != CommandSource.FromSqlQuery)
            return;
        if (DatabaseRevisionTransactionInterceptor.TryGetActiveExtension(eventData.Context) is null)
            return;
        if (DatabaseRevisionClassifier.IsMutatingQuerySql(command.CommandText))
        {
            throw new InvalidOperationException("禁止通过 SqlQuery 读取接口执行会修改数据库的语句，请改用 ExecuteUpdate/ExecuteDelete/ExecuteSqlRaw。");
        }
    }

    private static bool TryPrepare(DbCommand command, CommandEventData eventData, out PendingCommandState state)
    {
        state = null!;
        if (eventData.CommandSource is not (CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete or CommandSource.ExecuteSqlRaw))
            return false;

        var extension = DatabaseRevisionTransactionInterceptor.TryGetActiveExtension(eventData.Context);
        if (extension is null)
            return false;

        if (extension.IsMySql
            && command.Transaction is not null
            && DatabaseRevisionClassifier.IsMySqlImplicitCommitDdl(command.CommandText))
        {
            throw new InvalidOperationException("MySQL 业务事务内禁止混用会触发隐式提交的 DDL 语句（ALTER/CREATE/DROP/TRUNCATE/RENAME）。");
        }

        var classification = DatabaseRevisionClassifier.ClassifyCommand(
            eventData.Context, command.CommandText, eventData.CommandSource, extension.TrackGeneric, extension.IsMySql);
        if (classification.Kind == DatabaseRevisionClassifier.CommandKind.Ignore || classification.Impact.IsEmpty)
            return false;

        var reliableRowCount = eventData.CommandSource is CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete;
        state = new PendingCommandState(classification.Kind, classification.Impact, extension, ownedTransaction: null, reliableRowCount);
        return true;
    }

    private static bool TryTakeState(DbCommand command, out PendingCommandState state)
    {
        if (CommandStates.TryGetValue(command, out state!))
        {
            CommandStates.Remove(command);
            return true;
        }
        return false;
    }

    private static void FinishExecuted(DbCommand command, PendingCommandState state, int rowsAffected)
    {
        var changed = state.Kind is DatabaseRevisionClassifier.CommandKind.TransactionalDdl or DatabaseRevisionClassifier.CommandKind.ImplicitCommitDdl
            || (state.ReliableRowCount ? rowsAffected > 0 : rowsAffected != 0);

        if (state.OwnedTransaction is { } ownedTx)
        {
            command.Transaction = null;
            try
            {
                if (changed && command.Connection is { } connection)
                {
                    DatabaseRevisionWriter.Write(connection, ownedTx, state.Impact, state.Extension.TrackGeneric);
                }
                ownedTx.Commit();
            }
            catch
            {
                RollbackAndDispose(ownedTx);
                throw;
            }
            ownedTx.Dispose();
            if (changed && state.Impact.Public != PublicRevisionImpact.None)
            {
                state.Extension.Tracker?.NotifyWrite();
            }
            return;
        }

        if (!changed)
            return;

        if (command.Transaction is { } externalTx)
        {
            RevisionTransactionState.Merge(externalTx, state.Impact);
            return;
        }

        if (command.Connection is { } conn)
        {
            if (Transaction.Current is { } ambient)
            {
                RevisionTrackingDatabase.WriteAmbient(conn, ambient, state.Impact, state.Extension.TrackGeneric, state.Extension.Tracker);
            }
            else
            {
                DatabaseRevisionWriter.Write(conn, null, state.Impact, state.Extension.TrackGeneric);
                if (state.Impact.Public != PublicRevisionImpact.None)
                {
                    state.Extension.Tracker?.NotifyWrite();
                }
            }
        }
    }

    private static async Task FinishExecutedAsync(DbCommand command, PendingCommandState state, int rowsAffected, CancellationToken cancellationToken)
    {
        var changed = state.Kind is DatabaseRevisionClassifier.CommandKind.TransactionalDdl or DatabaseRevisionClassifier.CommandKind.ImplicitCommitDdl
            || (state.ReliableRowCount ? rowsAffected > 0 : rowsAffected != 0);

        if (state.OwnedTransaction is { } ownedTx)
        {
            command.Transaction = null;
            try
            {
                if (changed && command.Connection is { } connection)
                {
                    await DatabaseRevisionWriter.WriteAsync(connection, ownedTx, state.Impact, state.Extension.TrackGeneric, cancellationToken);
                }
                await ownedTx.CommitAsync(cancellationToken);
            }
            catch
            {
                await RollbackAndDisposeAsync(ownedTx);
                throw;
            }
            await ownedTx.DisposeAsync();
            if (changed && state.Impact.Public != PublicRevisionImpact.None)
            {
                state.Extension.Tracker?.NotifyWrite();
            }
            return;
        }

        if (!changed)
            return;

        if (command.Transaction is { } externalTx)
        {
            RevisionTransactionState.Merge(externalTx, state.Impact);
            return;
        }

        if (command.Connection is { } conn)
        {
            if (Transaction.Current is { } ambient)
            {
                await RevisionTrackingDatabase.WriteAmbientAsync(conn, ambient, state.Impact, state.Extension.TrackGeneric, state.Extension.Tracker, cancellationToken);
            }
            else
            {
                await DatabaseRevisionWriter.WriteAsync(conn, null, state.Impact, state.Extension.TrackGeneric, cancellationToken);
                if (state.Impact.Public != PublicRevisionImpact.None)
                {
                    state.Extension.Tracker?.NotifyWrite();
                }
            }
        }
    }

    private static void CleanupOwnedTransaction(DbCommand command, PendingCommandState state)
    {
        if (state.OwnedTransaction is not { } ownedTx)
            return;
        command.Transaction = null;
        RollbackAndDispose(ownedTx);
    }

    private static async Task CleanupOwnedTransactionAsync(DbCommand command, PendingCommandState state)
    {
        if (state.OwnedTransaction is not { } ownedTx)
            return;
        command.Transaction = null;
        await RollbackAndDisposeAsync(ownedTx);
    }

    private static void RollbackAndDispose(DbTransaction transaction)
    {
        try
        {
            transaction.Rollback();
        }
        catch
        {
            // 保留原始业务异常。
        }

        try
        {
            transaction.Dispose();
        }
        catch
        {
            // 保留原始业务异常。
        }
    }

    private static async Task RollbackAndDisposeAsync(DbTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // 保留原始业务异常。
        }

        try
        {
            await transaction.DisposeAsync();
        }
        catch
        {
            // 保留原始业务异常。
        }
    }
}

/// <summary>基于 EF 关系模型与原值/现值比对，统一判定实体的公开输出与通用缓存版本影响。</summary>
internal static class DatabaseRevisionClassifier
{
    internal enum CommandKind : byte
    {
        Ignore = 0,
        Dml = 1,
        TransactionalDdl = 2,
        ImplicitCommitDdl = 3,
    }

    internal readonly record struct CommandClassification(CommandKind Kind, RevisionImpact Impact);

    private sealed record TableMeta(
        string Name,
        string? Schema,
        bool PublicTracked,
        bool GenericTracked,
        HashSet<string> OperationalColumns,
        bool IsCoreContent,
        bool IsCoreComment,
        bool IsCoreDocument);

    private sealed class ModelMeta(
        Dictionary<IEntityType, TableMeta> byEntity,
        Dictionary<(string? Schema, string Table), TableMeta> byQualifiedTable,
        Dictionary<string, TableMeta> byTableName)
    {
        public Dictionary<IEntityType, TableMeta> ByEntity { get; } = byEntity;
        public Dictionary<(string? Schema, string Table), TableMeta> ByQualifiedTable { get; } = byQualifiedTable;
        public Dictionary<string, TableMeta> ByTableName { get; } = byTableName;
    }

    private static readonly ConditionalWeakTable<IModel, ModelMeta> ModelCache = new();

    public static RevisionImpact ClassifyEntries(DbContext context, IList<IUpdateEntry> entries, bool trackGeneric)
    {
        if (entries.Count == 0)
            return RevisionImpact.Empty;

        var modelMeta = GetModelMeta(context);
        var impact = RevisionImpact.Empty;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.EntityState is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;

            if (!modelMeta.ByEntity.TryGetValue(entry.EntityType, out var table))
            {
                impact = impact.Merge(new RevisionImpact(PublicRevisionImpact.Strict, trackGeneric));
                continue;
            }

            var generic = trackGeneric && table.GenericTracked;
            var publicImpact = RevisionSuppressionScope.IsPublicSuppressed
                ? PublicRevisionImpact.None
                : ClassifySingleEntry(context, entry, table);
            impact = impact.Merge(new RevisionImpact(publicImpact, generic));

            if (impact.Public == PublicRevisionImpact.Strict && (!trackGeneric || impact.TrackGeneric))
            {
                break;
            }
        }

        return impact;
    }

    private static PublicRevisionImpact ClassifySingleEntry(DbContext context, IUpdateEntry entry, TableMeta table)
    {
        if (!table.PublicTracked)
            return PublicRevisionImpact.None;

        var storeObject = StoreObjectIdentifier.Table(table.Name, table.Schema);

        if (table.IsCoreContent)
            return ClassifyContentEntry(context, entry, storeObject);

        if (table.IsCoreComment)
            return ClassifyCommentEntry(context, entry, storeObject);

        if (table.IsCoreDocument)
            return ClassifyDocumentEntry(context, entry, storeObject);

        if (table.OperationalColumns.Count > 0 && entry.EntityState == EntityState.Modified)
            return ClassifyOperationalColumnEntry(context, entry, storeObject, table.OperationalColumns);

        return PublicRevisionImpact.Strict;
    }

    private static PublicRevisionImpact ClassifyContentEntry(DbContext context, IUpdateEntry entry, StoreObjectIdentifier storeObject)
    {
        // 硬删保持严格：若草稿曾是某附件的父级，删除父级可能使孤儿附件转为匿名可访问。
        if (entry.EntityState == EntityState.Deleted)
            return PublicRevisionImpact.Strict;

        var statusProp = FindPropertyByColumn(entry.EntityType, storeObject, "status");
        var passwordProp = FindPropertyByColumn(entry.EntityType, storeObject, "password");
        if (statusProp is null || passwordProp is null)
            return PublicRevisionImpact.Strict;

        var currentStatus = entry.GetCurrentValue(statusProp) as string;
        if (entry.EntityState == EntityState.Added)
        {
            return string.Equals(currentStatus, ContentStatus.Published, StringComparison.Ordinal)
                ? PublicRevisionImpact.Strict
                : PublicRevisionImpact.None;
        }

        if (entry.EntityState != EntityState.Modified || !DatabaseRevisionMaterializationInterceptor.IsTrustedSnapshot(context, entry))
            return PublicRevisionImpact.Strict;

        var originalStatus = entry.GetOriginalValue(statusProp) as string;
        var originalPassword = entry.GetOriginalValue(passwordProp) as string;
        if (!string.Equals(originalStatus, ContentStatus.Published, StringComparison.Ordinal))
        {
            if (string.Equals(currentStatus, ContentStatus.Published, StringComparison.Ordinal))
                return PublicRevisionImpact.Strict;

            // 前后均非已发布状态：匿名公开页面不可见，需具备可证实的列变更以排除异常无信源修改。
            return HasProvableDiff(entry, storeObject) ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
        }

        if (originalPassword is not null)
            return PublicRevisionImpact.Strict;

        var changedCount = 0;
        foreach (var prop in entry.EntityType.GetProperties())
        {
            if (prop.IsPrimaryKey())
                continue;
            var colName = prop.GetColumnName(storeObject);
            if (colName is null)
                continue;

            var original = entry.GetOriginalValue(prop);
            var current = entry.GetCurrentValue(prop);
            if (ValuesEqual(prop, original, current))
                continue;

            changedCount++;
            if (!PublicOutputRevisionTables.IsEditorialContentColumn(colName))
                return PublicRevisionImpact.Strict;
        }

        return changedCount > 0 ? PublicRevisionImpact.Editorial : PublicRevisionImpact.Strict;
    }

    private static PublicRevisionImpact ClassifyCommentEntry(DbContext context, IUpdateEntry entry, StoreObjectIdentifier storeObject)
    {
        if (entry.EntityState == EntityState.Deleted)
            return PublicRevisionImpact.Strict;

        var statusProp = FindPropertyByColumn(entry.EntityType, storeObject, "status");
        if (statusProp is null)
            return PublicRevisionImpact.Strict;

        var currentStatus = entry.GetCurrentValue(statusProp) as string;
        if (entry.EntityState == EntityState.Added)
        {
            return string.Equals(currentStatus, "approved", StringComparison.Ordinal)
                ? PublicRevisionImpact.Strict
                : PublicRevisionImpact.None;
        }

        if (!DatabaseRevisionMaterializationInterceptor.IsTrustedSnapshot(context, entry))
            return PublicRevisionImpact.Strict;

        var originalStatus = entry.GetOriginalValue(statusProp) as string;
        if (string.Equals(originalStatus, "approved", StringComparison.Ordinal)
            || string.Equals(currentStatus, "approved", StringComparison.Ordinal))
        {
            return PublicRevisionImpact.Strict;
        }

        return HasProvableDiff(entry, storeObject) ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
    }

    private static PublicRevisionImpact ClassifyDocumentEntry(DbContext context, IUpdateEntry entry, StoreObjectIdentifier storeObject)
    {
        var pluginProp = FindPropertyByColumn(entry.EntityType, storeObject, "plugin_id");
        var collectionProp = FindPropertyByColumn(entry.EntityType, storeObject, "collection");
        var keyProp = FindPropertyByColumn(entry.EntityType, storeObject, "key");
        if (pluginProp is null || collectionProp is null || keyProp is null)
            return PublicRevisionImpact.Strict;

        bool IsCurrentOperational() => PublicOutputRevisionTables.IsOperationalDocument(
            entry.GetCurrentValue(pluginProp) as string,
            entry.GetCurrentValue(collectionProp) as string,
            entry.GetCurrentValue(keyProp) as string);

        bool IsOriginalOperational() => PublicOutputRevisionTables.IsOperationalDocument(
            entry.GetOriginalValue(pluginProp) as string,
            entry.GetOriginalValue(collectionProp) as string,
            entry.GetOriginalValue(keyProp) as string);

        return entry.EntityState switch
        {
            EntityState.Added => IsCurrentOperational() ? PublicRevisionImpact.None : PublicRevisionImpact.Strict,
            EntityState.Deleted => DatabaseRevisionMaterializationInterceptor.IsTrustedSnapshot(context, entry) && IsOriginalOperational()
                ? PublicRevisionImpact.None
                : PublicRevisionImpact.Strict,
            EntityState.Modified => DatabaseRevisionMaterializationInterceptor.IsTrustedSnapshot(context, entry)
                && IsOriginalOperational() && IsCurrentOperational() && HasProvableDiff(entry, storeObject)
                ? PublicRevisionImpact.None
                : PublicRevisionImpact.Strict,
            _ => PublicRevisionImpact.Strict,
        };
    }

    private static PublicRevisionImpact ClassifyOperationalColumnEntry(DbContext context, IUpdateEntry entry, StoreObjectIdentifier storeObject, HashSet<string> operationalColumns)
    {
        if (!DatabaseRevisionMaterializationInterceptor.IsTrustedSnapshot(context, entry))
            return PublicRevisionImpact.Strict;

        var changedCount = 0;
        foreach (var prop in entry.EntityType.GetProperties())
        {
            if (prop.IsPrimaryKey())
                continue;
            var colName = prop.GetColumnName(storeObject);
            if (colName is null)
                continue;

            var original = entry.GetOriginalValue(prop);
            var current = entry.GetCurrentValue(prop);
            if (ValuesEqual(prop, original, current))
                continue;

            changedCount++;
            if (!operationalColumns.Contains(colName))
                return PublicRevisionImpact.Strict;
        }

        return changedCount > 0 ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
    }

    private static bool HasProvableDiff(IUpdateEntry entry, StoreObjectIdentifier storeObject)
    {
        foreach (var prop in entry.EntityType.GetProperties())
        {
            if (prop.IsPrimaryKey() || prop.GetColumnName(storeObject) is null)
                continue;
            if (!ValuesEqual(prop, entry.GetOriginalValue(prop), entry.GetCurrentValue(prop)))
                return true;
        }
        return false;
    }

    private static IProperty? FindPropertyByColumn(IEntityType entityType, StoreObjectIdentifier storeObject, string columnName)
    {
        foreach (var prop in entityType.GetProperties())
        {
            if (string.Equals(prop.GetColumnName(storeObject), columnName, StringComparison.Ordinal))
                return prop;
        }
        return null;
    }

    private static bool ValuesEqual(IProperty property, object? left, object? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        return property.GetValueComparer().Equals(left, right);
    }

    public static bool IsMySqlImplicitCommitDdl(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return false;
        var cursor = 0;
        SkipWhitespaceAndComments(sql, ref cursor);
        var verb = ReadWord(sql, ref cursor);
        return verb.Equals("ALTER", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("CREATE", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("DROP", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("TRUNCATE", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("RENAME", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMutatingQuerySql(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return false;
        var cursor = 0;
        SkipWhitespaceAndComments(sql, ref cursor);
        var verb = ReadWord(sql, ref cursor);
        if (verb.Equals("INSERT", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("UPDATE", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("DELETE", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("MERGE", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("REPLACE", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("TRUNCATE", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("DROP", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // WITH CTE 内含数据修改语句（如 WITH u AS (UPDATE ... RETURNING *) SELECT ...）同样视为修改。
        if (verb.Equals("WITH", StringComparison.OrdinalIgnoreCase))
        {
            return ContainsMutationKeywordOutsideLiterals(sql, cursor);
        }

        return false;
    }

    private static bool ContainsMutationKeywordOutsideLiterals(string sql, int startIndex)
    {
        var inSingle = false;
        var inDouble = false;
        var inBacktick = false;
        for (var i = startIndex; i < sql.Length;)
        {
            var ch = sql[i];
            if (inSingle)
            {
                if (ch == '\'' && i + 1 < sql.Length && sql[i + 1] == '\'')
                { i += 2; continue; }
                if (ch == '\'')
                    inSingle = false;
                i++;
                continue;
            }
            if (inDouble)
            {
                if (ch == '"' && i + 1 < sql.Length && sql[i + 1] == '"')
                { i += 2; continue; }
                if (ch == '"')
                    inDouble = false;
                i++;
                continue;
            }
            if (inBacktick)
            {
                if (ch == '`' && i + 1 < sql.Length && sql[i + 1] == '`')
                { i += 2; continue; }
                if (ch == '`')
                    inBacktick = false;
                i++;
                continue;
            }
            if (ch == '\'')
            { inSingle = true; i++; continue; }
            if (ch == '"')
            { inDouble = true; i++; continue; }
            if (ch == '`')
            { inBacktick = true; i++; continue; }
            if (ch == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                    i++;
                continue;
            }
            if (ch == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, sql.Length);
                continue;
            }
            if (ch is '@' or ':' or '$')
            {
                i++;
                while (i < sql.Length && IsWordPart(sql[i]))
                    i++;
                continue;
            }
            if (IsWordStart(ch))
            {
                var start = i;
                while (i < sql.Length && IsWordPart(sql[i]))
                    i++;
                var word = sql.AsSpan(start, i - start);
                if (word.Equals("INSERT", StringComparison.OrdinalIgnoreCase)
                    || word.Equals("UPDATE", StringComparison.OrdinalIgnoreCase)
                    || word.Equals("DELETE", StringComparison.OrdinalIgnoreCase)
                    || word.Equals("MERGE", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                continue;
            }
            i++;
        }
        return false;
    }

    private static void SkipWhitespaceAndComments(string sql, ref int cursor)
    {
        while (cursor < sql.Length)
        {
            SkipWhitespace(sql, ref cursor);
            if (cursor + 1 < sql.Length && sql[cursor] == '-' && sql[cursor + 1] == '-')
            {
                while (cursor < sql.Length && sql[cursor] != '\n')
                    cursor++;
                continue;
            }
            if (cursor + 1 < sql.Length && sql[cursor] == '/' && sql[cursor + 1] == '*')
            {
                cursor += 2;
                while (cursor + 1 < sql.Length && !(sql[cursor] == '*' && sql[cursor + 1] == '/'))
                    cursor++;
                cursor = Math.Min(cursor + 2, sql.Length);
                continue;
            }
            break;
        }
    }

    public static CommandClassification ClassifyCommand(DbContext? context, string? sql, CommandSource source, bool trackGeneric, bool isMySql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return new CommandClassification(CommandKind.Ignore, RevisionImpact.Empty);

        var trimmed = sql.Trim();
        // 含注释、多语句或 WITH CTE 的原生 SQL 无法安全简化判定，统一保守按严格 DML 处理。
        if (HasCommentsOrMultipleStatements(trimmed))
        {
            var pub = RevisionSuppressionScope.IsPublicSuppressed ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
            return new CommandClassification(CommandKind.Dml, new RevisionImpact(pub, trackGeneric));
        }

        var cursor = 0;
        var verb = ReadWord(trimmed, ref cursor);
        if (verb.Length == 0)
            return new CommandClassification(CommandKind.Ignore, RevisionImpact.Empty);

        if (verb.Equals("SELECT", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("PRAGMA", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("SET", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("CREATE", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("ALTER", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("LOCK", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("UNLOCK", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("ANALYZE", StringComparison.OrdinalIgnoreCase)
            || verb.Equals("VACUUM", StringComparison.OrdinalIgnoreCase))
        {
            return new CommandClassification(CommandKind.Ignore, RevisionImpact.Empty);
        }

        if (verb.Equals("WITH", StringComparison.OrdinalIgnoreCase))
        {
            var pub = RevisionSuppressionScope.IsPublicSuppressed ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
            return new CommandClassification(CommandKind.Dml, new RevisionImpact(pub, trackGeneric));
        }

        var modelMeta = context is null ? null : GetModelMeta(context);

        if (verb.Equals("TRUNCATE", StringComparison.OrdinalIgnoreCase) || verb.Equals("DROP", StringComparison.OrdinalIgnoreCase))
        {
            var ddlKind = isMySql ? CommandKind.ImplicitCommitDdl : CommandKind.TransactionalDdl;
            if (verb.Equals("DROP", StringComparison.OrdinalIgnoreCase))
            {
                var targetKind = ReadWord(trimmed, ref cursor);
                if (!targetKind.Equals("TABLE", StringComparison.OrdinalIgnoreCase))
                {
                    return new CommandClassification(CommandKind.Ignore, RevisionImpact.Empty);
                }
                SkipOptionalPhrase(trimmed, ref cursor, "IF", "EXISTS");
            }
            else
            {
                SkipOptionalWord(trimmed, ref cursor, "TABLE");
                SkipOptionalWord(trimmed, ref cursor, "ONLY");
            }

            // 完整遍历逗号分隔的全部目标表（覆盖 PG TRUNCATE TABLE a, b 与多表 DROP TABLE a, b）。
            var combined = RevisionImpact.Empty;
            var parsedAny = false;
            while (TryReadTableName(trimmed, ref cursor, out var ddlSchema, out var ddlTable))
            {
                parsedAny = true;
                if (TryFindTable(modelMeta, ddlSchema, ddlTable, out var ddlMeta))
                {
                    var pub = ddlMeta.PublicTracked && !RevisionSuppressionScope.IsPublicSuppressed
                        ? PublicRevisionImpact.Strict
                        : PublicRevisionImpact.None;
                    combined = combined.Merge(new RevisionImpact(pub, trackGeneric && ddlMeta.GenericTracked));
                }
                else if (ddlSchema is null && PublicOutputRevisionTables.IsCoreOperationalTable(ddlTable))
                {
                    combined = combined.Merge(new RevisionImpact(PublicRevisionImpact.None, trackGeneric && PublicOutputRevisionTables.IsGenericCacheTracked(ddlTable)));
                }
                else
                {
                    var pub = RevisionSuppressionScope.IsPublicSuppressed ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
                    combined = combined.Merge(new RevisionImpact(pub, trackGeneric));
                }

                SkipWhitespace(trimmed, ref cursor);
                if (cursor < trimmed.Length && trimmed[cursor] == ',')
                {
                    cursor++;
                    SkipOptionalWord(trimmed, ref cursor, "ONLY");
                    continue;
                }
                break;
            }

            if (!parsedAny)
            {
                var pub = RevisionSuppressionScope.IsPublicSuppressed ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
                combined = new RevisionImpact(pub, trackGeneric);
            }

            return new CommandClassification(ddlKind, combined);
        }

        if (verb.Equals("INSERT", StringComparison.OrdinalIgnoreCase) || verb.Equals("REPLACE", StringComparison.OrdinalIgnoreCase))
        {
            SkipOptionalWord(trimmed, ref cursor, "OR");
            if (verb.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
            {
                var next = PeekWord(trimmed, cursor);
                if (next.Equals("IGNORE", StringComparison.OrdinalIgnoreCase)
                    || next.Equals("ABORT", StringComparison.OrdinalIgnoreCase)
                    || next.Equals("FAIL", StringComparison.OrdinalIgnoreCase)
                    || next.Equals("REPLACE", StringComparison.OrdinalIgnoreCase)
                    || next.Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase))
                {
                    ReadWord(trimmed, ref cursor);
                }
            }
            SkipOptionalWord(trimmed, ref cursor, "INTO");
            return ClassifyTableDml(modelMeta, trimmed, ref cursor, isUpdate: false, trackGeneric);
        }

        if (verb.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
        {
            // MySQL EF Core ExecuteDelete 可能生成 `DELETE t FROM `table` AS `t` ...`
            if (!PeekWord(trimmed, cursor).Equals("FROM", StringComparison.OrdinalIgnoreCase))
            {
                ReadIdentifierSegment(trimmed, ref cursor);
            }
            SkipOptionalWord(trimmed, ref cursor, "FROM");
            SkipOptionalWord(trimmed, ref cursor, "ONLY");
            return ClassifyTableDml(modelMeta, trimmed, ref cursor, isUpdate: false, trackGeneric);
        }

        if (verb.Equals("UPDATE", StringComparison.OrdinalIgnoreCase))
        {
            SkipOptionalWord(trimmed, ref cursor, "ONLY");
            return ClassifyTableDml(modelMeta, trimmed, ref cursor, isUpdate: true, trackGeneric);
        }

        var fallbackPub = RevisionSuppressionScope.IsPublicSuppressed ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
        return new CommandClassification(CommandKind.Dml, new RevisionImpact(fallbackPub, trackGeneric));
    }

    private static CommandClassification ClassifyTableDml(ModelMeta? modelMeta, string sql, ref int cursor, bool isUpdate, bool trackGeneric)
    {
        if (!TryReadTableName(sql, ref cursor, out var schema, out var tableName))
        {
            var pub = RevisionSuppressionScope.IsPublicSuppressed ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
            return new CommandClassification(CommandKind.Dml, new RevisionImpact(pub, trackGeneric));
        }

        if (!TryFindTable(modelMeta, schema, tableName, out var meta))
        {
            if (schema is null && PublicOutputRevisionTables.IsCoreOperationalTable(tableName))
            {
                return new CommandClassification(CommandKind.Dml, new RevisionImpact(PublicRevisionImpact.None, trackGeneric && PublicOutputRevisionTables.IsGenericCacheTracked(tableName)));
            }
            var pub = RevisionSuppressionScope.IsPublicSuppressed ? PublicRevisionImpact.None : PublicRevisionImpact.Strict;
            return new CommandClassification(CommandKind.Dml, new RevisionImpact(pub, trackGeneric && (schema is not null || PublicOutputRevisionTables.IsGenericCacheTracked(tableName))));
        }

        var generic = trackGeneric && meta.GenericTracked;
        if (!meta.PublicTracked || RevisionSuppressionScope.IsPublicSuppressed)
        {
            return new CommandClassification(CommandKind.Dml, new RevisionImpact(PublicRevisionImpact.None, generic));
        }

        if (isUpdate && meta.OperationalColumns.Count > 0 && !meta.IsCoreContent && !meta.IsCoreComment && !meta.IsCoreDocument)
        {
            if (TryExtractUpdateSetColumns(sql, cursor, out var setColumns)
                && setColumns.Count > 0
                && setColumns.All(col => meta.OperationalColumns.Contains(col)))
            {
                return new CommandClassification(CommandKind.Dml, new RevisionImpact(PublicRevisionImpact.None, generic));
            }
        }

        return new CommandClassification(CommandKind.Dml, new RevisionImpact(PublicRevisionImpact.Strict, generic));
    }

    private static bool TryExtractUpdateSetColumns(string sql, int startIndex, out List<string> columns)
    {
        columns = [];
        var cursor = startIndex;
        // 跳过可选表别名（如 AS `r` 或 `r`）直到遇到 SET；若遇到 JOIN / 逗号多表更新则保守放弃排除。
        while (cursor < sql.Length)
        {
            SkipWhitespace(sql, ref cursor);
            if (cursor >= sql.Length)
                return false;
            if (sql[cursor] == ',')
                return false;

            var word = ReadWord(sql, ref cursor);
            if (word.Equals("SET", StringComparison.OrdinalIgnoreCase))
                break;
            if (word.Equals("JOIN", StringComparison.OrdinalIgnoreCase)
                || word.Equals("INNER", StringComparison.OrdinalIgnoreCase)
                || word.Equals("LEFT", StringComparison.OrdinalIgnoreCase)
                || word.Equals("RIGHT", StringComparison.OrdinalIgnoreCase)
                || word.Equals("CROSS", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (word.Length == 0)
            {
                // 跳过引号包裹的别名
                if (ReadIdentifierSegment(sql, ref cursor) is null)
                    return false;
            }
        }

        var depth = 0;
        var inSingleQuote = false;
        var inDoubleQuote = false;
        var inBacktick = false;
        var expectColumn = true;
        while (cursor < sql.Length)
        {
            SkipWhitespace(sql, ref cursor);
            if (cursor >= sql.Length)
                break;

            if (expectColumn)
            {
                var first = ReadIdentifierSegment(sql, ref cursor);
                if (first is null)
                    return false;
                SkipWhitespace(sql, ref cursor);
                var column = first;
                if (cursor < sql.Length && sql[cursor] == '.')
                {
                    cursor++;
                    var second = ReadIdentifierSegment(sql, ref cursor);
                    if (second is null)
                        return false;
                    column = second;
                    SkipWhitespace(sql, ref cursor);
                }
                if (cursor >= sql.Length || sql[cursor] != '=')
                    return false;
                cursor++;
                columns.Add(column);
                expectColumn = false;
                continue;
            }

            var ch = sql[cursor];
            if (inSingleQuote)
            {
                if (ch == '\'' && cursor + 1 < sql.Length && sql[cursor + 1] == '\'')
                {
                    cursor += 2;
                }
                else
                {
                    if (ch == '\'')
                        inSingleQuote = false;
                    cursor++;
                }
                continue;
            }

            if (inDoubleQuote)
            {
                if (ch == '"' && cursor + 1 < sql.Length && sql[cursor + 1] == '"')
                {
                    cursor += 2;
                }
                else
                {
                    if (ch == '"')
                        inDoubleQuote = false;
                    cursor++;
                }
                continue;
            }

            if (inBacktick)
            {
                if (ch == '`' && cursor + 1 < sql.Length && sql[cursor + 1] == '`')
                {
                    cursor += 2;
                }
                else
                {
                    if (ch == '`')
                        inBacktick = false;
                    cursor++;
                }
                continue;
            }

            if (ch == '\'')
            {
                inSingleQuote = true;
                cursor++;
                continue;
            }

            if (ch == '"')
            {
                inDoubleQuote = true;
                cursor++;
                continue;
            }

            if (ch == '`')
            {
                inBacktick = true;
                cursor++;
                continue;
            }

            if (ch == '(')
            {
                depth++;
                cursor++;
                continue;
            }
            if (ch == ')')
            {
                if (depth == 0)
                    return false;
                depth--;
                cursor++;
                continue;
            }

            if (depth == 0)
            {
                if (ch == ',')
                {
                    cursor++;
                    expectColumn = true;
                    continue;
                }

                // 跳过参数占位符（@limit / :where / $from），避免把参数名误判为子句关键字。
                if (ch is '@' or ':' or '$')
                {
                    cursor++;
                    while (cursor < sql.Length && IsWordPart(sql[cursor]))
                        cursor++;
                    continue;
                }

                if (IsWordStart(ch))
                {
                    var probe = cursor;
                    var kw = ReadWord(sql, ref probe);
                    if (kw.Equals("WHERE", StringComparison.OrdinalIgnoreCase)
                        || kw.Equals("FROM", StringComparison.OrdinalIgnoreCase)
                        || kw.Equals("RETURNING", StringComparison.OrdinalIgnoreCase)
                        || kw.Equals("ORDER", StringComparison.OrdinalIgnoreCase)
                        || kw.Equals("LIMIT", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                    cursor = probe;
                    continue;
                }
            }

            cursor++;
        }

        return !inSingleQuote && !inDoubleQuote && !inBacktick && depth == 0 && !expectColumn && columns.Count > 0;
    }

    private static bool HasCommentsOrMultipleStatements(string sql)
    {
        var inSingleQuote = false;
        var inDoubleQuote = false;
        var inBacktick = false;
        for (var i = 0; i < sql.Length; i++)
        {
            var ch = sql[i];
            if (inSingleQuote)
            {
                if (ch == '\'' && i + 1 < sql.Length && sql[i + 1] == '\'')
                { i++; continue; }
                if (ch == '\'')
                    inSingleQuote = false;
                continue;
            }
            if (inDoubleQuote)
            {
                if (ch == '"' && i + 1 < sql.Length && sql[i + 1] == '"')
                { i++; continue; }
                if (ch == '"')
                    inDoubleQuote = false;
                continue;
            }
            if (inBacktick)
            {
                if (ch == '`' && i + 1 < sql.Length && sql[i + 1] == '`')
                { i++; continue; }
                if (ch == '`')
                    inBacktick = false;
                continue;
            }

            if (ch == '\'')
            { inSingleQuote = true; continue; }
            if (ch == '"')
            { inDoubleQuote = true; continue; }
            if (ch == '`')
            { inBacktick = true; continue; }
            if (ch == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                return true;
            if (ch == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                return true;
            if (ch == ';')
            {
                // 仅允许末尾分号；分号后若还有非空白字符即视为多语句。
                for (var j = i + 1; j < sql.Length; j++)
                {
                    if (!char.IsWhiteSpace(sql[j]))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool TryReadTableName(string sql, ref int cursor, out string? schema, out string table)
    {
        schema = null;
        table = "";
        var first = ReadIdentifierSegment(sql, ref cursor);
        if (first is null)
            return false;
        var probe = cursor;
        SkipWhitespace(sql, ref probe);
        if (probe < sql.Length && sql[probe] == '.')
        {
            probe++;
            var second = ReadIdentifierSegment(sql, ref probe);
            if (second is null)
                return false;
            schema = first;
            table = second;
            cursor = probe;
            return true;
        }
        table = first;
        return true;
    }

    private static string? ReadIdentifierSegment(string sql, ref int cursor)
    {
        SkipWhitespace(sql, ref cursor);
        if (cursor >= sql.Length)
            return null;

        var ch = sql[cursor];
        if (ch is '"' or '`' or '[')
        {
            var close = ch == '[' ? ']' : ch;
            cursor++;
            var sb = new System.Text.StringBuilder();
            while (cursor < sql.Length)
            {
                if (sql[cursor] == close)
                {
                    if (cursor + 1 < sql.Length && sql[cursor + 1] == close)
                    {
                        sb.Append(close);
                        cursor += 2;
                        continue;
                    }
                    cursor++;
                    return sb.ToString();
                }
                sb.Append(sql[cursor]);
                cursor++;
            }
            return null;
        }

        if (!IsWordStart(ch))
            return null;
        var wordStart = cursor;
        while (cursor < sql.Length && IsWordPart(sql[cursor]))
            cursor++;
        return sql[wordStart..cursor];
    }

    private static string ReadWord(string sql, ref int cursor)
    {
        SkipWhitespace(sql, ref cursor);
        if (cursor >= sql.Length || !IsWordStart(sql[cursor]))
            return "";
        var start = cursor;
        while (cursor < sql.Length && IsWordPart(sql[cursor]))
            cursor++;
        return sql[start..cursor];
    }

    private static string PeekWord(string sql, int cursor) => ReadWord(sql, ref cursor);

    private static void SkipOptionalWord(string sql, ref int cursor, string expected)
    {
        var probe = cursor;
        if (ReadWord(sql, ref probe).Equals(expected, StringComparison.OrdinalIgnoreCase))
            cursor = probe;
    }

    private static void SkipOptionalPhrase(string sql, ref int cursor, string first, string second)
    {
        var probe = cursor;
        if (ReadWord(sql, ref probe).Equals(first, StringComparison.OrdinalIgnoreCase)
            && ReadWord(sql, ref probe).Equals(second, StringComparison.OrdinalIgnoreCase))
        {
            cursor = probe;
        }
    }

    private static void SkipWhitespace(string sql, ref int cursor)
    {
        while (cursor < sql.Length && char.IsWhiteSpace(sql[cursor]))
            cursor++;
    }

    private static bool IsWordStart(char ch) => char.IsLetter(ch) || ch == '_';

    private static bool IsWordPart(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or '$';

    private static bool TryFindTable(ModelMeta? modelMeta, string? schema, string tableName, out TableMeta meta)
    {
        meta = null!;
        if (modelMeta is null)
            return false;
        if (schema is not null)
            return modelMeta.ByQualifiedTable.TryGetValue((schema, tableName), out meta!);
        return modelMeta.ByTableName.TryGetValue(tableName, out meta!);
    }

    private static ModelMeta GetModelMeta(DbContext context) =>
        ModelCache.GetValue(context.Model, _ => BuildModelMeta(context));

    private static ModelMeta BuildModelMeta(DbContext context)
    {
        var isCore = context is NetPressDbContext;
        var byEntity = new Dictionary<IEntityType, TableMeta>();
        var byQualified = new Dictionary<(string? Schema, string Table), TableMeta>(QualifiedTableComparer.Instance);
        var byName = new Dictionary<string, TableMeta>(StringComparer.OrdinalIgnoreCase);

        foreach (var table in context.Model.GetRelationalModel().Tables)
        {
            var operationalCols = new HashSet<string>(PublicOutputRevisionTables.OperationalColumns(table), StringComparer.OrdinalIgnoreCase);
            var meta = new TableMeta(
                table.Name,
                table.Schema,
                PublicOutputRevisionTables.IsPublicTracked(table),
                PublicOutputRevisionTables.IsGenericCacheTracked(table.Name),
                operationalCols,
                IsCoreContent: isCore && string.Equals(table.Name, "contents", StringComparison.OrdinalIgnoreCase),
                IsCoreComment: isCore && string.Equals(table.Name, PublicOutputRevisionTables.Comments, StringComparison.OrdinalIgnoreCase),
                IsCoreDocument: isCore && string.Equals(table.Name, PublicOutputRevisionTables.Documents, StringComparison.OrdinalIgnoreCase));

            byQualified[(table.Schema, table.Name)] = meta;
            byName.TryAdd(table.Name, meta);

            foreach (var mapping in table.EntityTypeMappings)
            {
                if (mapping.TypeBase is IEntityType entityType)
                {
                    byEntity[entityType] = meta;
                }
            }
        }

        return new ModelMeta(byEntity, byQualified, byName);
    }

    private sealed class QualifiedTableComparer : IEqualityComparer<(string? Schema, string Table)>
    {
        public static QualifiedTableComparer Instance { get; } = new();

        public bool Equals((string? Schema, string Table) x, (string? Schema, string Table) y) =>
            string.Equals(x.Schema, y.Schema, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Table, y.Table, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string? Schema, string Table) obj) =>
            HashCode.Combine(
                obj.Schema is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Schema),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Table));
    }
}
