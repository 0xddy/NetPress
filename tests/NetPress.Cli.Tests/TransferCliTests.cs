namespace NetPress.Cli.Tests;

/// <summary>核心功能补齐第 6 周：<c>netpress export</c> 与 <c>netpress import wxr</c>——一个数据目录导出到文件，另一个数据目录导进去，再导一次全部跳过。</summary>
public sealed class TransferCliTests : IDisposable
{
    private readonly CliTestSite _source = new();
    private readonly CliTestSite _target = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 导出到文件再导进另一个站点()
    {
        Assert.Equal(0, (await _source.RunAsync("install", "--name", "源站", "--url", "https://source.test/", "--admin-user", "admin", "--admin-email", "admin@source.test", "--admin-password", "admin-pass-1")).ExitCode);
        Assert.Equal(0, (await _source.RunAsync("term", "create", "--taxonomy", "category", "--name", "技术", "--slug", "tech")).ExitCode);
        Assert.Equal(0, (await _source.RunAsync("content", "create", "--title", "Hello World", "--status", "published", "--body", "第一段\n第二段", "--term", "category=tech")).ExitCode);
        Assert.Equal(0, (await _source.RunAsync("content", "create", "--type", "page", "--title", "关于", "--slug", "about", "--status", "published")).ExitCode);

        var file = Path.Combine(_source.DataDirectory, "site.xml");
        var export = await _source.RunAsync("export", "--output", file);
        Assert.Equal(0, export.ExitCode);
        Assert.Contains("已导出 2 条内容到", export.Output, StringComparison.Ordinal);
        var xml = await File.ReadAllTextAsync(file, Ct);
        Assert.Contains("<wp:post_name><![CDATA[hello-world]]></wp:post_name>", xml, StringComparison.Ordinal);
        Assert.Contains("<category domain=\"category\" nicename=\"tech\"><![CDATA[技术]]></category>", xml, StringComparison.Ordinal);

        var backup = await File.ReadAllBytesAsync(file, Ct);
        Assert.Equal(1, (await _source.RunAsync("export", "--content", "unknown-type", "--output", file)).ExitCode);
        Assert.Equal(backup, await File.ReadAllBytesAsync(file, Ct));
        var missing = Path.Combine(_source.DataDirectory, "missing.xml");
        Assert.Equal(1, (await _source.RunAsync("export", "--content", "unknown-type", "--output", missing)).ExitCode);
        Assert.False(File.Exists(missing));
        Assert.Empty(Directory.GetFiles(_source.DataDirectory, ".netpress-export-*.tmp"));

        // 只导文章、写到标准输出
        var posts = await _source.RunAsync("export", "--content", "post");
        Assert.Equal(0, posts.ExitCode);
        Assert.Contains("<title>Hello World</title>", posts.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("<title>关于</title>", posts.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await _source.RunAsync("export", "--start", "2026")).ExitCode);

        Assert.Equal(0, (await _target.RunAsync("install", "--name", "目标站", "--url", "https://target.test/", "--admin-user", "boss", "--admin-email", "boss@target.test", "--admin-password", "admin-pass-1")).ExitCode);
        var import = await _target.RunAsync("import", "wxr", file, "--author", "admin=boss");
        Assert.Equal(0, import.ExitCode);
        Assert.Contains("已导入 2 条内容、0 个媒体、0 条评论、1 个术语，新建 0 个用户，跳过 0 条", import.Output, StringComparison.Ordinal);

        var again = await _target.RunAsync("import", "wxr", file);
        Assert.Equal(0, again.ExitCode);
        Assert.Contains("跳过 2 条", again.Output, StringComparison.Ordinal);

        Assert.Equal(0, (await _source.RunAsync("export", "--content", "post", "--output", file)).ExitCode);
        Assert.DoesNotContain("<title>关于</title>", await File.ReadAllTextAsync(file, Ct), StringComparison.Ordinal);

        Assert.Equal(1, (await _target.RunAsync("import", "wxr", Path.Combine(_target.DataDirectory, "missing.xml"))).ExitCode);
        Assert.Equal(1, (await _target.RunAsync("import", "wxr", file, "--author", "admin=nobody")).ExitCode);
    }

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
    }
}
