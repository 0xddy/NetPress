using System.Data.Common;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data.Entities;
using NetPress.Kernel.Plugins;
using NuGet.Versioning;

namespace NetPress.Data.Plugins;

/// <summary><see cref="IPluginStateStore"/> 的 EF 实现（宿主级，自己开作用域）。</summary>
public sealed class PluginStateStore(IServiceScopeFactory scopes, TimeProvider? time = null) : IPluginStateStore
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, PluginState>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var rows = await db.PluginStates.AsNoTracking().ToListAsync(cancellationToken);
        var states = new Dictionary<string, PluginState>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (SemanticVersion.TryParse(row.Version, out var version))
            {
                states[row.Id] = new PluginState(row.Id, version, new DateTimeOffset(row.FirstActivatedAt, TimeSpan.Zero), new DateTimeOffset(row.ActivatedAt, TimeSpan.Zero), row.IsActive)
                {
                    PreviousVersion = ParseOptionalVersion(row.PreviousVersion),
                    SuspendedAt = row.SuspendedAt is { } suspended ? new DateTimeOffset(suspended, TimeSpan.Zero) : null,
                    SuspendedReason = row.SuspendedReason,
                    AutoUpdate = row.AutoUpdate,
                    ObservationFrom = ParseOptionalVersion(row.ObservationFrom),
                    ObservationTo = ParseOptionalVersion(row.ObservationTo),
                    ObservationUntil = row.ObservationUntil is { } until ? new DateTimeOffset(until, TimeSpan.Zero) : null,
                    ObservationDescriptorVersion = row.ObservationDescriptorVersion,
                    SuppressedVersion = ParseOptionalVersion(row.SuppressedVersion),
                };
            }
        }

        return states;
    }

    /// <inheritdoc />
    public async Task SaveAsync(PluginState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var row = await db.PluginStates.FindAsync([state.Id], cancellationToken);
        if (row is null)
        {
            row = new PluginStateRecord { Id = state.Id, Version = state.Version.ToNormalizedString() };
            db.PluginStates.Add(row);
        }

        row.Version = state.Version.ToNormalizedString();
        row.FirstActivatedAt = state.FirstActivatedAt.UtcDateTime;
        row.ActivatedAt = state.ActivatedAt.UtcDateTime;
        row.IsActive = state.IsActive;
        row.PreviousVersion = state.PreviousVersion?.ToNormalizedString();
        row.SuspendedAt = state.SuspendedAt?.UtcDateTime;
        row.SuspendedReason = state.SuspendedReason;
        row.AutoUpdate = state.AutoUpdate;
        row.ObservationFrom = state.ObservationFrom?.ToNormalizedString();
        row.ObservationTo = state.ObservationTo?.ToNormalizedString();
        row.ObservationUntil = state.ObservationUntil?.UtcDateTime;
        row.ObservationDescriptorVersion = state.ObservationDescriptorVersion;
        row.SuppressedVersion = state.SuppressedVersion?.ToNormalizedString();
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task SaveLifecycleAsync(PluginState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var now = _time.GetUtcNow().UtcDateTime;
        var version = state.Version.ToNormalizedString();
        var firstActivated = state.FirstActivatedAt.UtcDateTime;
        var activated = state.ActivatedAt.UtcDateTime;
        var previous = state.PreviousVersion?.ToNormalizedString();
        var suspendedAt = state.SuspendedAt?.UtcDateTime;
        var suspendedReason = state.SuspendedReason;

        // 仅更新生命周期所属列，绝不冲掉并发写入的 AutoUpdate、Observation* 与 SuppressedVersion。
        var updated = await db.PluginStates.Where(row => row.Id == state.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(static row => row.Version, version)
                .SetProperty(static row => row.FirstActivatedAt, firstActivated)
                .SetProperty(static row => row.ActivatedAt, activated)
                .SetProperty(static row => row.IsActive, state.IsActive)
                .SetProperty(static row => row.PreviousVersion, previous)
                .SetProperty(static row => row.SuspendedAt, suspendedAt)
                .SetProperty(static row => row.SuspendedReason, suspendedReason)
                .SetProperty(static row => row.UpdatedAt, now), cancellationToken);
        if (updated > 0)
        {
            return;
        }

        var row = new PluginStateRecord
        {
            Id = state.Id,
            Version = version,
            FirstActivatedAt = firstActivated,
            ActivatedAt = activated,
            IsActive = state.IsActive,
            PreviousVersion = previous,
            SuspendedAt = suspendedAt,
            SuspendedReason = suspendedReason,
            AutoUpdate = state.AutoUpdate,
            ObservationFrom = state.ObservationFrom?.ToNormalizedString(),
            ObservationTo = state.ObservationTo?.ToNormalizedString(),
            ObservationUntil = state.ObservationUntil?.UtcDateTime,
            ObservationDescriptorVersion = state.ObservationDescriptorVersion,
            SuppressedVersion = state.SuppressedVersion?.ToNormalizedString(),
        };
        db.PluginStates.Add(row);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> SetAutoUpdateAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var now = _time.GetUtcNow().UtcDateTime;
        return await db.PluginStates.Where(row => row.Id == pluginId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(static row => row.AutoUpdate, enabled)
                .SetProperty(static row => row.UpdatedAt, now), cancellationToken) > 0;
    }

    /// <inheritdoc />
    public async Task ClearSuspensionAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var now = _time.GetUtcNow().UtcDateTime;
        await db.PluginStates.Where(row => row.Id == pluginId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(static row => row.SuspendedAt, (DateTime?)null)
                .SetProperty(static row => row.SuspendedReason, (string?)null)
                .SetProperty(static row => row.UpdatedAt, now), cancellationToken);
    }

    /// <inheritdoc />
    public async Task ApplyUpdateMutationAsync(PluginUpdateStateMutation mutation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var row = await db.PluginStates.FindAsync([mutation.PluginId], cancellationToken);
        if (row is null)
        {
            return;
        }

        ApplyMutation(row, mutation);
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static void ApplyMutation(PluginStateRecord row, PluginUpdateStateMutation mutation)
    {
        if (mutation.UpdateObservation)
        {
            row.ObservationFrom = mutation.ObservationFrom?.ToNormalizedString();
            row.ObservationTo = mutation.ObservationTo?.ToNormalizedString();
            row.ObservationUntil = mutation.ObservationUntil?.UtcDateTime;
            row.ObservationDescriptorVersion = mutation.ObservationDescriptorVersion;
        }

        if (mutation.UpdateSuppression)
        {
            row.SuppressedVersion = mutation.SuppressedVersion?.ToNormalizedString();
        }
    }

    private static SemanticVersion? ParseOptionalVersion(string? raw) =>
        raw is { Length: > 0 } && SemanticVersion.TryParse(raw, out var parsed) ? parsed : null;

    /// <inheritdoc />
    public async Task<bool> TrySuspendAsync(PluginState expected, DateTimeOffset suspendedAt, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.IsActive)
            return false;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var version = expected.Version.ToNormalizedString();
        var activatedAt = expected.ActivatedAt.UtcDateTime;
        var at = suspendedAt.UtcDateTime;
        return await db.PluginStates.Where(row => row.Id == expected.Id && !row.IsActive && row.Version == version && row.ActivatedAt == activatedAt)
            .ExecuteUpdateAsync(setters => setters.SetProperty(static row => row.SuspendedAt, at)
                .SetProperty(static row => row.SuspendedReason, reason), cancellationToken) > 0;
    }

    /// <inheritdoc />
    public async Task<bool> RemoveAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pluginId);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        return await db.PluginStates.Where(s => s.Id == pluginId).ExecuteDeleteAsync(cancellationToken) > 0;
    }
}

