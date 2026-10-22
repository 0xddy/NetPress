using NetPress.Shells;

namespace NetPress.Kernel.Plugins;

/// <summary>停用前的依赖提示：哪些已启用的插件（必需地）依赖某个插件。停用被依赖者而不停用它们，下次构建会在 Resolve 步失败。</summary>
public static class PluginDependents
{
    /// <summary>找出站点描述里依赖 <paramref name="pluginId"/> 的已启用插件（清单 <c>dependencies</c>；<c>optionalDependencies</c> 不算），含间接依赖，按依赖深度排序（直接依赖者在前）。</summary>
    /// <param name="catalog">插件目录。</param>
    /// <param name="descriptor">站点描述。</param>
    /// <param name="pluginId">被依赖的插件。</param>
    /// <returns>依赖者的 ID；没有则为空。</returns>
    public static IReadOnlyList<string> Of(IPluginCatalog catalog, ShellDescriptor descriptor, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);

        var dependencies = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        foreach (var plugin in descriptor.Plugins)
        {
            var found = catalog.Find(plugin.Id);
            var enabled = found.FirstOrDefault(d => d.Version == plugin.Version) ?? (found.Count > 0 ? found[0] : null);
            dependencies[plugin.Id] = enabled?.Manifest.Dependencies.Keys.ToArray() ?? [];
        }

        var result = new List<string>();
        var frontier = new Queue<string>();
        frontier.Enqueue(pluginId);
        var seen = new HashSet<string>(StringComparer.Ordinal) { pluginId };
        while (frontier.TryDequeue(out var target))
        {
            foreach (var (id, deps) in dependencies)
            {
                if (deps.Contains(target, StringComparer.Ordinal) && seen.Add(id))
                {
                    result.Add(id);
                    frontier.Enqueue(id);
                }
            }
        }

        return result;
    }
}
