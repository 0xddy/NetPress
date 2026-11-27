using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Cronos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;

namespace NetPress.Jobs;

/// <summary>
/// <see cref="IJobRunner"/> 的实现，每个 Shell 一份。领取任务是一次「比较并交换」的 UPDATE（<c>WHERE id = ? AND status = pending</c>），
/// 多节点并行不重复；租约到期的任务放回队列；失败按指数退避重试，超过次数进死信。处理器在新的服务作用域里构造并执行。
/// </summary>
public sealed class JobRunner : IJobRunner
{
    private static readonly MethodInfo InvokeHandlerMethod = typeof(JobRunner).GetMethod(nameof(InvokeHandlerAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private readonly ConcurrentDictionary<Type, MethodInfo> _invokeCache = new();

    private readonly IServiceScopeFactory _scopes;
    private readonly IJobRegistry _registry;
    private readonly JobsOptions _options;
    private readonly TimeProvider _time;
    private readonly JobJson _json;
    private readonly ILogger<JobRunner> _logger;
    private readonly IPluginFaultReporter? _faults;
    private readonly IReadOnlyList<PluginContext>? _plugins;

    /// <summary>创建执行器。</summary>
    /// <param name="scopes">本 Shell 的作用域工厂。</param>
    /// <param name="registry">任务注册表。</param>
    /// <param name="options">选项。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="json">本 Shell 的负载序列化选项。</param>
    /// <param name="logger">日志。</param>
    /// <param name="faults">插件故障上报（宿主单例，转发进 Shell 容器）；为 <see langword="null"/> 时任务失败不计入熔断。</param>
    /// <param name="plugins">本 Shell 的插件，用来认出内置模块（内置模块不熔断）。</param>
    public JobRunner(IServiceScopeFactory scopes, IJobRegistry registry, JobsOptions options, TimeProvider timeProvider, JobJson json, ILogger<JobRunner> logger, IPluginFaultReporter? faults = null, IReadOnlyList<PluginContext>? plugins = null)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(logger);
        _scopes = scopes;
        _registry = registry;
        _options = options;
        _time = timeProvider;
        _json = json;
        _logger = logger;
        _faults = faults;
        _plugins = plugins;
    }

    /// <inheritdoc />
    public async Task<int> ScheduleDueAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var scheduled = 0;
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var provider = scope.ServiceProvider.GetRequiredService<IDatabaseProvider>();
        foreach (var definition in _registry.All.Where(static d => d.IsRecurring))
        {
            var cron = CronExpression.Parse(definition.Cron!);
            var due = cron.GetOccurrences(now - _options.CronLookback, now, fromInclusive: true, toInclusive: true).LastOrDefault();
            if (due == default)
            {
                continue;
            }

            var key = string.Create(CultureInfo.InvariantCulture, $"recurring:{definition.Type}:{due:yyyyMMddHHmm}");
            if (await db.Jobs.AsNoTracking().AnyAsync(j => j.UniqueKey == key, cancellationToken))
            {
                continue;
            }

            var row = new JobRecord
            {
                PluginId = definition.PluginId,
                Type = definition.Type,
                Payload = "{}",
                UniqueKey = key,
                ActiveKey = key,
                ScheduleKey = key,
                RunAt = due,
                MaxAttempts = definition.MaxAttempts,
                Status = JobStatus.Pending,
                CreatedAt = now,
            };
            if (!ReferenceEquals(await JobInsertion.SaveAsync(db, provider, row, cancellationToken), row))
            {
                continue;
            }
            scheduled++;
            JobLog.Scheduled(_logger, definition.Type, due);
        }

        return scheduled;
    }

