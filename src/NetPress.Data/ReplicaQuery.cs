using System.Data.Common;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Diagnostics;

namespace NetPress.Data;

internal sealed record ReplicaTarget(IDatabaseReadReplicaProvider Provider, DbContextOptions<NetPressDbContext> Options, TimeSpan Timeout);

/// <summary>执行可重放并已物化的公开查询。写入、迁移及当前事务始终使用原上下文。</summary>
public sealed partial class ReplicaQuery
{
    private readonly ReplicaTarget _target;
    private readonly NetPressDbContext _primary;
    private readonly SiteSnapshotProvider _site;
    private readonly DatabaseCacheRevision _revision;
    private readonly IHttpContextAccessor _requests;
    private readonly TimeProvider _clock;
    private readonly ILogger<ReplicaQuery> _logger;

    internal ReplicaQuery(ReplicaTarget target, NetPressDbContext primary, SiteSnapshotProvider site, DatabaseCacheRevision revision,
        IHttpContextAccessor requests, TimeProvider clock, ILogger<ReplicaQuery> logger) =>
        (_target, _primary, _site, _revision, _requests, _clock, _logger) = (target, primary, site, revision, requests, clock, logger);

    /// <summary>只在匿名读取请求内尝试副本。管理、预览和非读取请求保留主库视图。</summary>
    public bool AllowsRequest => _requests.HttpContext is { } http && !_primary.RequiresPrimaryRead
        && PublicReadCache.AllowsRequest(http, allowHead: true, allowRevalidation: true)
        && !http.Request.Query.ContainsKey("preview") && !http.Request.Query.ContainsKey("password")
        && http.Request.Query["context"] != "edit";

    /// <summary>校验副本已重放的已提交版本，再从同一快照读取。复制延迟或连接失败时重放到主库一次。</summary>
    /// <typeparam name="T">已物化的结果类型。</typeparam>
    /// <param name="read">纯读取委托。应在返回前完成全部访问。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<T> ReadAsync<T>(Func<NetPressDbContext, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (!AllowsRequest || _site.Current.Uid == Guid.Empty)
            return await read(_primary, cancellationToken);

        var uid = _site.Current.Uid;
        var revision = await _revision.ReadAsync(cancellationToken);
        using var budget = new CancellationTokenSource(_target.Timeout, _clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
        try
        {
            await using var replica = new NetPressDbContext(_target.Options, _clock);
            await using var transaction = await _target.Provider.BeginReplicaReadAsync(replica, timeout.Token);
            await using var command = replica.Database.GetDbConnection().CreateCommand();
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = $"SELECT revision FROM {PublicOutputRevisionTables.Name} WHERE id = 1";
            var observed = await command.ExecuteObservedScalarAsync(timeout.Token);
            if (observed is not null and not DBNull && Convert.ToInt64(observed, CultureInfo.InvariantCulture) == revision
                && await replica.Sites.AsNoTracking().AnyAsync(site => site.Uid == uid, timeout.Token))
            {
                var result = await read(replica, timeout.Token);
                await transaction.CommitAsync(timeout.Token);
                return result;
            }
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            ReadTimedOut(_logger);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is DbException or TimeoutException or IOException)
        {
            ReadFailed(_logger);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return await read(_primary, cancellationToken);
    }

    internal static void Register(IServiceCollection shell, IDatabaseProvider provider, string connectionString, int timeoutSeconds)
    {
        if (provider is not IDatabaseReadReplicaProvider reader || provider is not IPublicPageRevisionProvider)
            throw new InvalidOperationException("此数据库引擎不支持配置读副本。");
        ArgumentOutOfRangeException.ThrowIfLessThan(timeoutSeconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(timeoutSeconds, 30);
        var options = new DbContextOptionsBuilder<NetPressDbContext>();
        reader.ConfigureReplica(options, connectionString);
        options.DisableDatabaseRevisionTracking();
        shell.AddSingleton(new ReplicaTarget(reader, options.Options, TimeSpan.FromSeconds(timeoutSeconds)));
        shell.AddScoped(static sp => new ReplicaQuery(sp.GetRequiredService<ReplicaTarget>(), sp.GetRequiredService<NetPressDbContext>(),
            sp.GetRequiredService<SiteSnapshotProvider>(), sp.GetRequiredKeyedService<DatabaseCacheRevision>(typeof(IPublicPageRevisionProvider)),
            sp.GetRequiredService<IHttpContextAccessor>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<ReplicaQuery>>()));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "读副本在预算内未返回，使用主库。")]
    private static partial void ReadTimedOut(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "读副本读取失败，使用主库。")]
    private static partial void ReadFailed(ILogger logger);
}

/// <summary>由 EF 提供命令来源。原生执行入口视为可能写入，无须解析任何 SQL 文本。</summary>
internal sealed class PrimaryCommandInterceptor : DbCommandInterceptor
{
    public static PrimaryCommandInterceptor Instance { get; } = new();

    public override InterceptionResult<DbCommand> CommandCreating(CommandCorrelatedEventData eventData, InterceptionResult<DbCommand> result)
    {
        if (eventData.Context is NetPressDbContext database && eventData.CommandSource is
            CommandSource.SaveChanges or CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete or CommandSource.ExecuteSqlRaw)
        {
            database.MarkPrimaryCommand();
        }
        return result;
    }
}
