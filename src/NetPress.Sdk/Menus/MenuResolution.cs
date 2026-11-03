using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;

namespace NetPress.Menus;

/// <summary>按排序和层级解析一份经典菜单快照，位置菜单与导入共享导航采用同一公开链接。</summary>
public static class MenuResolution
{
    /// <summary>批量读取内容与术语目标，去掉已经失效的项及其子树。</summary>
    public static async Task<IReadOnlyList<ResolvedMenuItem>> ResolveItemsAsync(this Menu menu, IContentStore contentStore, ITermStore termStore,
        IPermalinkRouter router, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(contentStore);
        ArgumentNullException.ThrowIfNull(termStore);
        ArgumentNullException.ThrowIfNull(router);
        if (menu.Items.Count == 0)
        {
            return [];
        }

        var contentIds = menu.Items.Where(static i => i.Kind == MenuItemKinds.Content && i.TargetId is not null).Select(static i => i.TargetId!.Value).Distinct().ToList();
        var termIds = menu.Items.Where(static i => i.Kind == MenuItemKinds.Term && i.TargetId is not null).Select(static i => i.TargetId!.Value).Distinct().ToList();
        var contents = new Dictionary<long, Content>();
        foreach (var batch in contentIds.Chunk(ContentQuery.MaxPageSize))
        {
            var page = await contentStore.QueryAsync(new ContentQuery { Ids = batch, Statuses = [ContentStatus.Published], PageSize = batch.Length }, cancellationToken);
            foreach (var content in page.Items)
                contents[content.Id] = content;
        }
        var terms = new Dictionary<long, Term>();
        foreach (var batch in termIds.Chunk(TermQuery.MaxPageSize))
        {
            var page = await termStore.QueryAsync(new TermQuery { Ids = batch, PageSize = batch.Length }, cancellationToken);
            foreach (var term in page.Items)
                terms[term.Id] = term;
        }
        var byParent = menu.Items.ToLookup(static i => i.ParentId);
        return Build(null);

        List<ResolvedMenuItem> Build(long? parentId)
        {
            var result = new List<ResolvedMenuItem>();
            foreach (var item in byParent[parentId].OrderBy(static i => i.SortOrder).ThenBy(static i => i.Id))
            {
                string label;
                string? url;
                string? objectName = null;
                switch (item.Kind)
                {
                    case MenuItemKinds.Content:
                        if (item.TargetId is not { } contentId || !contents.TryGetValue(contentId, out var content) || router.PermalinkFor(content) is not { } permalink)
                        {
                            continue;   // 未发布、已删除或不公开的内容：整项连同子项不出现
                        }

                        label = item.Label.Length > 0 ? item.Label : content.Title;
                        url = permalink;
                        objectName = content.Type;
                        break;
                    case MenuItemKinds.Term:
                        if (item.TargetId is not { } termId || !terms.TryGetValue(termId, out var term) || router.TermArchiveFor(term.Taxonomy, term.Slug) is not { } archive)
                        {
                            continue;
                        }

                        label = item.Label.Length > 0 ? item.Label : term.Name;
                        url = archive;
                        objectName = term.Taxonomy;
                        break;
                    case MenuItemKinds.Url:
                        label = item.Label;
                        url = item.Url;
                        break;
                    default:
                        label = item.Label;
                        url = null;
                        break;
                }

                result.Add(new ResolvedMenuItem(item, label, url, Build(item.Id)) { ObjectName = objectName });
            }

            return result;
        }
    }
}
