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

        async Task<BlockTree> PagesAsync() =>
            services.GetService<IPermalinkRouter>() is { } router
                ? await PageListBlock.TreeAsync(store, router, null, known, PostData.ContentId(context.Context), context.CancellationToken).ConfigureAwait(false)
                : BlockTree.Empty;
    }
}
