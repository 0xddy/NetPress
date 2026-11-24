using System.Diagnostics;
using NetPress.Hooks;

namespace NetPress.Kernel.Hooks;

/// <summary>处理器的运行计数。只在 <see cref="HookOptions.CollectStatistics"/> 打开时创建。</summary>
internal sealed class HookStatisticsCounter
{
    private long _calls;
    private long _errors;
    private long _ticks;

    public void Record(long startTimestamp)
    {
        Interlocked.Increment(ref _calls);
        Interlocked.Add(ref _ticks, Stopwatch.GetTimestamp() - startTimestamp);
    }

    public void RecordError() => Interlocked.Increment(ref _errors);

    public HookHandlerStatistics Snapshot(string handlerId) =>
        new(handlerId, Volatile.Read(ref _calls), Volatile.Read(ref _errors), Stopwatch.GetElapsedTime(0, Volatile.Read(ref _ticks)));
}

/// <summary>冻结后的处理器条目：登记信息 + 强类型委托 + 可选计数。</summary>
internal abstract class HookEntry(HookHandlerInfo info, HookStatisticsCounter? statistics)
{
    public HookHandlerInfo Info { get; } = info;

    public HookStatisticsCounter? Statistics { get; } = statistics;
}

internal sealed class ActionEntry<TArgs>(HookHandlerInfo info, ActionHandler<TArgs> handler, HookStatisticsCounter? statistics) : HookEntry(info, statistics)
{
    public ActionHandler<TArgs> Handler { get; } = handler;
}

internal sealed class FilterEntry<TValue, TArgs>(HookHandlerInfo info, FilterHandler<TValue, TArgs> handler, HookStatisticsCounter? statistics) : HookEntry(info, statistics)
{
    public FilterHandler<TValue, TArgs> Handler { get; } = handler;
}

internal sealed class AsyncFilterEntry<TValue, TArgs>(HookHandlerInfo info, AsyncFilterHandler<TValue, TArgs> handler, HookStatisticsCounter? statistics) : HookEntry(info, statistics)
{
    public AsyncFilterHandler<TValue, TArgs> Handler { get; } = handler;
}

internal sealed class TakeoverEntry<TArgs, TResult>(HookHandlerInfo info, TakeoverHandler<TArgs, TResult> handler, HookStatisticsCounter? statistics) : HookEntry(info, statistics)
{
    public TakeoverHandler<TArgs, TResult> Handler { get; } = handler;
}

/// <summary>构建期的登记：信息 + 委托；冻结时按钩子类型生成条目数组。</summary>
internal abstract class HookRegistration(HookHandlerInfo info)
{
    public HookHandlerInfo Info { get; set; } = info;

    public HookStatisticsCounter? Statistics { get; private set; }

    internal HookStatisticsCounter? EnsureStatistics(bool collectStatistics) =>
        collectStatistics ? (Statistics ??= new HookStatisticsCounter()) : null;

    /// <summary>把同一槽位上排好序的登记变成强类型的条目数组。所有登记与本登记同属一个钩子，泛型参数必然一致。</summary>
    public abstract HookEntry[] BuildEntries(List<HookRegistration> ordered, bool collectStatistics);
}

internal sealed class ActionRegistration<TArgs>(HookHandlerInfo info, ActionHandler<TArgs> handler) : HookRegistration(info)
{
    public ActionHandler<TArgs> Handler { get; } = handler;

    public override HookEntry[] BuildEntries(List<HookRegistration> ordered, bool collectStatistics)
    {
        var entries = new ActionEntry<TArgs>[ordered.Count];
        for (var i = 0; i < entries.Length; i++)
        {
            var registration = (ActionRegistration<TArgs>)ordered[i];
            entries[i] = new ActionEntry<TArgs>(registration.Info, registration.Handler, registration.EnsureStatistics(collectStatistics));
        }

        return entries;
    }
}

internal sealed class FilterRegistration<TValue, TArgs>(HookHandlerInfo info, FilterHandler<TValue, TArgs> handler) : HookRegistration(info)
{
    public FilterHandler<TValue, TArgs> Handler { get; } = handler;

    public override HookEntry[] BuildEntries(List<HookRegistration> ordered, bool collectStatistics)
    {
        var entries = new FilterEntry<TValue, TArgs>[ordered.Count];
        for (var i = 0; i < entries.Length; i++)
        {
            var registration = (FilterRegistration<TValue, TArgs>)ordered[i];
            entries[i] = new FilterEntry<TValue, TArgs>(registration.Info, registration.Handler, registration.EnsureStatistics(collectStatistics));
        }

        return entries;
    }
}

internal sealed class AsyncFilterRegistration<TValue, TArgs>(HookHandlerInfo info, AsyncFilterHandler<TValue, TArgs> handler) : HookRegistration(info)
{
    public AsyncFilterHandler<TValue, TArgs> Handler { get; } = handler;

    public override HookEntry[] BuildEntries(List<HookRegistration> ordered, bool collectStatistics)
    {
        var entries = new AsyncFilterEntry<TValue, TArgs>[ordered.Count];
        for (var i = 0; i < entries.Length; i++)
        {
            var registration = (AsyncFilterRegistration<TValue, TArgs>)ordered[i];
            entries[i] = new AsyncFilterEntry<TValue, TArgs>(registration.Info, registration.Handler, registration.EnsureStatistics(collectStatistics));
        }

        return entries;
    }
}

internal sealed class TakeoverRegistration<TArgs, TResult>(HookHandlerInfo info, TakeoverHandler<TArgs, TResult> handler) : HookRegistration(info)
{
    public TakeoverHandler<TArgs, TResult> Handler { get; } = handler;

    public override HookEntry[] BuildEntries(List<HookRegistration> ordered, bool collectStatistics)
    {
        var entries = new TakeoverEntry<TArgs, TResult>[ordered.Count];
        for (var i = 0; i < entries.Length; i++)
        {
            var registration = (TakeoverRegistration<TArgs, TResult>)ordered[i];
            entries[i] = new TakeoverEntry<TArgs, TResult>(registration.Info, registration.Handler, registration.EnsureStatistics(collectStatistics));
        }

        return entries;
    }
}
