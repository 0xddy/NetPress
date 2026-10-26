using System.Globalization;

namespace NetPress.Cli.Tests;

/// <summary>
/// 开发者参考（42 第 1 周）：<c>netpress docs reference</c> 重新生成到临时目录，与仓库里的 <c>docs/reference/</c> 逐字比对——
/// 代码里的钩子、注册表、XML 注释、Liquid 参考表、核心区块改了而参考没重新生成，这里就挂。
/// </summary>
public sealed class DocsReferenceTests : IDisposable
{
    private readonly string _output = Path.Combine(Path.GetTempPath(), "netpress-tests", $"reference-{Guid.NewGuid():N}");

    /// <summary>仓库根（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static string RepositoryRoot { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(DocsReferenceTests).Assembly.Location)!, "..", "..", "..", ".."));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 生成的参考与仓库里的一字不差()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await CliApp.RunAsync(["docs", "reference", "--output", _output], output, error, RepositoryRoot, Ct);
        Assert.Equal(0, exitCode);
        Assert.Contains("（0 个没有说明）", output.ToString(), StringComparison.Ordinal);

        var committed = Path.Combine(RepositoryRoot, "docs", "reference");
        foreach (var name in new[] { "hooks.json", "hooks.html", "registries.html", "liquid.html", "blocks.html" })
        {
            var expected = Path.Combine(committed, name);
            Assert.True(File.Exists(expected), $"仓库里没有 docs/reference/{name}：在仓库根运行 dotnet run --project src/NetPress.Cli -- docs reference 生成后提交");
            var actual = await File.ReadAllTextAsync(Path.Combine(_output, name), Ct);
            Assert.True(
                string.Equals(await File.ReadAllTextAsync(expected, Ct), actual, StringComparison.Ordinal),
                $"docs/reference/{name} 与代码不一致：在仓库根运行 dotnet run --project src/NetPress.Cli -- docs reference 重新生成后提交");
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_output))
            {
                Directory.Delete(_output, recursive: true);
            }
        }
        catch (IOException)
        {
            // 留给系统临时目录清理
        }
    }
}
