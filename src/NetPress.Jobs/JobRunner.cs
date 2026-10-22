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

namespace NetPress.Jobs;

/// <summary>
/// <see cref="IJobRunner"/> 的实现，每个 Shell 一份。领取任务是一次「比较并交换」的 UPDATE（<c>WHERE id = ? AND status = pending</c>），
/// 多节点并行不重复；租约到期的任务放回队列；失败按指数退避重试，超过次数进死信。处理器在新的服务作用域里构造并执行。
/// </summary>
public sealed class JobRunner : IJobRunner
{
    private static readonly MethodInfo InvokeHandlerMethod = typeof(JobRunner).GetMethod(nameof(InvokeHandlerAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly ConcurrentDictionary<Type, MethodInfo> InvokeCache = new();

    private readonly IServiceScopeFactory _scopes;
    private readonly IJobRegistry _registry;
    private readonly JobsOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<JobRunner> _logger;

    /// <summary>创建执行器。</summary>
    /// <param name="scopes">本 Shell 的作用域工厂。</param>
    /// <param name="registry">任务注册表。</param>
    /// <param name="options">选项。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="logger">日志。</param>
    public JobRunner(IServiceScopeFactory scopes, IJobRegistry registry, JobsOptions options, TimeProvider timeProvider, ILogger<JobRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _scopes = scopes;
        _registry = registry;
        _options = options;
        _time = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<int> ScheduleDueAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var scheduled = 0;
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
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

            db.Jobs.Add(new JobRecord
            {
                PluginId = definition.PluginId,
                Type = definition.Type,
                Payload = "{}",
                UniqueKey = key,
                RunAt = due,
                MaxAttempts = definition.MaxAttempts,
                Status = JobStatus.Pending,
                CreatedAt = now,
            });
            await db.SaveChangesAsync(cancellationToken);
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
            var reclaimed = await db.Jobs.Where(j => j.Status == JobStatus.Running && j.LeaseUntil != null && j.LeaseUntil < now)
                .ExecuteUpdateAsync(s => s.SetProperty(static j => j.Status, JobStatus.Pending).SetProperty(static j => j.LeaseUntil, (DateTime?)null), cancellationToken);
            if (reclaimed > 0)
            {
                JobLog.LeasesReclaimed(_logger, reclaimed);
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
        var leased = await db.Jobs.Where(j => j.Id == id && (j.Status == JobStatus.Pending || j.Status == JobStatus.Failed))
            .ExecuteUpdateAsync(s => s
                .SetProperty(static j => j.Status, JobStatus.Running)
                .SetProperty(static j => j.LeaseUntil, leaseUntil)
                .SetProperty(static j => j.Attempts, static j => j.Attempts + 1), cancellationToken);
        if (leased == 0)
        {
            return false;
        }

        var row = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, cancellationToken);
        var job = JobQueue.Map(row);
        var definition = _registry.Find(job.Type);
        if (definition is null)
        {
            await db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(s => s.SetProperty(static j => j.Status, JobStatus.Pending).SetProperty(static j => j.LeaseUntil, (DateTime?)null), cancellationToken);
            return false;
        }

        JobLog.Started(_logger, job.Id, job.Type, job.Attempts);
        var started = _time.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.LeaseDuration);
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
                var payload = JsonSerializer.Deserialize(job.Payload, definition.PayloadType, JobJson.Options) ?? throw new InvalidOperationException("负载为空");
                var invoke = InvokeCache.GetOrAdd(definition.PayloadType, static t => InvokeHandlerMethod.MakeGenericMethod(t));
                await (Task)invoke.Invoke(null, [handler, payload, context])!;
            }

            var finished = _time.GetUtcNow().UtcDateTime;
            await db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(static j => j.Status, JobStatus.Succeeded)
                .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                .SetProperty(static j => j.LastError, (string?)null)
                .SetProperty(static j => j.CompletedAt, finished), cancellationToken);
            var elapsed = _time.GetElapsedTime(started).TotalMilliseconds;
            JobLog.Succeeded(_logger, job.Id, job.Type, elapsed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 宿主关闭：放回队列，租约到期前别的节点也能接手
            await db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(s => s.SetProperty(static j => j.Status, JobStatus.Pending).SetProperty(static j => j.LeaseUntil, (DateTime?)null), CancellationToken.None);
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
                await db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(s => s
                    .SetProperty(static j => j.Status, JobStatus.Dead)
                    .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                    .SetProperty(static j => j.LastError, message)
                    .SetProperty(static j => j.CompletedAt, finished), CancellationToken.None);
                JobLog.Dead(_logger, reason, job.Id, job.Type, job.Attempts);
            }
            else
            {
                var delay = TimeSpan.FromTicks(Math.Min(_options.RetryBaseDelay.Ticks * (1L << Math.Min(job.Attempts - 1, 20)), _options.MaxRetryDelay.Ticks));
                var retryAt = finished + delay;
                await db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(s => s
                    .SetProperty(static j => j.Status, JobStatus.Failed)
                    .SetProperty(static j => j.LeaseUntil, (DateTime?)null)
                    .SetProperty(static j => j.LastError, message)
                    .SetProperty(static j => j.RunAt, retryAt), CancellationToken.None);
                JobLog.Failed(_logger, reason, job.Id, job.Type, job.Attempts, retryAt);
            }
        }

        return true;
    }

    private static Task InvokeHandlerAsync<TPayload>(object handler, object payload, JobContext context) =>
        ((IJobHandler<TPayload>)handler).HandleAsync((TPayload)payload, context);
}
