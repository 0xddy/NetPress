using Microsoft.Extensions.Logging;

namespace NetPress.Kernel.Hooks;

/// <summary>钩子表日志。LoggerMessage 源生成，不在热点路径装箱参数。</summary>
internal static partial class HookLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "钩子 {Hook} 的处理器 {HandlerId}（插件 {PluginId}）抛出异常，已隔离")]
    public static partial void HandlerFailed(ILogger logger, string hook, string handlerId, string pluginId, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "{Message}")]
    public static partial void BuildWarning(ILogger logger, string message);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "插件 {PluginId} 在时间窗内出错 {Count} 次，达到阈值，已标记为故障")]
    public static partial void PluginFaulted(ILogger logger, string pluginId, int count);
}
