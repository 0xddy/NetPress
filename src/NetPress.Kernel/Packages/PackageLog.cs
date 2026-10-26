using Microsoft.Extensions.Logging;

namespace NetPress.Kernel.Packages;

/// <summary>包管线（解包、换目录）的日志；源不可用与元数据坏了沿用插件日志（同一套 <c>Plugins:*</c> 配置）。</summary>
internal static partial class PackageLog
{
    [LoggerMessage(EventId = 160, Level = LogLevel.Debug, Message = "清理 {Directory} 失败（可能还被占用，下次再清）：{Message}")]
    public static partial void CleanupFailed(ILogger logger, string directory, string message);

    [LoggerMessage(EventId = 161, Level = LogLevel.Debug, Message = "已解包到 {Directory}（{Files} 个文件，替换旧目录：{Replaced}）")]
    public static partial void Extracted(ILogger logger, string directory, int files, bool replaced);

    [LoggerMessage(EventId = 162, Level = LogLevel.Warning, Message = "从 {Url} 下载包失败：{Message}")]
    public static partial void DownloadFailed(ILogger logger, string url, string message);

    [LoggerMessage(EventId = 163, Level = LogLevel.Warning, Message = "拒绝从 {Url} 下载包：{Host} 是本机或内网地址（Plugins:AllowPrivatePackageUrls 没有打开）")]
    public static partial void DownloadRefused(ILogger logger, string url, string host);

    [LoggerMessage(EventId = 164, Level = LogLevel.Debug, Message = "已从 {Url} 下载包（{Length} 字节，跳转 {Redirects} 次）")]
    public static partial void Downloaded(ILogger logger, string url, long length, int redirects);
}
