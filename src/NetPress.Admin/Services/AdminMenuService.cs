using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>侧栏菜单的一段：一个分组（仪表盘那段没有分组）与它可见的一级项。</summary>
/// <param name="Group">分组；<see langword="null"/> 为最前面那段。</param>
/// <param name="Items">一级项（已按能力过滤、排好序，子项同样）。</param>
public sealed record AdminMenuSection(AdminMenuGroup? Group, IReadOnlyList<AdminMenuEntry> Items);

/// <summary>
/// 把注册表里的声明组装成当前用户看到的侧栏菜单（19「后台外壳」、35 G1）：
/// 登记项 + 按内容类型生成的项（全部 / 新建 / 挂接分类法的术语页）→ <c>Admin.Menu</c> 钩子（插件增删改、加角标）→ 按能力过滤
/// → 空分组隐藏、只剩一个子项的父级折成那一项 → 分组内按顺序排。请求作用域。
/// 「外观 → 主题」带主题更新计数（<paramref name="themeInstaller"/>，没有主题子系统时为 <see langword="null"/>）。
/// </summary>
public sealed class AdminMenuService(IAdminMenuRegistry registry, IContentTypeRegistry contentTypes, ITaxonomyRegistry taxonomies, IAdminSettingsRegistry settingsPages, AdminSettingsTabs settingsTabs, IHooks hooks, AdminContext admin, IStringLocalizer translator, NetPress.Kernel.Themes.IThemeInstaller? themeInstaller = null)
{
    private IReadOnlyList<AdminMenuSection>? _sections;
    private int _themeUpdateCount;

    /// <summary>当前用户的菜单。请求内复用，主题更新数变动时重新应用菜单钩子。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>各段。</returns>
    public async ValueTask<IReadOnlyList<AdminMenuSection>> GetAsync(CancellationToken cancellationToken = default)
    {
        var themeUpdateCount = themeInstaller is { CanInstall: true } installer ? installer.Available.Count : 0;
        if (_sections is not null && _themeUpdateCount == themeUpdateCount)
        {
            return _sections;
        }

        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        var entries = Compose(owned);
        ThemeUpdates(entries, themeUpdateCount);
        IList<AdminMenuEntry> tree = entries;
        if (hooks.HasHandlers(AdminHooks.Menu))
        {
            tree = await hooks.ApplyAsync(AdminHooks.Menu, tree, new AdminMenuArgs(admin.Principal, owned), cancellationToken);
        }

        var removed = new HashSet<string>(registry.Removed, StringComparer.Ordinal);
        var visible = new List<AdminMenuEntry>();
        foreach (var entry in tree)
        {
            if (Filter(entry, owned, removed) is { } kept)
            {
                visible.Add(kept);
            }
        }

        _themeUpdateCount = themeUpdateCount;
        _sections = Arrange(visible);
        return _sections;
    }

