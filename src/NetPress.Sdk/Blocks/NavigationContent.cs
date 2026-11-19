using System.Text.Json;
using NetPress.Menus;

namespace NetPress.Blocks;

/// <summary>保存共享导航的内部内容类型。菜单正文保存导航链接与子菜单的区块树。</summary>
public static class NavigationContent
{
    /// <summary>本站导航内容类型；WordPress 导入导出名为 wp_navigation。</summary>
    public const string Type = "navigation";

    /// <summary>将经典菜单转为编辑器区块。可选的集合标出已经检查过发布状态的内容项。</summary>
    public static BlockTree FromClassicMenu(IReadOnlyList<ResolvedMenuItem> items, ISet<long>? publishedTargets = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new BlockTree { Blocks = items.Select(FromMenu).ToArray() };

        Block FromMenu(ResolvedMenuItem resolved)
        {
            var item = resolved.Item;
            var contentId = item.Kind == MenuItemKinds.Content ? item.TargetId : null;
            if (contentId is { } id)
                publishedTargets?.Add(id);
            return new Block
            {
                Type = resolved.Children.Count > 0 ? "core/navigation-submenu" : "core/navigation-link",
                Attrs = JsonSerializer.SerializeToElement(new
                {
                    label = Html.Escape(resolved.Label),
                    url = resolved.Url,
                    kind = item.Kind switch { MenuItemKinds.Content => "post-type", MenuItemKinds.Term => "taxonomy", _ => "custom" },
                    entityType = item.Kind == MenuItemKinds.Url ? "custom" : resolved.ObjectName,
                    targetId = item.TargetId,
                    title = item.TitleAttribute.Length > 0 ? item.TitleAttribute : null,
                    description = Html.Escape(item.Description),
                    rel = item.Rel,
                    opensInNewTab = item.OpenInNewTab,
                    className = item.CssClasses,
                }),
                Children = resolved.Children.Select(FromMenu).ToArray(),
            };
        }
    }
}
