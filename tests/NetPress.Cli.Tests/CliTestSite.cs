using System.Globalization;
using Microsoft.Data.Sqlite;

namespace NetPress.Cli.Tests;

/// <summary>独立命令行测试站点，统一命令运行与临时数据目录的生命周期。</summary>
internal sealed class CliTestSite : IDisposable
{
    /// <summary>本实例独有的临时数据目录。</summary>
    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "netpress-tests", $"cli-{Guid.NewGuid():N}");

    /// <summary>仓库根：themes/ 与 appsettings 的起点（测试进程的工作目录是 artifacts/bin/…）。</summary>
    public static string RepositoryRoot { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(CliTestSite).Assembly.Location)!, "..", "..", "..", ".."));

    /// <summary>在本站点运行命令并收集标准输出、错误输出与退出码。</summary>
    /// <param name="args">命令及参数。</param>
    /// <returns>退出码、标准输出与错误输出。</returns>
    public async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await CliApp.RunAsync(["--data-directory", DataDirectory, .. args], output, error, RepositoryRoot, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString(), error.ToString());
    }

    /// <summary>释放数据库连接池并清理本实例的临时数据目录。</summary>
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(DataDirectory))
            {
                Directory.Delete(DataDirectory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 影子副本里的插件程序集在加载上下文回收前还映射着，留给系统临时目录清理。
        }
    }
}
