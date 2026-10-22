using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Shells;

namespace NetPress.Jobs;

/// <summary>
/// 宿主里的工作者：按周期取当前 Shell 的执行器，先调度到点的周期任务，再执行一批待执行任务。执行期间持有 Shell 的进入计数，
/// Shell 下线会等它把手头的任务跑完（有超时）；切换后的下一轮自然用新 Shell。
/// </summary>
public sealed class JobsWorker : BackgroundService
{
    private readonly ShellHost _shells;
    private readonly JobsOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<JobsWorker> _logger;

    /// <summary>创建工作者。</summary>
    /// <param name="shells">Shell 管理器。</param>
    /// <param name="options">选项。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="logger">日志。</param>
    public JobsWorker(ShellHost shells, JobsOptions options, TimeProvider timeProvider, ILogger<JobsWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(shells);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _shells = shells;
        _options = options;
        _time = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        JobLog.WorkerStarted(_logger, _options.PollInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                JobLog.WorkerTickFailed(_logger, ex);
            }

            try
            {
                await Task.Delay(_options.PollInterval, _time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        JobLog.WorkerStopped(_logger);
    }

    /// <summary>跑一轮：调度 + 执行。公开给测试与诊断。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行的任务数；Shell 未就绪为 0。</returns>
    public async Task<int> TickAsync(CancellationToken cancellationToken = default)
    {
        if (!_shells.IsReady)
        {
            return 0;
        }

        var shell = _shells.Current;
        if (!shell.TryEnter())
        {
            return 0;
        }

        try
        {
            var runner = shell.Services.GetRequiredService<IJobRunner>();
            await runner.ScheduleDueAsync(cancellationToken);
            return await runner.RunPendingAsync(_options.BatchSize, cancellationToken);
        }
        finally
        {
            shell.Exit();
        }
    }
}
