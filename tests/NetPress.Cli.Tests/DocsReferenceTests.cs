using System.Globalization;
using System.Text.Json;

namespace NetPress.Cli.Tests;

/// <summary>
/// 开发者参考：<c>netpress docs reference</c> 能从代码与 XML 注释无缺漏生成 <c>hooks.json</c> 与四张参考页。
/// </summary>
public sealed class DocsReferenceTests : IDisposable
{
    private readonly string _output = Path.Combine(Path.GetTempPath(), "netpress-tests", $"reference-{Guid.NewGuid():N}");

    /// <summary>仓库根（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static string RepositoryRoot { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(DocsReferenceTests).Assembly.Location)!, "..", "..", "..", ".."));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 开发者参考可完整生成且无缺失说明()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await CliApp.RunAsync(["docs", "reference", "--output", _output], output, error, RepositoryRoot, Ct);
        Assert.Equal(0, exitCode);
        Assert.Contains("（0 个没有说明）", output.ToString(), StringComparison.Ordinal);

        foreach (var name in new[] { "hooks.json", "hooks.html", "registries.html", "liquid.html", "blocks.html" })
        {
            var generated = Path.Combine(_output, name);
            Assert.True(File.Exists(generated), $"未能生成开发者参考文件：{name}");
            var text = await File.ReadAllTextAsync(generated, Ct);
            Assert.False(string.IsNullOrWhiteSpace(text), $"生成的开发者参考文件为空：{name}");
            if (name.EndsWith(".json", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(text);
                Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
            }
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
