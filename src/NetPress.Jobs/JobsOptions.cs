namespace NetPress.Jobs;

/// <summary>任务子系统的宿主级选项（配置节 <c>Jobs</c>）。</summary>
public sealed class JobsOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Jobs";

    /// <summary>是否在本进程里跑工作者（宿主开，命令行关）。</summary>
    public bool Worker { get; set; } = true;

    /// <summary>工作者轮询间隔。</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>每轮最多执行几个任务。</summary>
    public int BatchSize { get; set; } = 10;

    /// <summary>租约时长：超过没完成视为节点崩溃，任务放回队列。</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>重试退避的基数：第 n 次失败后等 <c>基数 × 2^(n-1)</c>，封顶 <see cref="MaxRetryDelay"/>。</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>重试等待上限。</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromHours(1);

    /// <summary>调度周期任务时往回看多久：错过的时点只补最近一个。</summary>
    public TimeSpan CronLookback { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>回收站里放多久之后彻底删除。</summary>
    public TimeSpan TrashRetention { get; set; } = TimeSpan.FromDays(30);
}
