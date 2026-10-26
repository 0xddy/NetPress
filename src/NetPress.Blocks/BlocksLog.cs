using Microsoft.Extensions.Logging;

namespace NetPress.Blocks;

/// <summary>区块子系统的日志（LoggerMessage 源生成）。日志器可能没有（没有 Shell 容器时），所以外层方法收 <see langword="null"/>。</summary>
internal static partial class BlocksLog
{
    /// <summary>属性与渲染器声明的类型对不上。</summary>
    /// <param name="logger">日志器；为 <see langword="null"/> 时什么都不记。</param>
    /// <param name="type">区块类型。</param>
    /// <param name="reason">原因。</param>
    internal static void AttributesUnreadable(ILogger? logger, string type, string reason)
    {
        if (logger is not null)
        {
            AttributesUnreadableCore(logger, type, reason);
        }
    }

    /// <summary>插件里的 <c>block.json</c> 读不进来。</summary>
    /// <param name="logger">日志器；为 <see langword="null"/> 时什么都不记。</param>
    /// <param name="path">清单路径。</param>
    /// <param name="reason">原因。</param>
    internal static void ManifestSkipped(ILogger? logger, string path, string reason)
    {
        if (logger is not null)
        {
            ManifestSkippedCore(logger, path, reason);
        }
    }

    /// <summary>插件里的 <c>block.json</c> 已登记。</summary>
    /// <param name="logger">日志器；为 <see langword="null"/> 时什么都不记。</param>
    /// <param name="name">区块名。</param>
    /// <param name="pluginId">插件 ID。</param>
    internal static void ManifestRegistered(ILogger? logger, string name, string pluginId)
    {
        if (logger is not null)
        {
            ManifestRegisteredCore(logger, name, pluginId);
        }
    }

    /// <summary>区块的前台资源已登记成一个资源句柄。</summary>
    /// <param name="logger">日志器；为 <see langword="null"/> 时什么都不记。</param>
    /// <param name="name">区块名。</param>
    /// <param name="handle">资源句柄。</param>
    /// <param name="url">资源地址。</param>
    internal static void AssetRegistered(ILogger? logger, string name, string handle, string url)
    {
        if (logger is not null)
        {
            AssetRegisteredCore(logger, name, handle, url);
        }
    }

    /// <summary>区块的前台资源登记不了。</summary>
    /// <param name="logger">日志器；为 <see langword="null"/> 时什么都不记。</param>
    /// <param name="name">区块名。</param>
    /// <param name="source">定义里写的路径。</param>
    /// <param name="reason">原因。</param>
    internal static void AssetSkipped(ILogger? logger, string name, string source, string reason)
    {
        if (logger is not null)
        {
            AssetSkippedCore(logger, name, source, reason);
        }
    }

    /// <summary>插件里的样板文件读不进来。</summary>
    /// <param name="logger">日志器；为 <see langword="null"/> 时什么都不记。</param>
    /// <param name="path">文件路径。</param>
    /// <param name="reason">原因。</param>
    internal static void PatternSkipped(ILogger? logger, string path, string reason)
    {
        if (logger is not null)
        {
            PatternSkippedCore(logger, path, reason);
        }
    }

    /// <summary>同步样板引用了自己（直接或间接），这一层不再展开。</summary>
    /// <param name="logger">日志器；为 <see langword="null"/> 时什么都不记。</param>
    /// <param name="id">样板内容 ID。</param>
    internal static void PatternRecursion(ILogger? logger, long id)
    {
        if (logger is not null)
        {
            PatternRecursionCore(logger, id);
        }
    }

    /// <summary>绑定的数据源取值出错，属性保留原值。</summary>
    /// <param name="logger">日志器；为 <see langword="null"/> 时什么都不记。</param>
    /// <param name="type">区块类型。</param>
    /// <param name="attribute">属性。</param>
    /// <param name="source">数据源。</param>
    /// <param name="reason">原因。</param>
    internal static void BindingFailed(ILogger? logger, string type, string attribute, string source, string reason)
    {
        if (logger is not null)
        {
            BindingFailedCore(logger, type, attribute, source, reason);
        }
    }

    [LoggerMessage(EventId = 707, Level = LogLevel.Warning, Message = "区块 {Type} 的属性 {Attribute} 绑定的数据源 {Source} 取值出错，保留原值：{Reason}")]
    private static partial void BindingFailedCore(ILogger logger, string type, string attribute, string source, string reason);

    [LoggerMessage(EventId = 705, Level = LogLevel.Warning, Message = "样板文件 {Path} 读不进来，已跳过：{Reason}")]
    private static partial void PatternSkippedCore(ILogger logger, string path, string reason);

    [LoggerMessage(EventId = 706, Level = LogLevel.Warning, Message = "同步样板 {Id} 引用了自己，这一层不再展开")]
    private static partial void PatternRecursionCore(ILogger logger, long id);

    [LoggerMessage(EventId = 700, Level = LogLevel.Debug, Message = "区块 {Type} 的属性读不出来，前台不输出：{Reason}")]
    private static partial void AttributesUnreadableCore(ILogger logger, string type, string reason);

    [LoggerMessage(EventId = 701, Level = LogLevel.Warning, Message = "区块清单 {Path} 读不进来，已跳过：{Reason}")]
    private static partial void ManifestSkippedCore(ILogger logger, string path, string reason);

    [LoggerMessage(EventId = 702, Level = LogLevel.Debug, Message = "区块 {Name} 由插件 {PluginId} 的 block.json 登记")]
    private static partial void ManifestRegisteredCore(ILogger logger, string name, string pluginId);

    [LoggerMessage(EventId = 703, Level = LogLevel.Debug, Message = "区块 {Name} 的前台资源登记为 {Handle}（{Url}）")]
    private static partial void AssetRegisteredCore(ILogger logger, string name, string handle, string url);

    [LoggerMessage(EventId = 704, Level = LogLevel.Warning, Message = "区块 {Name} 的前台资源「{Source}」没有登记，前台不会加载它：{Reason}")]
    private static partial void AssetSkippedCore(ILogger logger, string name, string source, string reason);
}