    /// <summary>登记项与内容类型项合并成一棵（还没过滤的）树。</summary>
    private List<AdminMenuEntry> Compose(IReadOnlySet<string> owned)
    {
        var entries = new List<AdminMenuEntry>();
        var byId = new Dictionary<string, AdminMenuEntry>(StringComparer.Ordinal);

        foreach (var item in registry.Items)
        {
            var entry = ToEntry(item);
            entries.Add(entry);
            byId[entry.Id] = entry;
        }

        var nested = new List<ContentTypeDefinition>();
        foreach (var type in contentTypes.All)
        {
            if (!type.ShowInAdmin)
            {
                continue;
            }

            if (type.AdminParent is not null)
            {
                nested.Add(type);   // 挂到别的菜单项下（「外观 → 样板」）：等登记项都进来了再挂
                continue;
            }

            var id = AdminMenuIds.ContentType(type.Name);
            var capabilityType = type.EffectiveCapabilityType;
            var entry = new AdminMenuEntry
            {
                Id = id,
                Label = admin.Localize(type.PluginId, type.Label),
                Icon = type.Icon,
                Url = AdminPaths.ContentList(type.Name),
                Group = AdminMenuGroups.Content,
                Order = type.MenuOrder,
                Capabilities = [Capabilities.Content(capabilityType, Capabilities.Edit), Capabilities.Content(capabilityType, Capabilities.EditOthers)],
                PluginId = type.PluginId,
            };
            entry.Children.Add(new AdminMenuEntry
            {
                Id = id + ":all",
                Label = translator["ContentEdit.All", admin.Localize(type.PluginId, type.Label)].Value,
                Url = AdminPaths.ContentList(type.Name),
                Order = 10,
                Capabilities = entry.Capabilities,
                PluginId = type.PluginId,
            });
            entry.Children.Add(new AdminMenuEntry
            {
                Id = id + ":new",
                Label = type.NewLabel is { } newLabel ? admin.Localize(type.PluginId, newLabel) : translator["ContentEdit.AddNew", admin.Localize(type.PluginId, type.Label)].Value,
                Url = AdminPaths.ContentNew(type.Name),
                Order = 20,
                Capabilities = [Capabilities.Content(capabilityType, Capabilities.Create)],
                PluginId = type.PluginId,
            });
            var order = 30;
            foreach (var taxonomy in taxonomies.All)
            {
                if (!taxonomy.ShowInAdmin || !taxonomy.AppliesTo(type))
                {
                    continue;
                }

                var applicableCount = contentTypes.All.Count(t => t.ShowInAdmin && taxonomy.AppliesTo(t));
                entry.Children.Add(new AdminMenuEntry
                {
                    Id = AdminMenuIds.Terms(taxonomy.Name) + ":" + type.Name,
                    Label = string.IsNullOrEmpty(taxonomy.Label) ? taxonomy.Name : admin.Localize(taxonomy.PluginId, taxonomy.Label),
                    Url = applicableCount <= 1
                        ? AdminPaths.Terms(taxonomy.Name)
                        : AdminPaths.Terms(taxonomy.Name) + "?type=" + Uri.EscapeDataString(type.Name),
                    Order = order,
                    Capabilities = [Capabilities.Terms(taxonomy.Name, Capabilities.Manage)],
                    PluginId = taxonomy.PluginId,
                });
                order += 10;
            }

            entries.Add(entry);
            byId[id] = entry;
        }

        // 挂在别的菜单项下的类型只出一个子项（列表页）；父项不在就照常自成一项
        foreach (var type in nested)
        {
            var capabilities = (IReadOnlyList<string>)[Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Edit), Capabilities.Content(type.EffectiveCapabilityType, Capabilities.EditOthers)];
            var child = new AdminMenuEntry
            {
                Id = AdminMenuIds.ContentType(type.Name),
                Label = admin.Localize(type.PluginId, type.Label),
                Url = type.Name == NetPress.Blocks.PatternContent.Type ? AdminPaths.PatternWorkspace : AdminPaths.ContentList(type.Name),
                Order = type.MenuOrder,
                Capabilities = capabilities,
                PluginId = type.PluginId,
            };
            if (byId.TryGetValue(type.AdminParent!, out var parent))
            {
                parent.Children.Add(child);
            }
            else
            {
                child.Icon = type.Icon;
                child.Group = AdminMenuGroups.Content;
                entries.Add(child);
            }

            byId[child.Id] = child;
        }

        // 声明式设置页（shell.Admin.Settings）：挂在「设置」下，一页一个子项
        if (byId.TryGetValue(AdminMenuIds.Settings, out var settingsEntry))
        {
            // 「撰写」排在「常规」后面：默认分类或文章形式提供设置入口，不依赖主题支持。
            if (taxonomies.Find(PostFormats.Taxonomy) is not null || taxonomies.All.Any(t => t.DefaultTerm is not null && contentTypes.All.Any(type => type.ShowInAdmin && t.AppliesTo(type))))
            {
                settingsEntry.Children.Add(new AdminMenuEntry
                {
                    Id = "settings:writing",
                    Label = translator["AdminMenu.Writing"].Value,
                    Url = AdminPaths.WritingSettings,
                    Order = 20,
                    Capabilities = [Capabilities.SiteSettings],
                });
            }

            foreach (var page in settingsPages.All)
            {
                settingsEntry.Children.Add(new AdminMenuEntry
                {
                    Id = AdminMenuIds.SettingsPage(page.Key),
                    Label = admin.Localize(page.PluginId, page.Title),
                    Url = AdminPaths.SettingsPage(page.Key),
                    Order = 100 + page.Order,
                    Capabilities = [page.Capability],
                    PluginId = page.PluginId,
                });
            }
        }

        foreach (var (parentId, children) in registry.Children)
        {
            if (!byId.TryGetValue(parentId, out var parent))
            {
                // 父项不存在（插件没启用、ID 写错）：子项没地方挂，忽略
                continue;
            }

            foreach (var child in children)
            {
                parent.Children.Add(ToEntry(child));
            }
        }

