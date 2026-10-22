using NetPress.Hooks;

namespace NetPress.Kernel.Hooks;

/// <summary>钩子类型。</summary>
public enum HookKind
{
    /// <summary>事件。</summary>
    Action,

    /// <summary>同步过滤。</summary>
    Filter,

    /// <summary>异步过滤。</summary>
    AsyncFilter,

    /// <summary>接管。</summary>
    Takeover,
}

/// <summary>一个处理器的登记信息：ID、归属、钩子、优先级、约束、是否被移除。诊断页据此列出每个钩子的全部处理器。</summary>
public sealed record HookHandlerInfo
{
    /// <summary>完整 ID：<c>{插件ID}.{名字}</c>。</summary>
    public required string Id { get; init; }

    /// <summary>注册它的插件。</summary>
    public required string PluginId { get; init; }

    /// <summary>所在的钩子或带键槽位。</summary>
    public required HookKey Hook { get; init; }

    /// <summary>钩子类型。</summary>
    public required HookKind Kind { get; init; }

    /// <summary>优先级，越小越早。</summary>
    public required int Priority { get; init; }

    /// <summary>必须排在这些处理器之前。</summary>
    public IReadOnlyList<string> Before { get; init; } = [];

    /// <summary>必须排在这些处理器之后。</summary>
    public IReadOnlyList<string> After { get; init; } = [];

    /// <summary>所属插件的加载顺序，用于稳定排序。</summary>
    public required int PluginOrder { get; init; }

    /// <summary>注册顺序，用于稳定排序。</summary>
    public required int RegistrationOrder { get; init; }

    /// <summary>被哪个插件移除；未移除为 <see langword="null"/>。</summary>
    public string? RemovedBy { get; init; }

    /// <summary>是否已被移除。</summary>
    public bool IsRemoved => RemovedBy is not null;
}

/// <summary>一个处理器的运行统计（<see cref="HookOptions.CollectStatistics"/> 打开时才有数据）。</summary>
/// <param name="HandlerId">处理器 ID。</param>
/// <param name="Calls">调用次数。</param>
/// <param name="Errors">错误次数。</param>
/// <param name="TotalTime">累计耗时。</param>
public sealed record HookHandlerStatistics(string HandlerId, long Calls, long Errors, TimeSpan TotalTime);
