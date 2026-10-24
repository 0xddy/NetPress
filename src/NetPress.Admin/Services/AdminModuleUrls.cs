using NetPress.Kernel.Shells;

namespace NetPress.Admin.Services;

/// <summary>
/// JS 应用页的模块与样式表地址解析（<see cref="AdminModulePage.Module"/> 的规则）：
/// 以 <c>/</c> 开头的绝对地址原样用；插件写的相对路径映射到 <c>/_plugins/{id}/{version}/…</c>（版本取当前 Shell 装着的那一个）；
/// 核心写的相对路径映射到 <c>/_content/NetPress.Admin/…</c>。插件不在当前 Shell 里（地址登记过但插件已停用）时给 <see langword="null"/>。
/// </summary>
internal static class AdminModuleUrls
{
    /// <summary>插件静态资源地址前缀（与 <c>NetPress.Theming</c> 的 <c>AssetRegistry.PluginPrefix</c> 同一套，后台不引用主题模块所以在这里重写一份）。</summary>
    private const string PluginPrefix = "/_plugins/";

    /// <summary>核心后台静态资源的目录。</summary>
    private const string CorePrefix = "/_content/NetPress.Admin/";

    /// <summary>解析一个模块或样式表地址。</summary>
    /// <param name="source">登记时写的地址。</param>
    /// <param name="pluginId">登记它的插件；核心为 <c>netpress</c>。</param>
    /// <param name="plugins">当前 Shell 装着的插件。</param>
    /// <returns>站内地址；插件不在当前 Shell 里为 <see langword="null"/>。</returns>
    public static string? Resolve(string? source, string pluginId, IReadOnlyList<PluginContext> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        var path = source.Trim();
        if (path.StartsWith('/'))
        {
            return path;
        }

        if (string.IsNullOrEmpty(pluginId) || string.Equals(pluginId, RegistrySet.CorePluginId, StringComparison.Ordinal))
        {
            return CorePrefix + path.TrimStart('/');
        }

        foreach (var plugin in plugins)
        {
            if (string.Equals(plugin.Id, pluginId, StringComparison.Ordinal))
            {
                return $"{PluginPrefix}{plugin.Id}/{plugin.Version.ToNormalizedString()}/{path}";
            }
        }

        return null;
    }
}
