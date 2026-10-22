namespace NetPress.Kernel.Hooks;

/// <summary>处理器抛异常时的策略。</summary>
public enum HookExceptionPolicy
{
    /// <summary>生产环境：记录错误、计入熔断、继续执行其余处理器（Filter 丢弃该处理器的结果，接管视为未处理）。</summary>
    Isolate,

    /// <summary>开发环境：直接抛出，便于发现问题。</summary>
    Throw,
}

/// <summary>钩子表的运行选项，每个 Shell 一份。</summary>
public sealed class HookOptions
{
    /// <summary>异常策略，默认隔离。</summary>
    public HookExceptionPolicy ExceptionPolicy { get; set; } = HookExceptionPolicy.Isolate;

    /// <summary>是否统计每个处理器的调用次数、耗时与错误数（诊断页用）。默认开启，每次调用多一次时间戳；关掉热点路径零开销。</summary>
    public bool CollectStatistics { get; set; } = true;

    /// <summary>同一钩子嵌套触发的最大深度，超过即抛 <see cref="HookRecursionException"/>。</summary>
    public int MaxDepth { get; set; } = 32;

    /// <summary>熔断阈值：同一插件在 <see cref="FaultWindow"/> 内出错达到这个次数即标记为故障。</summary>
    public int FaultThreshold { get; set; } = 10;

    /// <summary>熔断的时间窗。</summary>
    public TimeSpan FaultWindow { get; set; } = TimeSpan.FromMinutes(5);
}
