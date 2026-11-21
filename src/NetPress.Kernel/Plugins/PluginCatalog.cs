using Microsoft.Extensions.Logging;

namespace NetPress.Kernel.Plugins;

/// <summary>可用插件目录：内置模块、随附插件、开发目录、已安装的包。构建 Shell 前刷新一次。</summary>
public interface IPluginCatalog
{
    /// <summary>最近一次刷新得到的全部插件。</summary>
    IReadOnlyList<PluginDescriptor> Plugins { get; }

    /// <summary>最近一次刷新遇到的问题。</summary>
    IReadOnlyList<PluginDiscoveryProblem> Problems { get; }

    /// <summary>重新扫描全部来源。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    Task RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>某个 ID 的全部可用版本。依次优先选开发版、安装版、随附版和内置模块。</summary>
    /// <param name="id">插件 ID。</param>
    /// <returns>可用的插件描述，可能为空。</returns>
    IReadOnlyList<PluginDescriptor> Find(string id);
}

/// <summary>按来源顺序汇总的插件目录。</summary>
public sealed class PluginCatalog(IEnumerable<IPluginSource> sources, ILogger<PluginCatalog> logger) : IPluginCatalog, IDisposable
{
    private readonly IReadOnlyList<IPluginSource> _sources = [.. sources];
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private Snapshot _snapshot = new([], [], new Dictionary<string, List<PluginDescriptor>>(StringComparer.Ordinal));

    /// <inheritdoc />
    public IReadOnlyList<PluginDescriptor> Plugins => Volatile.Read(ref _snapshot).Plugins;

    /// <inheritdoc />
    public IReadOnlyList<PluginDiscoveryProblem> Problems => Volatile.Read(ref _snapshot).Problems;

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            var plugins = new List<PluginDescriptor>();
            var problems = new List<PluginDiscoveryProblem>();
            foreach (var source in _sources)
            {
                plugins.AddRange(await source.DiscoverAsync(problems, cancellationToken));
            }

            var byId = new Dictionary<string, List<PluginDescriptor>>(StringComparer.Ordinal);
            foreach (var plugin in plugins)
            {
                if (!byId.TryGetValue(plugin.Id, out var list))
                {
                    list = [];
                    byId[plugin.Id] = list;
                }

                list.Add(plugin);
            }

            foreach (var list in byId.Values)
            {
                // 同来源按版本降序。包安装版与随附版可以在不同版本之间切换。
                list.Sort(static (a, b) =>
                {
                    var origin = Rank(a.Origin).CompareTo(Rank(b.Origin));
                    return origin != 0 ? origin : b.Version.CompareTo(a.Version);
                });
                if (list.Count > 1 && list[0].Origin == PluginOrigin.Development)
                {
                    PluginLog.DevCopyShadowsBuiltIn(logger, list[0].Id, list[0].Directory);
                }
            }

            Volatile.Write(ref _snapshot, new Snapshot(plugins, problems, byId));
            PluginLog.CatalogRefreshed(logger, plugins.Count, problems.Count);
        }
        finally
        {
            _refresh.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<PluginDescriptor> Find(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Volatile.Read(ref _snapshot).ById.TryGetValue(id, out var list) ? list : [];
    }

    /// <inheritdoc />
    public void Dispose() => _refresh.Dispose();

    private static int Rank(PluginOrigin origin) => origin switch
    {
        PluginOrigin.Development => 0,
        PluginOrigin.Installed => 1,
        PluginOrigin.Bundled => 2,
        _ => 3,
    };

    private sealed record Snapshot(IReadOnlyList<PluginDescriptor> Plugins, IReadOnlyList<PluginDiscoveryProblem> Problems, Dictionary<string, List<PluginDescriptor>> ById);
}
