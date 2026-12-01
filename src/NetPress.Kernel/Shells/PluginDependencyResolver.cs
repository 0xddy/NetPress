using NetPress.Kernel.Plugins;
using NetPress.Plugins;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Shells;

/// <summary>解析后的一个插件：目录里的描述加上它依赖的（已解析的）插件。</summary>
/// <param name="Descriptor">插件描述。</param>
/// <param name="Dependencies">必需依赖与存在的可选依赖，按 ID 排序。</param>
public sealed record ResolvedPlugin(PluginDescriptor Descriptor, IReadOnlyList<ResolvedPlugin> Dependencies);

/// <summary>
/// 把站点描述里的插件引用解析成目录里的插件并排序：校验宿主版本要求、必需依赖、可选依赖、冲突，
/// 然后拓扑排序——内置模块在前，同层按 ID 排序，结果完全确定。
/// </summary>
public static class PluginDependencyResolver
{
    /// <summary>解析并排序。</summary>
    /// <param name="descriptor">站点描述。</param>
    /// <param name="catalog">已刷新的插件目录。</param>
    /// <param name="hostVersion">宿主版本。</param>
    /// <param name="warnings">告警写到这里。</param>
    /// <param name="preferredOrigins">可选：为指定插件显式指定优先来源（如恢复随附版本时在同版本号下强制命中 <see cref="PluginOrigin.Bundled"/>）。</param>
    /// <returns>按加载顺序排列的插件。</returns>
    /// <exception cref="ShellBuildException">插件不存在、版本不满足、依赖缺失、冲突或成环。</exception>
    public static IReadOnlyList<ResolvedPlugin> Resolve(ShellDescriptor descriptor, IPluginCatalog catalog, SemanticVersion hostVersion, ICollection<string> warnings, IReadOnlyDictionary<string, PluginOrigin>? preferredOrigins = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(hostVersion);
        ArgumentNullException.ThrowIfNull(warnings);

        var selected = new Dictionary<string, PluginDescriptor>(StringComparer.Ordinal);
        foreach (var reference in descriptor.Plugins)
        {
            if (selected.ContainsKey(reference.Id))
            {
                throw Fail(reference.Id, $"站点描述里插件 {reference.Id} 出现了两次");
            }

            PluginOrigin? preferred = preferredOrigins is not null && preferredOrigins.TryGetValue(reference.Id, out var origin) ? origin : null;
            selected[reference.Id] = Select(reference, catalog, warnings, preferred);
        }

        foreach (var plugin in selected.Values)
        {
            var manifest = plugin.Manifest;
            if (manifest.Requires.TryGetValue("netpress", out var requirement)
                && !VersionConstraint.Satisfies(VersionConstraint.Parse(requirement), hostVersion))
            {
                throw Fail(plugin.Id, $"插件 {plugin.Key} 要求 NetPress {requirement}，宿主是 {hostVersion}");
            }

            foreach (var (dependencyId, constraint) in manifest.Dependencies)
            {
                if (!selected.TryGetValue(dependencyId, out var dependency))
                {
                    throw Fail(plugin.Id, $"插件 {plugin.Key} 依赖 {dependencyId} {constraint}，但它没有启用");
                }

                if (!VersionConstraint.Satisfies(VersionConstraint.Parse(constraint), dependency.Version))
                {
                    throw Fail(plugin.Id, $"插件 {plugin.Key} 依赖 {dependencyId} {constraint}，已启用的是 {dependency.Version}");
                }
            }

            foreach (var (conflictId, constraint) in manifest.Conflicts)
            {
                if (selected.TryGetValue(conflictId, out var other) && VersionConstraint.Satisfies(VersionConstraint.Parse(constraint), other.Version))
                {
                    throw Fail(plugin.Id, $"插件 {plugin.Key} 与 {other.Key} 冲突（声明：{conflictId} {constraint}），不能同时启用");
                }
            }
        }

        // 拓扑排序：边 = 依赖 → 依赖方；出队键 = (是否内置, ID)
        var ids = selected.Keys.Order(StringComparer.Ordinal).ToArray();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Length; i++)
        {
            index[ids[i]] = i;
        }

        var edges = new List<int>[ids.Length];
        var indegree = new int[ids.Length];
        var dependencies = new List<string>[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            edges[i] = [];
            dependencies[i] = [];
        }

