using Microsoft.Extensions.Logging;

namespace NetPress.Kernel.IO;

/// <summary>尽力删除临时或陈旧文件与目录的工具，避免各处重复 try/catch。</summary>
public static partial class FileCleanup
{
    /// <summary>尽力删一个文件；遇到占用或无权限只忽略（可选记日志）。</summary>
    /// <param name="path">文件路径。</param>
    /// <param name="logger">可选日志。</param>
    /// <returns>删掉或原本不存在为 <see langword="true"/>。</returns>
    public static bool TryDeleteFile(string path, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (logger is not null)
            {
                CleanupFailed(logger, path, ex.Message);
            }

            return false;
        }
    }

    /// <summary>尽力递归删一个目录；遇到占用或无权限只忽略（可选记日志）。</summary>
    /// <param name="directory">目录路径。</param>
    /// <param name="logger">可选日志。</param>
    /// <returns>删掉或原本不存在为 <see langword="true"/>。</returns>
    public static bool TryDeleteDirectory(string directory, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (logger is not null)
            {
                CleanupFailed(logger, directory, ex.Message);
            }

            return false;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "清理 {Path} 失败：{Message}")]
    private static partial void CleanupFailed(ILogger logger, string path, string message);
}
