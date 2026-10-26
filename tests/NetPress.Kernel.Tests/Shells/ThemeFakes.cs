using System.Collections.ObjectModel;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Themes;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>内存里的主题目录：内核测试没有主题子系统，按清单摆几个主题给 <see cref="ThemeRequirementResolver"/> 与 <see cref="ShellChanges"/> 用。</summary>
internal sealed class FakeThemes : IThemeCatalog
{
    private readonly Dictionary<string, ThemeManifest> _themes = new(StringComparer.Ordinal);

    /// <summary>加一个主题。</summary>
    /// <param name="id">ID。</param>
    /// <param name="parent">父主题。</param>
    /// <param name="netpress">requires.netpress。</param>
    /// <param name="plugins">requires.plugins：插件 ID → 约束。</param>
    /// <returns>自己。</returns>
    public FakeThemes Add(string id, string? parent = null, string? netpress = null, IReadOnlyDictionary<string, string>? plugins = null)
    {
        _themes[id] = new ThemeManifest
        {
            Id = id,
            Name = "主题 " + id,
            Version = "1.0.0",
            Parent = parent,
            Requires = new ThemeRequirements
            {
                NetPress = netpress,
                Plugins = plugins ?? ReadOnlyDictionary<string, string>.Empty,
            },
        };
        return this;
    }

    public IReadOnlyList<ThemeManifest> List() => [.. _themes.Values.OrderBy(static t => t.Id, StringComparer.Ordinal)];

    public ThemeManifest? Find(string id) => _themes.GetValueOrDefault(id);
}

/// <summary>记下被调用的同步器（共享一个列表，看先后）；可以在同步时顺手做点事（比如把主题「同步」进目录）。</summary>
internal sealed class RecordingSynchronizer(string name, List<string> calls, Action? onSync = null) : IPackageSynchronizer
{
    public Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default)
    {
        calls.Add(name);
        onSync?.Invoke();
        return Task.FromResult<IReadOnlyList<string>>([]);
    }
}

/// <summary>只会同步（记一笔）的插件安装器：看引导与轮询是不是先同步插件、且同一个实例只调一次。</summary>
internal sealed class RecordingInstaller(List<string> calls) : IPluginInstaller
{
    public Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default)
    {
        calls.Add("plugins");
        return Task.FromResult<IReadOnlyList<string>>([]);
    }

    public Task<PluginInstallResult> InstallAsync(Stream package, PluginInstallOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<PluginInstallResult> InstallAsync(string packageId, string? version = null, PluginInstallOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<PluginInstallResult> InstallFromUrlAsync(Uri url, PluginInstallOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version, bool deleteData, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<PluginPackageInfo>> VersionsAsync(string packageId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public IReadOnlyList<InstalledPackageInfo> Installed() => [];
}
