using NetPress.Hooks;

namespace NetPress.Shells;

/// <summary>Shell 生命周期事件的参数。</summary>
/// <param name="Descriptor">相关 Shell 的站点描述。</param>
public sealed record ShellLifecycleArgs(ShellDescriptor Descriptor);

/// <summary>
/// Shell 生命周期钩子。NetPress 没有 WordPress 的 <c>init</c>：所有注册都在 <see cref="Plugin.Configure"/> 里做，
/// 时机由内核保证；这些钩子只用于预热、缓存、通知等副作用。
/// </summary>
public static class ShellHooks
{
    /// <summary>全部插件 <see cref="Plugin.Configure"/> 完毕。近似 WordPress 的 <c>plugins_loaded</c>。</summary>
    public static readonly ActionHook<ShellLifecycleArgs> PluginsConfigured = new("shell.plugins-configured");

    /// <summary>主题配置完毕。近似 <c>after_setup_theme</c>。</summary>
    public static readonly ActionHook<ShellLifecycleArgs> ThemeConfigured = new("shell.theme-configured");

    /// <summary>注册表冻结、派生结构生成之后；插件在这里做自己的预热。近似 <c>wp_loaded</c>。</summary>
    public static readonly ActionHook<ShellLifecycleArgs> Ready = new("shell.ready");

    /// <summary>成为当前 Shell，开始服务请求。</summary>
    public static readonly ActionHook<ShellLifecycleArgs> Activated = new("shell.activated");

    /// <summary>被新 Shell 替换，即将下线；进行中的请求排空后释放。</summary>
    public static readonly ActionHook<ShellLifecycleArgs> Retiring = new("shell.retiring");
}
