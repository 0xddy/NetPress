using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Hooks;

namespace NetPress.Kernel.Hooks;

/// <summary>
/// 构建期的钩子表：按插件依赖顺序为每个插件取一个 <see cref="IHookRegistrar"/>，收集登记与移除请求，
/// <see cref="Build"/> 时处理移除、排序、校验并冻结为 <see cref="HookTable"/>。构建后不可再登记。
/// </summary>
public sealed class HookTableBuilder
{
    private readonly Dictionary<string, HookRegistration> _byId = new(StringComparer.Ordinal);
    private readonly List<HookRegistration> _registrations = [];
    private readonly List<(string HandlerId, string RemovedBy)> _removals = [];
    private readonly List<string> _warnings = [];
    private readonly HookOptions _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private int _pluginCount;
    private int _registrationCount;
    private bool _built;

    /// <summary>创建构建器。</summary>
    /// <param name="options">运行选项；缺省为默认值。</param>
    /// <param name="loggerFactory">日志工厂；缺省不记日志。</param>
    /// <param name="timeProvider">时钟，熔断计数用；缺省为系统时钟。</param>
    public HookTableBuilder(HookOptions? options = null, ILoggerFactory? loggerFactory = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new HookOptions();
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger("NetPress.Hooks");
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>构建期收集到的告警（移除不存在的处理器、约束指向不存在的处理器）。</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>为一个插件取注册器。调用顺序就是插件的加载顺序，用于稳定排序。</summary>
    /// <param name="plugin">插件身份。</param>
    /// <returns>该插件的注册器。</returns>
    public IHookRegistrar ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        EnsureOpen();
        return new PluginHookRegistrar(this, plugin, _pluginCount++);
    }

    /// <summary>处理移除、排序、校验，冻结为运行期钩子表。只能调用一次。</summary>
    /// <returns>冻结后的钩子表。</returns>
    /// <exception cref="HookBuildException">处理器 ID 重复或约束成环。</exception>
    public HookTable Build()
    {
        EnsureOpen();
        _built = true;

        foreach (var (handlerId, removedBy) in _removals)
        {
            if (_byId.TryGetValue(handlerId, out var registration))
            {
                registration.Info = registration.Info with { RemovedBy = removedBy };
            }
            else
            {
                Warn($"插件 {removedBy} 要移除的处理器「{handlerId}」不存在");
            }
        }

        var whole = new Dictionary<HookKey, List<HookRegistration>>();
        var keyed = new Dictionary<HookKey, List<HookRegistration>>();
        var maxOrdinal = -1;
        foreach (var registration in _registrations)
        {
            if (registration.Info.IsRemoved)
            {
                continue;
            }

            var hook = registration.Info.Hook;
            var map = hook.IsKeyed ? keyed : whole;
            if (!map.TryGetValue(hook, out var list))
            {
                list = [];
                map[hook] = list;
            }

            list.Add(registration);
            maxOrdinal = Math.Max(maxOrdinal, hook.Ordinal);
            if (hook.Parent is { } parent)
            {
                maxOrdinal = Math.Max(maxOrdinal, parent.Ordinal);
            }
        }

        var useArray = maxOrdinal < 2048;
        var slots = useArray ? new object?[maxOrdinal + 1] : [];
        var overflowSlots = useArray ? null : new Dictionary<HookKey, object>(ReferenceEqualityComparer.Instance);
        var order = new Dictionary<HookKey, HookHandlerInfo[]>();
        var entries = new List<HookEntry>();
        var seenHandlers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (hook, list) in whole)
        {
            Freeze(hook, list, slots, overflowSlots, order, entries, seenHandlers);
        }

        foreach (var (slot, list) in keyed)
        {
            // 带键槽位的调度集合 = 整体订阅者 ∪ 该键的订阅者，冻结时预先合并排序
            var merged = whole.TryGetValue(slot.Parent!, out var wholeList) ? [.. wholeList, .. list] : list;
            Freeze(slot, merged, slots, overflowSlots, order, entries, seenHandlers);
        }

        var faults = new PluginFaultTracker(_options.FaultThreshold, _options.FaultWindow, _time);
        var frozenOverflow = overflowSlots is { Count: > 0 } ? overflowSlots.ToFrozenDictionary(ReferenceEqualityComparer.Instance) : null;
        return new HookTable(slots, frozenOverflow, order, [.. _registrations.Select(static r => r.Info)], [.. entries], [.. _warnings], _options, faults, _logger);
    }

    internal int NextRegistrationOrder() => _registrationCount++;

    internal void Add(HookRegistration registration)
    {
        EnsureOpen();
        if (!_byId.TryAdd(registration.Info.Id, registration))
        {
            var existing = _byId[registration.Info.Id];
            throw new HookBuildException($"处理器 ID「{registration.Info.Id}」重复：已登记在钩子 {existing.Info.Hook}，又登记到 {registration.Info.Hook}。同一插件内的处理器名字必须唯一", registration.Info.PluginId);
        }

        _registrations.Add(registration);
    }

    internal void Remove(string handlerId, string removedBy)
    {
        EnsureOpen();
        _removals.Add((handlerId, removedBy));
    }

    private void Freeze(HookKey hook, List<HookRegistration> list, object?[] slots, Dictionary<HookKey, object>? overflowSlots, Dictionary<HookKey, HookHandlerInfo[]> order, List<HookEntry> entries, HashSet<string> seenHandlers)
    {
        var sorted = HookOrdering.Sort(hook, list, _warnings);
        var built = sorted[0].BuildEntries(sorted, _options.CollectStatistics);
        if (overflowSlots is not null)
        {
            overflowSlots[hook] = built;
        }
        else
        {
            slots[hook.Ordinal] = built;
        }

        order[hook] = [.. sorted.Select(static r => r.Info)];
        foreach (var entry in built)
        {
            if (seenHandlers.Add(entry.Info.Id))
            {
                entries.Add(entry);
            }
        }
    }

    private void Warn(string message)
    {
        _warnings.Add(message);
        HookLog.BuildWarning(_logger, message);
    }

    private void EnsureOpen()
    {
        if (_built)
        {
            throw new InvalidOperationException("钩子表已冻结，只能在 Shell 构建期（Plugin.Configure）注册");
        }
    }
}