        if (settingsEntry is not null)
        {
            var groups = settingsTabs.Visible(owned)
                .Select(static tab => tab.Group)
                .DistinctBy(static group => group.Url)
                .ToList();
            if (groups.Count > 0 && !AdminContext.Satisfies(owned, settingsEntry.Capabilities))
            {
                // 单独获授模块管理权限的用户也能进入分组。常规站点设置仍遵守原来的上级权限。
                settingsEntry.Children.Clear();
                settingsEntry.Capabilities = [];
            }

            foreach (var group in groups)
            {
                settingsEntry.Children.Add(new AdminMenuEntry
                {
                    Id = "settings:group:" + group.Url,
                    Label = admin.Localize(group.TextDomain, group.Title),
                    Icon = settingsEntry.Icon,
                    Url = group.Url,
                    Order = 100,
                });
            }
        }

        return entries;
    }

    /// <summary>
    /// 「主题」后面的更新计数（WordPress 的「主题 %s」带 <c>span.update-plugins</c>）：上次检查到的可用主题更新数；
    /// 不能在运行时更新（不可变部署、没有安装根）时不出，同 WordPress 没有 <c>update_themes</c> 能力时不出。
    /// </summary>
    private static void ThemeUpdates(List<AdminMenuEntry> entries, int count)
    {
        if (count == 0)
        {
            return;
        }

        var themes = entries.FirstOrDefault(static e => e.Id == AdminMenuIds.Appearance)?.Children.FirstOrDefault(static c => c.Id == "themes");
        themes?.Badge = count;
    }

    private AdminMenuEntry ToEntry(AdminMenuItem item) => new()
    {
        Id = item.Id,
        Label = admin.Localize(item.PluginId, item.Label),
        Url = item.Url,
        Icon = item.Icon,
        Group = item.Group,
        Order = item.Order,
        Capabilities = item.Capabilities,
        PluginId = item.PluginId,
    };

    /// <summary>按能力与移除记录过滤；一级项没地址又没有可见子项就整个不显示；只剩一个子项且自己没地址的父级折成那个子项。</summary>
    private static AdminMenuEntry? Filter(AdminMenuEntry entry, IReadOnlySet<string> owned, HashSet<string> removed)
    {
        if (removed.Contains(entry.Id) || !AdminContext.Satisfies(owned, entry.Capabilities))
        {
            return null;
        }

        var children = entry.Children
            .Where(c => !removed.Contains(c.Id) && AdminContext.Satisfies(owned, c.Capabilities))
            .OrderBy(static c => c.Order)
            .ToList();

        if (children.Count == 0)
        {
            if (entry.Url is null)
            {
                return null;
            }

            entry.Children.Clear();
            return entry;
        }

        if (children.Count == 1 && entry.Url is null)
        {
            // 折成那一项：子项自带图标说明它能独立成项（「我的账户」），用它的名字；否则保留父级的名字与图标（「设置」只剩「常规」时仍叫「设置」）
            var only = children[0];
            if (only.Icon is null)
            {
                only.Label = entry.Label;
                only.Icon = entry.Icon;
            }

            only.Group = entry.Group;
            only.Order = entry.Order;
            only.Badge ??= entry.Badge;
            only.Children.Clear();
            return only;
        }

        entry.Url ??= children[0].Url;
        entry.Children.Clear();
        foreach (var child in children)
        {
            child.Children.Clear();
            entry.Children.Add(child);
        }

        return entry;
    }

    private List<AdminMenuSection> Arrange(List<AdminMenuEntry> visible)
    {
        var sections = new List<AdminMenuSection>();
        var ungrouped = visible.Where(static e => e.Group is null).OrderBy(static e => e.Order).ToList();
        if (ungrouped.Count > 0)
        {
            sections.Add(new AdminMenuSection(null, ungrouped));
        }

        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in registry.Groups.OrderBy(static g => g.Order))
        {
            known.Add(group.Id);
            var items = visible.Where(e => e.Group == group.Id).OrderBy(static e => e.Order).ToList();
            if (items.Count > 0)
            {
                sections.Add(new AdminMenuSection(group, items));
            }
        }

        // 挂在没登记过的分组上的项：按分组 ID 当显示名，排在最后
        foreach (var orphan in visible.Where(e => e.Group is not null && !known.Contains(e.Group!)).GroupBy(static e => e.Group!, StringComparer.Ordinal))
        {
            sections.Add(new AdminMenuSection(new AdminMenuGroup(orphan.Key, orphan.Key, int.MaxValue), [.. orphan.OrderBy(static e => e.Order)]));
        }

        return sections;
    }
}
