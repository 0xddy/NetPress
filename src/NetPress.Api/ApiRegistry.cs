using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using NetPress.Kernel.Shells;

namespace NetPress.Api;

/// <summary>核心的 API 注册表，每个 Shell 一份：插件在 <c>Configure</c> 里登记端点分组。冻结后只读。</summary>
public sealed partial class ApiRegistry : IApiRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<ApiMapping> _mappings = [];

    /// <inheritdoc />
    public string Name => "api";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<ApiMapping> All => _mappings;

    /// <inheritdoc />
    public void Map(string version, Action<IEndpointRouteBuilder> configure) => Add(RegistrySet.CorePluginId, version, configure);

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string pluginId, string version, Action<IEndpointRouteBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        if (IsFrozen)
        {
            throw new InvalidOperationException("API 注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");  // i18n: ignore
        }

        if (string.IsNullOrWhiteSpace(version) || !VersionPattern().IsMatch(version))
        {
            throw new ArgumentException($"版本段「{version}」不合法：小写字母或数字开头，只能含小写字母、数字、点、连字符", nameof(version));  // i18n: ignore
        }

        _mappings.Add(new ApiMapping(pluginId, version, configure));
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    private sealed class PluginView(ApiRegistry core, string pluginId) : IApiRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<ApiMapping> All => core.All;

        public void Map(string version, Action<IEndpointRouteBuilder> configure) => core.Add(pluginId, version, configure);
    }
}