        for (var i = 0; i < ids.Length; i++)
        {
            var manifest = selected[ids[i]].Manifest;
            foreach (var dependencyId in manifest.Dependencies.Keys)
            {
                AddEdge(dependencyId, i);
            }

            foreach (var (dependencyId, constraint) in manifest.OptionalDependencies)
            {
                if (!selected.TryGetValue(dependencyId, out var optional))
                {
                    continue;
                }

                if (VersionConstraint.Satisfies(VersionConstraint.Parse(constraint), optional.Version))
                {
                    AddEdge(dependencyId, i);
                }
                else
                {
                    warnings.Add($"插件 {ids[i]} 的可选依赖 {dependencyId} 要求 {constraint}，已启用的是 {optional.Version}，按不存在处理");
                }
            }
        }

        var queue = new PriorityQueue<int, (int Layer, string Id)>();
        for (var i = 0; i < ids.Length; i++)
        {
            if (indegree[i] == 0)
            {
                queue.Enqueue(i, Key(i));
            }
        }

        var resolved = new Dictionary<string, ResolvedPlugin>(StringComparer.Ordinal);
        var order = new List<ResolvedPlugin>(ids.Length);
        while (queue.TryDequeue(out var i, out _))
        {
            var plugin = new ResolvedPlugin(selected[ids[i]], [.. dependencies[i].Order(StringComparer.Ordinal).Select(d => resolved[d])]);
            resolved[ids[i]] = plugin;
            order.Add(plugin);
            foreach (var j in edges[i])
            {
                if (--indegree[j] == 0)
                {
                    queue.Enqueue(j, Key(j));
                }
            }
        }

        if (order.Count < ids.Length)
        {
            var cycle = ids.Where((_, i) => indegree[i] > 0).ToArray();
            throw Fail(cycle[0], $"插件依赖成环，涉及：{string.Join("、", cycle)}");
        }

        return order;

        void AddEdge(string from, int to)
        {
            var i = index[from];
            edges[i].Add(to);
            indegree[to]++;
            dependencies[to].Add(from);
        }

        (int Layer, string Id) Key(int i) => (selected[ids[i]].IsBuiltIn ? 0 : 1, ids[i]);
    }

    private static PluginDescriptor Select(PluginRef reference, IPluginCatalog catalog, ICollection<string> warnings, PluginOrigin? preferredOrigin = null)
    {
        var candidates = catalog.Find(reference.Id);
        if (candidates.Count == 0)
        {
            var problems = catalog.Problems.Where(p => p.Message.Contains(reference.Id, StringComparison.Ordinal)).Select(static p => $"{p.Path}：{p.Message}").ToArray();
            var hint = problems.Length == 0 ? "" : $"。发现时的问题：{string.Join("；", problems)}";
            throw Fail(reference.Id, $"站点描述启用了插件 {reference}，但它没有安装{hint}");
        }

        if (preferredOrigin is { } wanted)
        {
            var preferredExact = candidates.FirstOrDefault(c => c.Origin == wanted && c.Version == reference.Version);
            if (preferredExact is not null)
            {
                return preferredExact;
            }

            var preferredAny = candidates.FirstOrDefault(c => c.Origin == wanted);
            if (preferredAny is not null)
            {
                warnings.Add($"站点描述里的插件 {reference} 按指定来源加载了 {preferredAny.Version}（{preferredAny.Origin}）");
                return preferredAny;
            }

            throw Fail(reference.Id, $"站点描述要求按来源 {wanted} 加载插件 {reference}，但目录里没有该来源的版本");
        }

        var exact = candidates.FirstOrDefault(c => c.Version == reference.Version);
        if (exact is not null)
        {
            return exact;
        }

        var distinctVersions = candidates.Select(static c => c.Version).Distinct().Count();
        if (distinctVersions == 1 && candidates[0].Origin != PluginOrigin.Installed)
        {
            // 内置模块、随部署插件与开发目录只有一个版本：描述里的版本号过时也照常加载（内核升级后描述还记着旧版本号）
            var only = candidates[0];
            warnings.Add($"站点描述里的插件 {reference} 实际加载的是 {only.Version}（{only.Origin}）");
            return only;
        }

        throw Fail(reference.Id, $"站点描述启用了插件 {reference}，可用的版本是：{string.Join("、", candidates.Select(static c => c.Version.ToString()))}");
    }

    private static ShellBuildException Fail(string pluginId, string message) => new(ShellBuildStep.Resolve, pluginId, message);
}
