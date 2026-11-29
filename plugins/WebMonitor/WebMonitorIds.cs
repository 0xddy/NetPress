namespace NetPress.Plugins.WebMonitor;

/// <summary>Web Monitor 插件标识、能力、路由与静态资源句柄常量。</summary>
internal static class WebMonitorIds
{
    /// <summary>插件 ID。</summary>
    public const string Plugin = "netpress.web-monitor";

    /// <summary>启用与配置 Web Monitor 所需的能力。</summary>
    public const string Use = "web-monitor:use";

    /// <summary>后台设置与沙盒页路径。</summary>
    public const string AdminPath = "/admin/web-monitor";

    /// <summary>插件配置存储键。</summary>
    public const string SettingsKey = "netpress.web-monitor.settings";

    /// <summary>插件配置并发更新锁名。</summary>
    public const string SettingsLock = "netpress.web-monitor:settings";

    /// <summary>前台样式资源句柄。</summary>
    public const string StyleHandle = "np-web-monitor-style";

    /// <summary>前台监控模块资源句柄。</summary>
    public const string ModuleHandle = "np-web-monitor-runtime";

    /// <summary>配置项：是否允许在非 Development 环境下运行 Web Monitor。</summary>
    public const string AllowInProductionConfigKey = "WebMonitor:AllowInProduction";
}