    /// <inheritdoc />
    public async Task<int> RunPendingAsync(int max = 10, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        var executed = 0;
        var types = _registry.All.Select(static d => d.Type).ToList();
        if (types.Count == 0)
        {
            return 0;
        }

        List<long> candidates;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var now = _time.GetUtcNow().UtcDateTime;
            var deadLettered = await db.Jobs
                .Where(j => j.Status == JobStatus.Running && j.LeaseUntil != null && j.LeaseUntil < now && j.Attempts >= j.MaxAttempts)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(static j => j.Status, JobStatus.Dead)
                    .SetProperty(static j => j.ActiveKey, (string?)null)
                    .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                    .SetProperty(static j => j.LeaseId, (Guid?)null)
                    .SetProperty(static j => j.CompletedAt, now)
                    .SetProperty(static j => j.LastError, "Timeout: 租约多次过期，已达到最大尝试次数"), cancellationToken);
            var reclaimed = await db.Jobs
                .Where(j => j.Status == JobStatus.Running && j.LeaseUntil != null && j.LeaseUntil < now && j.Attempts < j.MaxAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(static j => j.Status, JobStatus.Pending)
                    .SetProperty(static j => j.LeaseUntil, (DateTime?)null).SetProperty(static j => j.LeaseId, (Guid?)null), cancellationToken);
            if (reclaimed + deadLettered > 0)
            {
                JobLog.LeasesReclaimed(_logger, reclaimed + deadLettered);
            }