/// <summary>按站点的数据库提供者配置插件的 <see cref="PluginDbContext"/>，并在当前 Shell 生命周期内缓存 EF 内部服务容器。</summary>
/// <param name="provider">提供者。</param>
/// <param name="connectionString">连接串。</param>
/// <param name="writeTracker">可选的进程内本地写序号追踪器。</param>
/// <param name="replicaConnectionString">可选的只读副本连接串。</param>
public sealed class PluginDatabase(IDatabaseProvider provider, string connectionString, LocalDatabaseWriteTracker? writeTracker = null, string? replicaConnectionString = null) : IPluginDatabase, IDisposable
{
    private readonly Lock _gate = new();
    private IServiceProvider? _internalServices;
    private bool _servicesInitialized;
    private bool _disposed;

    /// <inheritdoc />
    public bool IsUniqueViolation(DbUpdateException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return provider.IsUniqueViolation(exception);
    }

    /// <inheritdoc />
    public bool IsUniqueViolation(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return provider.IsUniqueViolation(exception);
    }

    /// <inheritdoc />
    public Task MigrateAsync(DbContext database, CancellationToken cancellationToken = default) => provider.MigrateAsync(database, cancellationToken);

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder options, string pluginId, Assembly migrationsAssembly)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(migrationsAssembly);
        provider.Configure(options, connectionString, PluginDbContext.MigrationsHistoryTableOf(pluginId), migrationsAssembly);
        if (writeTracker is not null)
        {
            options.WithLocalWriteTracker(writeTracker);
        }
        ApplySharedOptions(options);
    }

    /// <inheritdoc />
    public void ConfigureReadOnly(DbContextOptionsBuilder options, string pluginId, Assembly migrationsAssembly)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(migrationsAssembly);
        if (!string.IsNullOrWhiteSpace(replicaConnectionString) && provider is IDatabaseReadReplicaProvider replicaProvider)
        {
            replicaProvider.ConfigureReplica(options, replicaConnectionString);
        }
        else
        {
            provider.Configure(options, connectionString, PluginDbContext.MigrationsHistoryTableOf(pluginId), migrationsAssembly);
        }

        options.DisableDatabaseRevisionTracking();
        options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
        options.AddInterceptors(ReadOnlyPluginSaveInterceptor.Instance, ReadOnlyPluginCommandInterceptor.Instance);
        ApplySharedOptions(options);
    }

    private void ApplySharedOptions(DbContextOptionsBuilder options)
    {
        if (GetOrCreateInternalServices() is { } internalServices)
        {
            options.UseInternalServiceProvider(internalServices);
        }
        else
        {
            options.EnableServiceProviderCaching(false);   // 插件程序集要能被回收：退回禁用 EF 静态缓存
        }

        options.ConfigureWarnings(static warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning));   // 一套迁移跑多种库：列类型随提供者变，快照对不上另一种是正常的
    }

    private IServiceProvider? GetOrCreateInternalServices()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_servicesInitialized)
            {
                _internalServices = provider.CreatePluginServiceProvider();
                _servicesInitialized = true;
            }

            return _internalServices;
        }
    }

    /// <summary>释放随本 Shell 缓存的 EF 内部服务容器。</summary>
    public void Dispose()
    {
        IServiceProvider? services;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            services = _internalServices;
            _internalServices = null;
        }

        (services as IDisposable)?.Dispose();
    }
}

