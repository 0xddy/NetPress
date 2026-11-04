using System.Text.Json.Serialization;
using NetPress.Contents;

namespace NetPress.Routing;

/// <summary>页面列表只需要的公开页面字段，顺序与站点页面菜单一致。</summary>
/// <param name="Id">页面 ID。</param>
/// <param name="ParentId">父页面 ID，根页面为 null。</param>
/// <param name="Title">页面的纯文本标题。</param>
/// <param name="Url">路由器按当前站点设置生成的固定链接。</param>
public sealed record PageListEntry(long Id, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? ParentId, string Title, string Url);

/// <summary>生成使用当前固定链接规则的公开页面索引。</summary>
public static class PublishedPageLinks
{
    /// <summary>按页面排序值、标题和 ID 读取一页公开条目。编辑器和访客使用相同的查询和固定链接。</summary>
    /// <param name="store">当前站点内容存储。</param>
    /// <param name="router">当前站点的固定链接路由器。</param>
    /// <param name="page">从 1 开始的页码。</param>
    /// <param name="pageSize">每页条数，受内容查询上限约束。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可链接的页面、符合查询的页面总数以及是否还有下一页。</returns>
    public static async Task<(IReadOnlyList<PageListEntry> Items, int Total, bool HasNext)> ReadPublishedPageLinksAsync(this IContentStore store, IPermalinkRouter router,
        int page, int pageSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(router);
        var query = new ContentQuery
        {
            Types = ["page"],
            Statuses = [ContentStatus.Published],
            Order = ContentOrder.SortOrder,
            Page = page,
            PageSize = pageSize,
        };
        // 只有存储和路由都明确支持精简读取时才投影；插件路由仍可使用完整正文及元数据。
        if (store is IContentOutlineStore outlines && router is ISlugPermalinkRouter slugRouter && slugRouter.CanLinkBySlug("page"))
        {
            var index = await outlines.QueryOutlineAsync(query, cancellationToken);
            // 表达式钩子可以替换查询；混入其他类型时也要逐项尊重路由能力。
            if (index.Items.All(item => slugRouter.CanLinkBySlug(item.Type)))
            {
                var links = new List<PageListEntry>(index.Items.Count);
                foreach (var item in index.Items)
                {
                    if (router.PermalinkFor(item.Type, item.Slug) is { Length: > 0 } url)
                        links.Add(new PageListEntry(item.Id, item.ParentId, item.Title, url));
                }
                return (links, index.Total, index.HasNext);
            }
        }
        var result = await store.QueryAsync(query, cancellationToken);
        var items = new List<PageListEntry>(result.Items.Count);
        foreach (var item in result.Items)
        {
            if (router.PermalinkFor(item) is { Length: > 0 } url)
                items.Add(new PageListEntry(item.Id, item.ParentId, item.Title, url));
        }
        return (items, result.Total, result.HasNext);
    }
}
