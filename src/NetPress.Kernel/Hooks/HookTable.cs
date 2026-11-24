using System.Collections.Frozen;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using NetPress.Hooks;
using NetPress.Shells;

namespace NetPress.Kernel.Hooks;

/// <summary>
/// 冻结后的钩子表，每个 Shell 一份。槽位数组按 <see cref="HookKey.Ordinal"/> 索引：
/// 没有处理器的钩子只是一次数组读取加空判断；有处理器时是一个 <see langword="for"/> 循环调用强类型委托，没有装箱。
/// 带键槽位在冻结时已合并了整体订阅者；冻结后才出现的键退化为整体订阅者。
/// </summary>
public sealed class HookTable
{
    private static readonly ActivitySource Activities = new("NetPress.Hooks");
    private static readonly AsyncLocal<int> AsyncDepth = new();

    [ThreadStatic]
    private static int _syncDepth;

    private readonly object?[] _slots;
    private readonly FrozenDictionary<HookKey, object>? _overflowSlots;
    private readonly Dictionary<HookKey, HookHandlerInfo[]> _order;
    private readonly HookHandlerInfo[] _handlers;
    private readonly HookEntry[] _entries;
    private readonly string[] _warnings;
    private readonly ILogger _logger;
    private readonly bool _isolate;
    private readonly bool _statistics;
    private readonly int _maxDepth;

    internal HookTable(
        object?[] slots,
        FrozenDictionary<HookKey, object>? overflowSlots,
        Dictionary<HookKey, HookHandlerInfo[]> order,
        HookHandlerInfo[] handlers,
        HookEntry[] entries,
        string[] warnings,
        HookOptions options,
        PluginFaultTracker faults,
        ILogger logger)
    {
        _slots = slots;
        _overflowSlots = overflowSlots;
        _order = order;
        _handlers = handlers;
        _entries = entries;
        _warnings = warnings;
        _logger = logger;
        _isolate = options.ExceptionPolicy == HookExceptionPolicy.Isolate;
        _statistics = options.CollectStatistics;
        _maxDepth = options.MaxDepth;
        Faults = faults;
    }

    /// <summary>全部登记（含被移除的），诊断页用。</summary>
    public IReadOnlyList<HookHandlerInfo> Handlers => _handlers;

    /// <summary>构建期告警。</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>熔断计数。</summary>
    public PluginFaultTracker Faults { get; }

    /// <summary>是否在统计。</summary>
    public bool CollectsStatistics => _statistics;

    /// <summary>某个钩子或槽位实际的调度顺序（不含被移除的）。冻结后才出现的键给出整体订阅者的顺序。</summary>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <returns>按调度顺序排列的处理器信息。</returns>
    public IReadOnlyList<HookHandlerInfo> Describe(HookKey hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        if (_order.TryGetValue(hook, out var infos))
        {
            return infos;
        }

        return hook.Parent is { } parent && _order.TryGetValue(parent, out var inherited) ? inherited : [];
    }

    /// <summary>每个处理器的运行统计快照；未开启统计时全为零。</summary>
    /// <returns>统计列表。</returns>
    public IReadOnlyList<HookHandlerStatistics> Statistics() =>
        [.. _entries.Select(static e => e.Statistics?.Snapshot(e.Info.Id) ?? new HookHandlerStatistics(e.Info.Id, 0, 0, TimeSpan.Zero))];

    /// <summary>是否有处理器。</summary>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <returns>有任何处理器时为 <see langword="true"/>。</returns>
    public bool HasHandlers(HookKey hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        return GetSlot(hook) is not null;
    }

    /// <summary>应用同步过滤器。没有处理器时原样返回，不分配。</summary>
    /// <typeparam name="TValue">被过滤的值。</typeparam>
    /// <typeparam name="TArgs">附带参数。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="value">初始值。</param>
    /// <param name="args">附带参数。</param>
    /// <returns>过滤后的值。</returns>
    public TValue Apply<TValue, TArgs>(FilterHook<TValue, TArgs> hook, TValue value, TArgs args)
    {
        ArgumentNullException.ThrowIfNull(hook);
        var slot = GetSlot(hook);
        return slot is null ? value : ApplyCore(hook, (FilterEntry<TValue, TArgs>[])slot, value, args);
    }

