using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>实时列出指定父页面的后代，在导航中复用子菜单的展开与键盘交互。</summary>
public sealed class PageListBlock : BlockRenderer
{
    private sealed class Item(PageListEntry page, Item? parent)
    {
        public PageListEntry Page { get; } = page;
        public Item? Parent { get; } = parent;
        public List<Item> Children { get; } = [];
        public bool IsAncestor { get; set; }
    }

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.AddCacheTag(CacheTags.Type("page"));
        if (context.Services.GetService<IContentStore>() is not { } store || context.Services.GetService<IPermalinkRouter>() is not { } router)
            return Html.Empty;
        long? parentId = null;
        if (context.Attrs.TryGetProperty("parentPageID", out var parent))
        {
            if (parent.ValueKind != JsonValueKind.Number || !parent.TryGetInt64(out var id) || id < 0)
                return Html.Empty;
            if (id > 0)
                parentId = id;
        }
        var currentPage = PostData.ContentId(context.Context);
        var roots = await ReadTreeAsync(store, router, parentId, currentPage, context.CancellationToken);
        if (roots.Count == 0)
            return Html.Empty;
        var navigation = context.Context.ContainsKey(NavigationBlock.SubmenuVisibility);
        var visibility = context.Context.GetValueOrDefault(NavigationBlock.SubmenuVisibility) as string;
        var nested = context.Context.ContainsKey(NavigationItemBlock.InsideSubmenu);
        var html = new StringBuilder();
        if (!nested)
            html.Append("<ul").Append(context.Wrapper(navigation ? "np-page-list is-navigation-child" : "np-page-list")).Append('>');
        var pending = new Stack<(Item Item, bool Closing)>();
        PushItems(roots);
        while (pending.TryPop(out var next))
        {
            if (next.Closing)
            {
                html.Append("</ul></li>");
                continue;
            }
            var item = next.Item;
            var page = item.Page;
            var title = page.Title is "" or "0" ? PostData.Translator(context.Services)["PageList.NoTitle"].Value : page.Title;
            var safeLabel = Html.Escape(title);
            html.Append("<li class=\"np-page-list-item");
            if (navigation)
                html.Append(" np-navigation-item");
            if (item.Children.Count > 0)
            {
                html.Append(navigation ? " has-child np-navigation-submenu" : " has-child");
                if (navigation && visibility == "always")
                    html.Append(" np-navigation-submenu--always");
            }
            if (item.IsAncestor)
                html.Append(" current-menu-ancestor");
            if (page.Id == currentPage)
                html.Append(" current-menu-item");
            html.Append("\"><a class=\"np-navigation-item__content\" href=\"").Append(Html.Escape(page.Url)).Append('"');
            if (page.Id == currentPage)
                html.Append(" aria-current=\"page\"");
            html.Append('>').Append(safeLabel).Append("</a>");
            if (item.Children.Count == 0)
            {
                html.Append("</li>");
                continue;
            }
            if (navigation)
            {
                if (visibility == "always")
                    NavigationItemBlock.AppendAlwaysIndicator(html, context);
                else
                    NavigationItemBlock.AppendToggle(html, context, title, safeLabel, visibility);
            }
            html.Append("<ul class=\"np-navigation__submenu-list\">");
            pending.Push((item, true));
            PushItems(item.Children);
        }
        if (!nested)
            html.Append("</ul>\n");
        return new Html(html.ToString());

        void PushItems(List<Item> items)
        {
            for (var i = items.Count - 1; i >= 0; i--)
                pending.Push((items[i], false));
        }
    }

    // 空导航的旧回退仍通过真正的导航链接区块渲染，使原有过滤器和样式继续生效。
    internal static async Task<BlockTree> TreeAsync(IContentStore store, IPermalinkRouter router, long? parentId,
        HashSet<long> known, long? currentPage, CancellationToken cancellationToken)
    {
        var roots = await ReadTreeAsync(store, router, parentId, currentPage, cancellationToken);
        return new BlockTree { Blocks = roots.Select(ToBlock).ToArray() };

        Block ToBlock(Item item)
        {
            var page = item.Page;
            known.Add(page.Id);
            return new Block
            {
                Type = item.Children.Count > 0 ? "core/navigation-submenu" : "core/navigation-link",
                Attrs = JsonSerializer.SerializeToElement(new { label = Html.Escape(page.Title), url = page.Url, kind = "post-type", targetId = page.Id }),
                Children = item.Children.Select(ToBlock).ToArray(),
            };
        }
    }

    private static async Task<List<Item>> ReadTreeAsync(IContentStore store, IPermalinkRouter router, long? parentId, long? currentPage, CancellationToken cancellationToken)
    {
        var pages = new List<PageListEntry>();
        for (var page = 1; page <= 20; page++)
        {
            var batch = await store.ReadPublishedPageLinksAsync(router, page, ContentQuery.MaxPageSize, cancellationToken);
            pages.AddRange(batch.Items);
            if (!batch.HasNext)
                break;
        }
        var byParent = pages.ToLookup(item => item.ParentId);
        var visited = new HashSet<long>();
        if (parentId.HasValue)
            visited.Add(parentId.Value);
        var roots = new List<Item>();
        var pending = new Stack<(long? Id, Item? Parent, List<Item> Children)>();
        pending.Push((parentId, null, roots));
        while (pending.TryPop(out var branch))
        {
            foreach (var page in byParent[branch.Id])
            {
                if (!visited.Add(page.Id) || BlockSchema.NavigationUrl(page.Url) is null)
                    continue;
                var item = new Item(page, branch.Parent);
                branch.Children.Add(item);
                if (page.Id == currentPage)
                {
                    for (var ancestor = item.Parent; ancestor is not null; ancestor = ancestor.Parent)
                        ancestor.IsAncestor = true;
                }
                pending.Push((page.Id, item, item.Children));
            }
        }
        return roots;
    }
}
