using NuGet.Versioning;

namespace NetPress;

/// <summary>插件生命周期回调（启用、升级、停用、卸载）的上下文。</summary>
public sealed class PluginLifecycleContext
{
    /// <summary>当前插件。</summary>
    public required PluginContext Plugin { get; init; }

    /// <summary>本次回调可用的服务作用域（属于新 Shell）。</summary>
    public required IServiceProvider Services { get; init; }

    /// <summary>是否首次启用（这个站点从没启用过它）。首次启用时插件通常在这里授予角色能力、写入默认数据；再次启用（停用后又启用）为 <see langword="false"/>。</summary>
    public bool IsFirstActivation { get; init; }

    /// <summary>升级回调里：之前启用的版本；其他回调为 <see langword="null"/>。</summary>
    public SemanticVersion? PreviousVersion { get; init; }

    /// <summary>卸载回调里：管理员是否选择删除数据（核心会删掉文档存储、设置与激活状态；插件自己的表由插件在回调里删）。</summary>
    public bool DeleteData { get; init; }

    /// <summary>取消令牌。</summary>
    public CancellationToken CancellationToken { get; init; }
}