    /// <summary>触发事件。</summary>
    /// <typeparam name="TArgs">事件参数。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="args">事件参数。</param>
    /// <param name="services">当前作用域的服务。</param>
    /// <param name="shell">当前 Shell 的描述。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    public ValueTask DoAsync<TArgs>(ActionHook<TArgs> hook, TArgs args, IServiceProvider services, ShellDescriptor shell, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hook);
        var slot = GetSlot(hook);
        return slot is null
            ? ValueTask.CompletedTask
            : DoCoreAsync(hook, (ActionEntry<TArgs>[])slot, args, new HookContext { Services = services, Shell = shell, CancellationToken = cancellationToken });
    }

    /// <summary>应用异步过滤器。</summary>
    /// <typeparam name="TValue">被过滤的值。</typeparam>
    /// <typeparam name="TArgs">附带参数。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="value">初始值。</param>
    /// <param name="args">附带参数。</param>
    /// <param name="services">当前作用域的服务。</param>
    /// <param name="shell">当前 Shell 的描述。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>过滤后的值。</returns>
    public ValueTask<TValue> ApplyAsync<TValue, TArgs>(AsyncFilterHook<TValue, TArgs> hook, TValue value, TArgs args, IServiceProvider services, ShellDescriptor shell, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hook);
        var slot = GetSlot(hook);
        return slot is null
            ? ValueTask.FromResult(value)
            : ApplyCoreAsync(hook, (AsyncFilterEntry<TValue, TArgs>[])slot, value, args, new HookContext { Services = services, Shell = shell, CancellationToken = cancellationToken });
    }

    /// <summary>尝试接管。</summary>
    /// <typeparam name="TArgs">参数。</typeparam>
    /// <typeparam name="TResult">结果。</typeparam>
    /// <param name="hook">钩子或带键槽位。</param>
    /// <param name="args">参数。</param>
    /// <param name="services">当前作用域的服务。</param>
    /// <param name="shell">当前 Shell 的描述。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>第一个接管者的结果；没有接管者时为未处理。</returns>
    public ValueTask<Takeover<TResult>> TakeoverAsync<TArgs, TResult>(TakeoverHook<TArgs, TResult> hook, TArgs args, IServiceProvider services, ShellDescriptor shell, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hook);
        var slot = GetSlot(hook);
        return slot is null
            ? ValueTask.FromResult(Takeover.Unhandled<TResult>())
            : TakeoverCoreAsync(hook, (TakeoverEntry<TArgs, TResult>[])slot, args, new HookContext { Services = services, Shell = shell, CancellationToken = cancellationToken });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private object? GetSlot(HookKey hook)
    {
        var direct = ReadSlot(hook);
        if (direct is not null)
        {
            return direct;
        }

        // 键不存在（或冻结后才出现的键）：退化为整体订阅者
        return hook.Parent is { } parent ? ReadSlot(parent) : null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private object? ReadSlot(HookKey key)
    {
        if (_overflowSlots is not null)
        {
            return _overflowSlots.GetValueOrDefault(key);
        }

        var slots = _slots;
        var ordinal = key.Ordinal;
        return (uint)ordinal < (uint)slots.Length ? slots[ordinal] : null;
    }

    private TValue ApplyCore<TValue, TArgs>(HookKey hook, FilterEntry<TValue, TArgs>[] entries, TValue value, TArgs args)
    {
        if (_syncDepth >= _maxDepth)
        {
            throw new HookRecursionException(hook.ToString(), _maxDepth);
        }

        _syncDepth++;
        try
        {
            foreach (var entry in entries)
            {
                using var activity = StartHandler(hook, entry.Info);
                var started = _statistics ? Stopwatch.GetTimestamp() : 0;
                try
                {
                    value = entry.Handler(value, args);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not HookRecursionException)
                {
                    // 丢弃这个处理器的结果，把它收到的值原样传给下一个
                    activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
                    if (!HandleFailure(hook, entry, ex))
                    {
                        throw;
                    }
                }
                finally
                {
                    entry.Statistics?.Record(started);
                }
            }

            return value;
        }
        finally
        {
            _syncDepth--;
        }
    }

    private async ValueTask DoCoreAsync<TArgs>(HookKey hook, ActionEntry<TArgs>[] entries, TArgs args, HookContext context)
    {
        EnterAsync(hook);
        foreach (var entry in entries)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            using var activity = StartHandler(hook, entry.Info);
            var started = _statistics ? Stopwatch.GetTimestamp() : 0;
            try
            {
                await entry.Handler(args, context);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not HookRecursionException)
            {
                activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
                if (!HandleFailure(hook, entry, ex))
                {
                    throw;
                }
            }
            finally
            {
                entry.Statistics?.Record(started);
            }
        }
    }

    private async ValueTask<TValue> ApplyCoreAsync<TValue, TArgs>(HookKey hook, AsyncFilterEntry<TValue, TArgs>[] entries, TValue value, TArgs args, HookContext context)
    {
        EnterAsync(hook);
        foreach (var entry in entries)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            using var activity = StartHandler(hook, entry.Info);
            var started = _statistics ? Stopwatch.GetTimestamp() : 0;
            try
            {
                value = await entry.Handler(value, args, context);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not HookRecursionException)
            {
                activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
                if (!HandleFailure(hook, entry, ex))
                {
                    throw;
                }
            }
            finally
            {
                entry.Statistics?.Record(started);
            }
        }

        return value;
    }

    private async ValueTask<Takeover<TResult>> TakeoverCoreAsync<TArgs, TResult>(HookKey hook, TakeoverEntry<TArgs, TResult>[] entries, TArgs args, HookContext context)
    {
        EnterAsync(hook);
        foreach (var entry in entries)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            using var activity = StartHandler(hook, entry.Info);
            var started = _statistics ? Stopwatch.GetTimestamp() : 0;
            try
            {
                var result = await entry.Handler(args, context);
                if (result.Handled)
                {
                    return result;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not HookRecursionException)
            {
                // 视为「未处理」，交给下一个处理器或核心默认实现
                activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
                if (!HandleFailure(hook, entry, ex))
                {
                    throw;
                }
            }
            finally
            {
                entry.Statistics?.Record(started);
            }
        }

        return Takeover.Unhandled<TResult>();
    }

    private static Activity? StartHandler(HookKey hook, HookHandlerInfo info)
    {
        var activity = Activities.StartActivity("hook.handler");
        if (activity?.IsAllDataRequested == true)
        {
            activity.SetTag("netpress.hook.name", hook.ToString());
            activity.SetTag("netpress.plugin.id", info.PluginId);
            activity.SetTag("netpress.handler.id", info.Id);
        }
        return activity;
    }

    /// <summary>异步调度的嵌套深度：AsyncLocal 的修改只向被调用方流动，处理器返回后自动恢复，不需要递减。</summary>
    private void EnterAsync(HookKey hook)
    {
        var depth = AsyncDepth.Value + 1;
        if (depth > _maxDepth)
        {
            throw new HookRecursionException(hook.ToString(), _maxDepth);
        }

        AsyncDepth.Value = depth;
    }

    /// <summary>记录处理器异常；返回是否继续执行其余处理器。</summary>
    private bool HandleFailure(HookKey hook, HookEntry entry, Exception exception)
    {
        var info = entry.Info;
        HookLog.HandlerFailed(_logger, hook.ToString(), info.Id, info.PluginId, exception);
        entry.Statistics?.RecordError();
        if (Faults.Record(info.PluginId))
        {
            HookLog.PluginFaulted(_logger, info.PluginId, Faults.CountInWindow(info.PluginId));
        }

        return _isolate;
    }
}
