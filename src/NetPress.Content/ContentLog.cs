using Microsoft.Extensions.Logging;

namespace NetPress.Contents;

/// <summary>内容子系统的日志。</summary>
internal static partial class ContentLog
{
    [LoggerMessage(EventId = 300, Level = LogLevel.Warning, Message = "插件 {PluginId} 要修改的内容类型 {Type} 不存在，已忽略")]
    public static partial void ModifyTargetMissing(ILogger logger, string pluginId, string type);

    [LoggerMessage(EventId = 301, Level = LogLevel.Warning, Message = "插件 {PluginId} 要覆盖的内容类型 {Type} 不存在，按新注册处理")]
    public static partial void ReplaceTargetMissing(ILogger logger, string pluginId, string type);

    [LoggerMessage(EventId = 310, Level = LogLevel.Debug, Message = "内容 {Id}（{Type}/{Slug}）已保存，状态 {Status}")]
    public static partial void Saved(ILogger logger, long id, string type, string slug, string status);

    [LoggerMessage(EventId = 311, Level = LogLevel.Debug, Message = "{Type} 的字段校验不通过（{Count} 个问题），保存被拒绝")]
    public static partial void FieldsRejected(ILogger logger, string type, int count);
}
