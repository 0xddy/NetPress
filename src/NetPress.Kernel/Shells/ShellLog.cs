using Microsoft.Extensions.Logging;

namespace NetPress.Kernel.Shells;

/// <summary>Shell 构建、切换、回收的日志。</summary>
internal static partial class ShellLog
{
    [LoggerMessage(EventId = 200, Level = LogLevel.Information, Message = "Shell {Version} 构建完成：{Plugins} 个插件，{Elapsed:F1} ms")]
    public static partial void Built(ILogger logger, long version, int plugins, double elapsed);

    [LoggerMessage(EventId = 201, Level = LogLevel.Warning, Message = "Shell {Version} 构建告警：{Message}")]
    public static partial void BuildWarning(ILogger logger, long version, string message);

    [LoggerMessage(EventId = 202, Level = LogLevel.Error, Message = "Shell {Version} 构建失败（步骤 {Step}，插件 {PluginId}）：{Message}；旧 Shell 继续服务")]
    public static partial void BuildFailed(ILogger logger, long version, ShellBuildStep step, string pluginId, string message, Exception exception);

    [LoggerMessage(EventId = 203, Level = LogLevel.Information, Message = "已切换到 Shell {Version}：{Plugins} 个插件，构建 {Build:F1} ms，安全模式 {SafeMode}")]
    public static partial void Switched(ILogger logger, long version, int plugins, double build, bool safeMode);

    [LoggerMessage(EventId = 204, Level = LogLevel.Critical, Message = "启动时 Shell 构建失败（步骤 {Step}，插件 {PluginId}）：{Message}；进入安全模式（仅内置模块 + 默认主题）")]
    public static partial void EnteringSafeMode(ILogger logger, ShellBuildStep step, string pluginId, string message);

    [LoggerMessage(EventId = 205, Level = LogLevel.Information, Message = "Shell {Version} 已下线：下线时在途 {Active} 个请求，停服务 {Stop:F1} ms，排空 {Drain:F1} ms，释放 {Dispose:F1} ms")]
    public static partial void Retired(ILogger logger, long version, long active, double stop, double drain, double dispose);

    [LoggerMessage(EventId = 206, Level = LogLevel.Warning, Message = "Shell {Version} 排空超时（{Timeout}），仍有 {Active} 个请求在途，强制释放")]
    public static partial void DrainTimedOut(ILogger logger, long version, long active, TimeSpan timeout);

    [LoggerMessage(EventId = 207, Level = LogLevel.Error, Message = "Shell {Version} 的后台服务 {Service} {Action}失败")]
    public static partial void HostedServiceFailed(ILogger logger, string action, string service, long version, Exception exception);

    [LoggerMessage(EventId = 212, Level = LogLevel.Error, Message = "Shell {Version} 的后台服务 {Service}（插件 {PluginId}）执行失败，服务已停止")]
    public static partial void HostedServiceFaulted(ILogger logger, string service, long version, string pluginId, Exception exception);

    [LoggerMessage(EventId = 208, Level = LogLevel.Warning, Message = "Shell {Version} 的后台服务 {Service} 停止超时")]
    public static partial void HostedServiceStopTimedOut(ILogger logger, string service, long version);

    [LoggerMessage(EventId = 209, Level = LogLevel.Error, Message = "Shell {Version} 的生命周期钩子 {Hook} 抛出异常")]
    public static partial void LifecycleHookFailed(ILogger logger, string hook, long version, Exception exception);

    [LoggerMessage(EventId = 210, Level = LogLevel.Error, Message = "插件 {PluginId} 的 {Callback} 抛出异常")]
    public static partial void LifecycleCallbackFailed(ILogger logger, string callback, string pluginId, Exception exception);

    [LoggerMessage(EventId = 211, Level = LogLevel.Error, Message = "释放 Shell {Version} 的容器时出错")]
    public static partial void DisposeFailed(ILogger logger, long version, Exception exception);

    [LoggerMessage(EventId = 220, Level = LogLevel.Warning, Message = "读不到站点描述（站点尚未安装？）：{Message}")]
    public static partial void DescriptorUnavailable(ILogger logger, string message);

    [LoggerMessage(EventId = 221, Level = LogLevel.Information, Message = "没有站点描述，用默认描述启动")]
    public static partial void UsingDefaultDescriptor(ILogger logger);

    [LoggerMessage(EventId = 222, Level = LogLevel.Information, Message = "站点描述从 {Current} 变为 {Latest}，重建 Shell")]
    public static partial void DescriptorChanged(ILogger logger, long current, long latest);

    [LoggerMessage(EventId = 223, Level = LogLevel.Debug, Message = "轮询站点描述失败：{Message}")]
    public static partial void DescriptorPollFailed(ILogger logger, string message);
}
