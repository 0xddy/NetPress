using NetPress.Shells;

namespace NetPress.Hooks;

/// <summary>
/// 钩子处理器的执行上下文：当前作用域（请求或后台任务）的服务、取消令牌、当前 Shell 的描述。
/// 处理器不需要也不应该捕获全局状态——这是插件程序集能被回收的前提之一。
/// </summary>
public sealed class HookContext
{
    /// <summary>当前作用域的服务提供者。</summary>
    public required IServiceProvider Services { get; init; }

    /// <summary>当前 Shell 的站点描述。</summary>
    public required ShellDescriptor Shell { get; init; }

    /// <summary>取消令牌。</summary>
    public CancellationToken CancellationToken { get; init; }
}