/// <summary>阻止通过只读插件上下文调用 SaveChanges 写入数据库（含无副本回落主库场景）。</summary>
internal sealed class ReadOnlyPluginSaveInterceptor : SaveChangesInterceptor
{
    public static readonly ReadOnlyPluginSaveInterceptor Instance = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) =>
        throw new InvalidOperationException("只读插件数据库上下文禁止写入，请使用主库插件上下文执行变更。");

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("只读插件数据库上下文禁止写入，请使用主库插件上下文执行变更。");
}

/// <summary>阻止通过只读插件上下文执行批量更新/删除或原生写命令。</summary>
internal sealed class ReadOnlyPluginCommandInterceptor : DbCommandInterceptor
{
    public static readonly ReadOnlyPluginCommandInterceptor Instance = new();

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        EnsureReadOnly(eventData);
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        EnsureReadOnly(eventData);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        EnsureReadOnly(eventData);
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        EnsureReadOnly(eventData);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        EnsureReadOnly(eventData);
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        EnsureReadOnly(eventData);
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }

    private static void EnsureReadOnly(CommandEventData eventData)
    {
        if (eventData.CommandSource is CommandSource.SaveChanges
            or CommandSource.ExecuteUpdate
            or CommandSource.ExecuteDelete
            or CommandSource.ExecuteSqlRaw
            or CommandSource.Migrations)
        {
            throw new InvalidOperationException("只读插件数据库上下文禁止写入，请使用主库插件上下文执行变更。");
        }
    }
}

/// <summary>卸载并删数据：清掉文档、它名下的设置、激活状态。插件自己的表由它的 <c>OnUninstallingAsync</c> 负责。</summary>
public sealed class PluginDataEraser(IServiceScopeFactory scopes) : IPluginDataEraser
{
    /// <inheritdoc />
    public async Task EraseAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Documents.Where(d => d.PluginId == pluginId).ExecuteDeleteAsync(cancellationToken);
        await db.Settings.Where(s => s.Owner == pluginId).ExecuteDeleteAsync(cancellationToken);
        await db.PluginStates.Where(s => s.Id == pluginId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
