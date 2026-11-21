using NetPress.Plugins;

namespace NetPress.Kernel.Plugins;

/// <summary>从应用输出目录发现可选的随附插件。</summary>
internal sealed class BundledPluginSource(string root) : IPluginSource
{
    /// <inheritdoc />
    public string Name => "bundled";

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PluginDescriptor>> DiscoverAsync(ICollection<PluginDiscoveryProblem> problems, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root))
        {
            return [];
        }

        var plugins = new List<PluginDescriptor>();
        foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            try
            {
                var descriptor = await DirectoryPluginSource.DescribeDirectoryAsync(directory, PluginOrigin.Bundled, cancellationToken);
                if (!string.Equals(Path.GetFileName(directory), descriptor.Id, StringComparison.Ordinal))
                {
                    problems.Add(new PluginDiscoveryProblem(directory, $"目录名 {Path.GetFileName(directory)} 与清单里的 id {descriptor.Id} 不一致"));
                    continue;
                }

                plugins.Add(descriptor);
            }
            catch (Exception ex) when (ex is PluginLoadException or PluginManifestException or IOException or UnauthorizedAccessException)
            {
                problems.Add(new PluginDiscoveryProblem(directory, ex.Message));
            }
        }

        return plugins;
    }
}
