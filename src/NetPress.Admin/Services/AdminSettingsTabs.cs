using NetPress.Kernel.Plugins;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>为菜单和模块页提供同一份设置标签。已启用插件提供表单，停用插件仅由清单提供标题和地址。</summary>
public sealed class AdminSettingsTabs(IAdminPageRegistry pages, IPluginCatalog catalog, IReadOnlyList<PluginContext> activePlugins)
{
    private IReadOnlyList<AdminSettingsTab>? _tabs;

    internal IReadOnlyList<AdminSettingsTab> All => _tabs ??= Collect();

    internal IReadOnlyList<AdminSettingsTab> Visible(IReadOnlySet<string> owned)
    {
        var active = All.Where(tab => tab.Page is { } page && AdminContext.Satisfies(owned, page.Capabilities)).ToList();
        var permittedGroups = active.Select(static tab => tab.Group.Url).ToHashSet(StringComparer.Ordinal);
        var siteSettings = owned.Contains(Capabilities.SiteSettings);
        active.AddRange(All.Where(tab => tab.Page is null && (siteSettings || permittedGroups.Contains(tab.Group.Url))));
        return active;
    }

    private List<AdminSettingsTab> Collect()
    {
        var tabs = pages.All.Where(static page => page.SettingsGroup is not null)
            .ToDictionary(static page => page.Url, static page => new AdminSettingsTab(page.SettingsGroup!, page.Url, page.Title, page.PluginId, page), StringComparer.OrdinalIgnoreCase);
        var groups = tabs.Values.Select(static tab => tab.Group)
            .Prepend(AdminSettingsGroups.SearchEngines)
            .Prepend(AdminSettingsGroups.CacheConnections)
            .DistinctBy(static group => group.Url).ToDictionary(static group => group.Url, StringComparer.Ordinal);

        var inactive = catalog.Plugins.Select(static descriptor => descriptor.Id)
            .Except(activePlugins.Select(static plugin => plugin.Id), StringComparer.Ordinal).Order(StringComparer.Ordinal);
        foreach (var id in inactive)
        {
            var versions = catalog.Find(id);
            if (versions.Count == 0)
            {
                continue;
            }

            var manifest = versions[0].Manifest;
            foreach (var (url, title) in manifest.SettingsTabs)
            {
                var parent = url[..url.LastIndexOf('/')];
                if (groups.TryGetValue(parent, out var group) && pages.Find(url) is null && !groups.ContainsKey(url))
                {
                    tabs.TryAdd(url, new AdminSettingsTab(group, url, title, id, InactivePluginName: manifest.Name));
                }
            }
        }

        return tabs.Values
            .OrderBy(static tab => string.Equals(tab.PluginId, "netpress", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(static tab => tab.Url, StringComparer.Ordinal)
            .ToList();
    }
}

internal sealed record AdminSettingsTab(AdminSettingsGroup Group, string Url, string Title, string PluginId, AdminModulePage? Page = null, string? InactivePluginName = null);
