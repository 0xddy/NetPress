using System.Text.RegularExpressions;
using NetPress.Kernel.Plugins;

namespace NetPress.Architecture.Tests;

/// <summary>打包与公开 API 冻结的约定：两张共享程序集表一致、公开 API 项目都有清单、分析器规则已发布。</summary>
public sealed partial class PackagingTests
{
    /// <summary>仓库根（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(PackagingTests).Assembly.Location)!, "..", "..", "..", ".."));

    [Fact]
    public void 共享程序集表与插件构建SDK一致()
    {
        // 加载器回落到宿主的前缀表（SharedAssemblies.Prefixes）与构建 SDK 不复制到输出的前缀表必须是同一份，否则插件会带上共享程序集的私有副本
        var targets = File.ReadAllText(Path.Combine(Root, "build", "NetPress.Plugin.Sdk", "Sdk", "NetPress.Plugin.Common.targets"));
        var declared = PrefixPattern().Matches(targets).Select(static m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(SharedAssemblies.Prefixes.ToHashSet(StringComparer.Ordinal), declared);
        Assert.Contains("EndsWith('.')", targets, StringComparison.Ordinal);
    }

    [Fact]
    public void 公开API项目都有已发布的API清单()
    {
        // NetPressPublicApi=true 的项目受 PublicApiAnalyzers 看管：Shipped 清单非空，新增成员先进 Unshipped
        var projects = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(static p => File.ReadAllText(p).Contains("<NetPressPublicApi>true</NetPressPublicApi>", StringComparison.Ordinal))
            .ToList();
        Assert.Contains(projects, static p => p.EndsWith("NetPress.Sdk.csproj", StringComparison.Ordinal));
        Assert.Contains(projects, static p => p.EndsWith("NetPress.Testing.csproj", StringComparison.Ordinal));
        foreach (var project in projects)
        {
            var directory = Path.GetDirectoryName(project)!;
            var shipped = Path.Combine(directory, "PublicAPI.Shipped.txt");
            Assert.True(File.Exists(shipped), $"{project} 缺少 PublicAPI.Shipped.txt");
            Assert.True(File.Exists(Path.Combine(directory, "PublicAPI.Unshipped.txt")), $"{project} 缺少 PublicAPI.Unshipped.txt");
            Assert.True(File.ReadLines(shipped).Any(static l => l.Length > 0 && !l.StartsWith('#')), $"{project} 的 PublicAPI.Shipped.txt 是空的");
        }
    }

    [Fact]
    public void 分析器规则已随预览版发布()
    {
        var shipped = File.ReadAllText(Path.Combine(Root, "src", "NetPress.Sdk.Generators", "AnalyzerReleases.Shipped.md"));
        foreach (var rule in new[] { "NP0001", "NP0002", "NP0003" })
        {
            Assert.Contains(rule, shipped, StringComparison.Ordinal);
        }
    }

    [GeneratedRegex("<NetPressSharedAssemblyPrefix Include=\"([^\"]+)\" />")]
    private static partial Regex PrefixPattern();
}
