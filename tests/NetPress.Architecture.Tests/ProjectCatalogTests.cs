using System.Xml.Linq;

namespace NetPress.Architecture.Tests;

/// <summary>确保仓库中的内置模块与示例插件都纳入架构检查。</summary>
public sealed class ProjectCatalogTests
{
    [Fact]
    public void 内置模块与示例插件均纳入架构测试()
    {
        var solution = FindSolution();
        var root = Path.GetDirectoryName(solution)!;
        var solutionProjects = XDocument.Load(solution).Descendants("Project")
            .Select(static project => ((string?)project.Attribute("Path") ?? string.Empty).Replace('\\', '/'))
            .Where(static path => path.StartsWith("modules/", StringComparison.Ordinal) || path.StartsWith("samples/", StringComparison.Ordinal) || path.StartsWith("plugins/", StringComparison.Ordinal))
            .Where(IsPluginProject)
            .ToArray();

        var missingFromSolution = new[] { "modules", "samples", "plugins" }
            .SelectMany(directory => Directory.EnumerateFiles(Path.Combine(root, directory), "*.csproj", SearchOption.AllDirectories))
            .Where(IsPluginProject)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Except(solutionProjects, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(missingFromSolution.Length == 0, $"NetPress.slnx 缺少插件项目：{string.Join(", ", missingFromSolution)}");

        var pluginNames = solutionProjects.Select(Path.GetFileNameWithoutExtension).ToArray();
        var missing = pluginNames.Except(Catalog.Modules, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var extra = Catalog.Modules.Except(pluginNames, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.True(missing.Length == 0 && extra.Length == 0,
            $"Catalog.Modules 缺少：[{string.Join(", ", missing)}]；无对应解决方案项目：[{string.Join(", ", extra)}]");
    }

    private static bool IsPluginProject(string path) =>
        path.EndsWith(".csproj", StringComparison.Ordinal) && !path.EndsWith(".Contracts.csproj", StringComparison.Ordinal)
        && !Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal);

    private static string FindSolution()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "NetPress.slnx");
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException($"从 {AppContext.BaseDirectory} 向上找不到 NetPress.slnx");
    }
}