            candidates = await db.Jobs.AsNoTracking()
                .Where(j => (j.Status == JobStatus.Pending || j.Status == JobStatus.Failed) && j.RunAt <= now && types.Contains(j.Type))
                .OrderBy(static j => j.RunAt).ThenBy(static j => j.Id)
                .Take(max)
                .Select(static j => j.Id)
                .ToListAsync(cancellationToken);
        }

        foreach (var id in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await RunOneAsync(id, cancellationToken))
            {
                executed++;
            }
        }

        return executed;
    }

    /// <summary>领取并执行一个任务；领不到（被别的节点抢了）返回 <see langword="false"/>。</summary>
    private async Task<bool> RunOneAsync(long id, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var now = _time.GetUtcNow().UtcDateTime;
        var leaseUntil = now + _options.LeaseDuration;
        var leaseId = Guid.NewGuid();
        var leased = await db.Jobs.Where(j => j.Id == id && j.RunAt <= now && (j.Status == JobStatus.Pending || j.Status == JobStatus.Failed))
            .ExecuteUpdateAsync(s => s
                .SetProperty(static j => j.Status, JobStatus.Running)
                .SetProperty(static j => j.LeaseId, leaseId)
                .SetProperty(static j => j.LeaseUntil, leaseUntil)
                .SetProperty(static j => j.Attempts, static j => j.Attempts + 1), cancellationToken);
        if (leased == 0)
        {
            return false;
        }

        // 租约可能在数据库往返期间被回收。读取和所有写回都绑定本次领取的标识。
        var owned = db.Jobs.Where(j => j.Id == id && j.Status == JobStatus.Running && j.LeaseId == leaseId);
        var row = await owned.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return false;
        }

        var job = JobQueue.Map(row);
        var definition = _registry.Find(job.Type);
        if (definition is null)
        {
            await owned.ExecuteUpdateAsync(s => s
                .SetProperty(static j => j.Status, JobStatus.Pending)
                .SetProperty(static j => j.Attempts, static j => j.Attempts > 0 ? j.Attempts - 1 : 0)
                .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                .SetProperty(static j => j.LeaseId, (Guid?)null), cancellationToken);
            return false;
        }

        JobLog.Started(_logger, job.Id, job.Type, job.Attempts);
        var started = _time.GetTimestamp();
        using var leaseTimeout = new CancellationTokenSource(_options.LeaseDuration, _time);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, leaseTimeout.Token);
        try
        {
            var context = new JobContext { Job = job, Services = scope.ServiceProvider, Attempt = job.Attempts, CancellationToken = timeout.Token };
            var handler = ActivatorUtilities.CreateInstance(scope.ServiceProvider, definition.HandlerType);
            if (definition.PayloadType is null)
            {
                await ((IJob)handler).RunAsync(context);
            }
            else
            {
                var payload = JsonSerializer.Deserialize(job.Payload, definition.PayloadType, _json.Options) ?? throw new InvalidOperationException("负载为空");
                var invoke = _invokeCache.GetOrAdd(definition.PayloadType, static t => InvokeHandlerMethod.MakeGenericMethod(t));
                // DoNotWrapExceptions 让同步抛出与异步失败走同一条取消 / 失败分支，并保留原始堆栈。
                await (Task)invoke.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [handler, payload, context], CultureInfo.InvariantCulture)!;
            }

            var finished = _time.GetUtcNow().UtcDateTime;
            var completed = await owned.ExecuteUpdateAsync(s => s
                .SetProperty(static j => j.Status, JobStatus.Succeeded)
                .SetProperty(static j => j.ActiveKey, (string?)null)
                .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                .SetProperty(static j => j.LeaseId, (Guid?)null)
                .SetProperty(static j => j.LastError, (string?)null)
                .SetProperty(static j => j.CompletedAt, finished), CancellationToken.None);
            if (completed > 0)
            {
                var elapsed = _time.GetElapsedTime(started).TotalMilliseconds;
                JobLog.Succeeded(_logger, job.Id, job.Type, elapsed);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 宿主关闭：放回队列并回退本次未完成的尝试次数，租约到期前别的节点也能接手
            await owned.ExecuteUpdateAsync(s => s
                .SetProperty(static j => j.Status, JobStatus.Pending)
                .SetProperty(static j => j.Attempts, static j => j.Attempts > 0 ? j.Attempts - 1 : 0)
                .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                .SetProperty(static j => j.LeaseId, (Guid?)null), CancellationToken.None);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var reason = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
            var message = reason.GetType().Name + ": " + reason.Message;
            if (message.Length > 4000)
            {
                message = message[..4000];
            }

            var finished = _time.GetUtcNow().UtcDateTime;
            if (job.Attempts >= job.MaxAttempts)
            {
                var completed = await owned.ExecuteUpdateAsync(s => s
                    .SetProperty(static j => j.Status, JobStatus.Dead)
                    .SetProperty(static j => j.ActiveKey, (string?)null)
                    .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                    .SetProperty(static j => j.LeaseId, (Guid?)null)
                    .SetProperty(static j => j.LastError, message)
                    .SetProperty(static j => j.CompletedAt, finished), CancellationToken.None);
                if (completed == 0)
                {
                    return true;
                }

                JobLog.Dead(_logger, reason, job.Id, job.Type, job.Attempts);
            }
            else
            {
                var delay = TimeSpan.FromTicks(Math.Min(_options.RetryBaseDelay.Ticks * (1L << Math.Min(job.Attempts - 1, 20)), _options.MaxRetryDelay.Ticks));
                var retryAt = finished + delay;
                var completed = await owned.ExecuteUpdateAsync(s => s
                    .SetProperty(static j => j.Status, JobStatus.Failed)
                    .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                    .SetProperty(static j => j.LeaseId, (Guid?)null)
                    .SetProperty(static j => j.LastError, message)
                    .SetProperty(static j => j.RunAt, retryAt), CancellationToken.None);
                if (completed == 0)
                {
                    return true;
                }

                JobLog.Failed(_logger, reason, job.Id, job.Type, job.Attempts, retryAt);
            }

            if (reason is not JobRetryException)
                ReportFault(definition, reason);
        }

        return true;
    }

    /// <summary>任务失败计入插件熔断；真正的宿主停止已在取消分支归还租约，不进入这里。</summary>
    private void ReportFault(JobDefinition definition, Exception reason)
    {
        if (_faults is null)
        {
            return;
        }

        var pluginId = definition.PluginId;
        if (string.IsNullOrEmpty(pluginId) || string.Equals(pluginId, RegistrySet.CorePluginId, StringComparison.Ordinal))
        {
            return;
        }

        if (_plugins?.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.Ordinal)) is { IsBuiltIn: true })
        {
            return;   // 内置模块不熔断
        }

        _faults.Report(pluginId, reason);
    }

    private static Task InvokeHandlerAsync<TPayload>(object handler, object payload, JobContext context) =>
        ((IJobHandler<TPayload>)handler).HandleAsync((TPayload)payload, context);
}
