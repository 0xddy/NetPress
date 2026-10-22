using Microsoft.Extensions.Logging;

namespace NetPress.Theming;

/// <summary>资源排队的日志。</summary>
internal static partial class ThemingLog
{
    [LoggerMessage(EventId = 490, Level = LogLevel.Warning, Message = "资源 {Handle} 没有登记，排队被忽略")]
    public static partial void UnknownAsset(ILogger logger, string handle);

    [LoggerMessage(EventId = 491, Level = LogLevel.Warning, Message = "资源 {Handle} 的依赖 {Dependency} 没有登记，{Handle} 不输出")]
    public static partial void MissingAssetDependency(ILogger logger, string handle, string dependency);

    [LoggerMessage(EventId = 492, Level = LogLevel.Warning, Message = "资源 {Handle} 的依赖成环（{Chain}），{Handle} 不输出")]
    public static partial void AssetDependencyCycle(ILogger logger, string handle, string chain);
}
