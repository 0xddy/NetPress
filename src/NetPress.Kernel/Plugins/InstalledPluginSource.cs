using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Plugins;

namespace NetPress.Kernel.Plugins;

/// <summary>已安装的插件包：<c>{Plugins:InstallDirectory}/{id}/{version}/plugin.json</c>，由 <see cref="IPluginInstaller"/> 解包落盘。一个插件可以同时装着几个版本，站点描述里精确指定用哪个。</summary>
public sealed class InstalledPluginSource(IOptions<PluginOptions> options, ILogger<InstalledPluginSource> logger) : IPluginSource
{
    /// <inheritdoc />
    public string Name => "installed";

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PluginDescriptor>> DiscoverAsync(ICollection<PluginDiscoveryProblem> problems, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var root = options.Value.InstallDirectory;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return [];
        }

        var descriptors = new List<PluginDescriptor>();
        foreach (var pluginDirectory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            if (Path.GetFileName(pluginDirectory).StartsWith('.'))
            {
                continue;
            }

            foreach (var versionDirectory in Directory.EnumerateDirectories(pluginDirectory).Order(StringComparer.Ordinal))
            {
                // 点开头的是包管线的暂存目录与待删的旧目录（.{版本}.staging-* / .{版本}.old-*）
                if (Path.GetFileName(versionDirectory).StartsWith('.'))
                {
                    continue;
                }

                var manifest = Path.Combine(versionDirectory, "plugin.json");
                if (!File.Exists(manifest))
                {
                    continue;   // 半成品目录（解包中断）：不算问题，安装器会覆盖
                }

                try
                {
                    var descriptor = await DirectoryPluginSource.DescribeDirectoryAsync(versionDirectory, PluginOrigin.Installed, cancellationToken);
                    if (!string.Equals(Path.GetFileName(pluginDirectory), descriptor.Id, StringComparison.Ordinal))
                    {
                        problems.Add(new PluginDiscoveryProblem(versionDirectory, $"目录名 {Path.GetFileName(pluginDirectory)} 与清单里的 id {descriptor.Id} 不一致"));
                        continue;
                    }

                    descriptors.Add(descriptor);
                }
                catch (Exception ex) when (ex is PluginLoadException or PluginManifestException or IOException or UnauthorizedAccessException)
                {
                    PluginLog.InstalledPluginInvalid(logger, versionDirectory, ex.Message);
                    problems.Add(new PluginDiscoveryProblem(versionDirectory, ex.Message));
                }
            }
        }

        return descriptors;
    }
}
