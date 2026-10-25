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

    [LoggerMessage(EventId = 302, Level = LogLevel.Warning, Message = "插件 {PluginId} 要修改的分类法 {Taxonomy} 不存在，已忽略")]
    public static partial void ModifyTaxonomyMissing(ILogger logger, string pluginId, string taxonomy);

    [LoggerMessage(EventId = 320, Level = LogLevel.Debug, Message = "术语 {Id}（{Taxonomy}/{Slug}）已保存")]
    public static partial void TermSaved(ILogger logger, long id, string taxonomy, string slug);

    [LoggerMessage(EventId = 321, Level = LogLevel.Debug, Message = "{Taxonomy} 的术语校验不通过（{Count} 个问题），保存被拒绝")]
    public static partial void TermRejected(ILogger logger, string taxonomy, int count);

    [LoggerMessage(EventId = 322, Level = LogLevel.Information, Message = "分类法 {Taxonomy} 没有默认术语，已建 {Id}（{Slug}）")]
    public static partial void DefaultTermCreated(ILogger logger, long id, string taxonomy, string slug);

    [LoggerMessage(EventId = 323, Level = LogLevel.Debug, Message = "启动时没能确认分类法 {Taxonomy} 的默认术语（站点可能还没安装）")]
    public static partial void DefaultTermUnavailable(ILogger logger, string taxonomy, Exception exception);

    [LoggerMessage(EventId = 330, Level = LogLevel.Debug, Message = "内容 {Id} 的 slug 由 {OldSlug} 改为 {NewSlug}，旧地址将跳转")]
    public static partial void SlugChanged(ILogger logger, long id, string oldSlug, string newSlug);

    [LoggerMessage(EventId = 340, Level = LogLevel.Debug, Message = "评论 {Id}（内容 {ContentId}）已保存，状态 {Status}")]
    public static partial void CommentSaved(ILogger logger, long id, long contentId, string status);
}
