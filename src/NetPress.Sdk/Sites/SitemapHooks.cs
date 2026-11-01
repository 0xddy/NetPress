using NetPress.Hooks;

namespace NetPress.Sites;

/// <summary>公开站点地图的扩展点。</summary>
public static class SitemapHooks
{
    /// <summary>是否生成分类法站点地图，默认开启。索引和子地图在站点允许搜索引擎访问时共用此判定。</summary>
    public static readonly AsyncFilterHook<bool, SiteInfo> IncludeTaxonomies = new("sitemap.include-taxonomies");
}
