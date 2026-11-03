using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Menus;
using NetPress.Routing;

namespace NetPress.Blocks;

/// <summary>空导航按共享菜单、经典菜单、页面列表的顺序显示内容；访客读取不创建菜单记录。</summary>
internal static class NavigationFallback
{
    internal const string PublishedTargets = "netpress.navigation.publishedTargets";

    internal static async Task<Html> RenderAsync(BlockRenderContext context, Dictionary<string, object?> childContext)
    {
        var services = context.Services;
        if (services.GetService<IContentStore>() is not { } store || services.GetService<IBlockRenderer>() is not { } renderer)
            return Html.Empty;

        var latest = await store.QueryAsync(new ContentQuery
        {
            Types = [NavigationContent.Type],
            Statuses = [ContentStatus.Published],
            PageSize = 1,
            Order = ContentOrder.PublishedDescending,
        }, context.CancellationToken).ConfigureAwait(false);
        BlockTree tree;
        var known = new HashSet<long>();
        if (latest.Items is [{ Password: null or "" } shared])
        {
            context.AddCacheTag("content:" + shared.Id.ToString(CultureInfo.InvariantCulture));
            tree = shared.Body.IsEmpty ? await PagesAsync().ConfigureAwait(false) : shared.Body;
        }
        else
        {
            var classic = services.GetService<IMenuStore>() is { } menus
                ? await menus.ResolveFallbackAsync(context.CancellationToken).ConfigureAwait(false) : [];
            tree = classic.Count > 0 ? new BlockTree { Blocks = classic.Select(FromMenu).ToArray() } : await PagesAsync().ConfigureAwait(false);
        }
        childContext[PublishedTargets] = known;
        return await renderer.RenderAsync(tree, context.Options with { Context = childContext }, context.CancellationToken).ConfigureAwait(false);

        Block FromMenu(ResolvedMenuItem resolved)
        {
            var item = resolved.Item;
            var contentId = item.Kind == MenuItemKinds.Content ? item.TargetId : null;
            if (contentId is { } id)
                known.Add(id);
            return new Block
            {
                Type = resolved.Children.Count > 0 ? "core/navigation-submenu" : "core/navigation-link",
                Attrs = JsonSerializer.SerializeToElement(new
                {
                    label = Html.Escape(resolved.Label),
                    url = resolved.Url,
                    kind = contentId.HasValue ? "post-type" : "custom",
                    targetId = contentId,
                    title = item.TitleAttribute.Length > 0 ? item.TitleAttribute : null,
                    description = Html.Escape(item.Description),
                    rel = item.Rel,
                    opensInNewTab = item.OpenInNewTab,
                    className = item.CssClasses,
                }),
                Children = resolved.Children.Select(FromMenu).ToArray(),
            };
        }

        async Task<BlockTree> PagesAsync()
        {
            if (services.GetService<IPermalinkRouter>() is not { } router)
                return BlockTree.Empty;
            var pages = new List<Content>();
            var query = new ContentQuery { Types = ["page"], Statuses = [ContentStatus.Published], Order = ContentOrder.SortOrder, PageSize = ContentQuery.MaxPageSize };
            ContentPage page;
            do
            {
                page = await store.QueryAsync(query, context.CancellationToken).ConfigureAwait(false);
                pages.AddRange(page.Items);
                query = query with { Page = query.Page + 1 };
            }
            while (page.HasNext);
            var children = pages.ToLookup(static item => item.ParentId);
            return new BlockTree { Blocks = Build(null) };

            List<Block> Build(long? parentId)
            {
                var blocks = new List<Block>();
                foreach (var item in children[parentId])
                {
                    if (router.PermalinkFor(item) is not { } url || !known.Add(item.Id))
                        continue;
                    var nested = Build(item.Id);
                    blocks.Add(new Block
                    {
                        Type = nested.Count > 0 ? "core/navigation-submenu" : "core/navigation-link",
                        Attrs = JsonSerializer.SerializeToElement(new { label = Html.Escape(item.Title), url, kind = "post-type", targetId = item.Id }),
                        Children = nested,
                    });
                }
                return blocks;
            }
        }
    }
}
