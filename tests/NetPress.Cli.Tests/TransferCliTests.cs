using System.Globalization;

namespace NetPress.Cli.Tests;

/// <summary>核心功能补齐第 6 周：<c>netpress export</c> 与 <c>netpress import wxr</c>——一个数据目录导出到文件，另一个数据目录导进去，再导一次全部跳过。</summary>
public sealed class TransferCliTests : IDisposable
{
    private readonly string _source = Path.Combine(Path.GetTempPath(), "netpress-tests", $"cli-export-{Guid.NewGuid():N}");
    private readonly string _target = Path.Combine(Path.GetTempPath(), "netpress-tests", $"cli-import-{Guid.NewGuid():N}");

    /// <summary>仓库根：themes/ 与 appsettings 的起点（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static string RepositoryRoot { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(TransferCliTests).Assembly.Location)!, "..", "..", "..", ".."));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 导出到文件再导进另一个站点()
    {
        Assert.Equal(0, (await RunAsync(_source, "install", "--name", "源站", "--url", "https://source.test/", "--admin-user", "admin", "--admin-email", "admin@source.test", "--admin-password", "admin-pass-1")).ExitCode);
        Assert.Equal(0, (await RunAsync(_source, "term", "create", "--taxonomy", "category", "--name", "技术", "--slug", "tech")).ExitCode);
        Assert.Equal(0, (await RunAsync(_source, "content", "create", "--title", "Hello World", "--status", "published", "--body", "第一段\n第二段", "--term", "category=tech")).ExitCode);
        Assert.Equal(0, (await RunAsync(_source, "content", "create", "--type", "page", "--title", "关于", "--slug", "about", "--status", "published")).ExitCode);

        var file = Path.Combine(_source, "site.xml");
        var export = await RunAsync(_source, "export", "--output", file);
        Assert.Equal(0, export.ExitCode);
        Assert.Contains("已导出 2 条内容到", export.Output, StringComparison.Ordinal);
        var xml = await File.ReadAllTextAsync(file, Ct);
        Assert.Contains("<wp:post_name><![CDATA[hello-world]]></wp:post_name>", xml, StringComparison.Ordinal);
        Assert.Contains("<category domain=\"category\" nicename=\"tech\"><![CDATA[技术]]></category>", xml, StringComparison.Ordinal);

        // 只导文章、写到标准输出
        var posts = await RunAsync(_source, "export", "--content", "post");
        Assert.Equal(0, posts.ExitCode);
        Assert.Contains("<title>Hello World</title>", posts.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("<title>关于</title>", posts.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync(_source, "export", "--start", "2026")).ExitCode);

        Assert.Equal(0, (await RunAsync(_target, "install", "--name", "目标站", "--url", "https://target.test/", "--admin-user", "boss", "--admin-email", "boss@target.test", "--admin-password", "admin-pass-1")).ExitCode);
        var import = await RunAsync(_target, "import", "wxr", file, "--author", "admin=boss");
        Assert.Equal(0, import.ExitCode);
        Assert.Contains("已导入 2 条内容、0 个媒体、0 条评论、1 个术语，新建 0 个用户，跳过 0 条", import.Output, StringComparison.Ordinal);

        var again = await RunAsync(_target, "import", "wxr", file);
        Assert.Equal(0, again.ExitCode);
        Assert.Contains("跳过 2 条", again.Output, StringComparison.Ordinal);

        Assert.Equal(1, (await RunAsync(_target, "import", "wxr", Path.Combine(_target, "missing.xml"))).ExitCode);
        Assert.Equal(1, (await RunAsync(_target, "import", "wxr", file, "--author", "admin=nobody")).ExitCode);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var directory in new[] { _source, _target })
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (IOException)
            {
                // 留给系统临时目录清理
            }
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(string dataDirectory, params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await CliApp.RunAsync(["--data-directory", dataDirectory, .. args], output, error, RepositoryRoot, Ct);
        return (exitCode, output.ToString(), error.ToString());
    }
}
