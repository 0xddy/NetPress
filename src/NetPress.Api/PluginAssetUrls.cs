using NetPress.Kernel.Shells;

namespace NetPress.Api;

/// <summary>
/// 插件或核心登记的静态资源路径 → 站内地址：以 <c>/</c> 开头的绝对地址原样用；插件写的相对路径映射到
/// <c>/_plugins/{id}/{version}/…</c>（版本取当前 Shell 装着的那一个）；核心写的相对路径映射到 <c>/_content/NetPress.Admin/…</c>。
/// 插件不在当前 Shell 里（定义还在但插件已停用）时给 <see langword="null"/>。
/// </summary>
/// <remarks>
/// 与 <c>NetPress.Admin.Services.AdminModuleUrls</c> 同一套规则（后台 JS 应用页用那一份）。NetPress.Admin 不引用 NetPress.Api，
/// 规则本身又不属于 SDK 契约，所以这里重写一份；改了一边记得改另一边。
/// </remarks>
internal static class PluginAssetUrls
{
    /// <summary>插件静态资源地址前缀。</summary>
    private const string PluginPrefix = "/_plugins/";

    /// <summary>核心后台静态资源的目录。</summary>
    private const string CorePrefix = "/_content/NetPress.Admin/";

    /// <summary>解析一个资源地址。</summary>
    /// <param name="source">登记时写的地址。</param>
    /// <param name="pluginId">登记它的插件；核心为 <c>netpress</c>。</param>
    /// <param name="plugins">当前 Shell 装着的插件。</param>
    /// <returns>站内地址；没写地址或插件不在当前 Shell 里为 <see langword="null"/>。</returns>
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
