namespace NetPress;

/// <summary>插件生命周期回调（启用、升级、停用、卸载）的上下文。</summary>
public sealed class PluginLifecycleContext
{
    /// <summary>当前插件。</summary>
    public required PluginContext Plugin { get; init; }

    /// <summary>本次回调可用的服务作用域（属于新 Shell）。</summary>
    public required IServiceProvider Services { get; init; }

    /// <summary>是否首次启用。首次启用时插件通常在这里授予角色能力、写入默认数据。</summary>
    public bool IsFirstActivation { get; init; }

    /// <summary>取消令牌。</summary>
    public CancellationToken CancellationToken { get; init; }
}
