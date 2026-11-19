using Microsoft.AspNetCore.Http;
using NetPress.Contents;

namespace NetPress.Routing;

/// <summary>
/// 固定链接路由器。路由表由内容类型与分类法注册表自动生成：公开类型的固定链接模式与归档路径、公开分类法的术语归档路径；插件改注册就改了路由，
/// 不需要「刷新重写规则」。每个 Shell 一份。
/// </summary>
public interface IPermalinkRouter
{
    /// <summary>把请求路径匹配成路由值。</summary>
    /// <param name="path">请求路径。</param>
    /// <param name="query">查询串（搜索词 <c>q</c>，可用 <c>post_type</c> 限定一个公开内容类型）。</param>
    /// <returns>路由值；匹配不到为 <see cref="RouteKind.NotFound"/>。</returns>
    RouteValues Match(PathString path, IQueryCollection? query = null);

    /// <summary>某条内容的固定链接（站点相对路径）。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="slug">slug。</param>
    /// <returns>路径；类型不公开为 <see langword="null"/>。</returns>
    string? PermalinkFor(string type, string slug);

    /// <summary>某条内容的固定链接。</summary>
    /// <param name="content">内容。</param>
    /// <returns>路径；类型不公开为 <see langword="null"/>。</returns>
    string? PermalinkFor(Content content);

    /// <summary>某个类型归档页的路径。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="page">页码。</param>
    /// <returns>路径；没有归档页为 <see langword="null"/>。</returns>
    string? ArchiveFor(string type, int page = 1);

    /// <summary>某个术语归档页的路径。</summary>
    /// <param name="taxonomy">分类法。</param>
    /// <param name="slug">术语 slug。</param>
    /// <param name="page">页码。</param>
    /// <returns>路径；分类法不公开为 <see langword="null"/>。</returns>
    string? TermArchiveFor(string taxonomy, string slug, int page = 1);

    /// <summary>某个作者归档页的路径：<c>/author/{slug}</c>。</summary>
    /// <param name="slug">作者 slug。</param>
    /// <param name="page">页码。</param>
    /// <returns>路径。</returns>
    string AuthorArchiveFor(string slug, int page = 1);

    /// <summary>某个日期归档页的路径：<c>/2026</c>、<c>/2026/10</c>、<c>/2026/10/26</c>。</summary>
    /// <param name="date">年 / 月 / 日。</param>
    /// <param name="page">页码。</param>
    /// <returns>路径。</returns>
    string DateArchiveFor(DateArchive date, int page = 1);

    /// <summary>首页第 <paramref name="page"/> 页的路径。</summary>
    /// <param name="page">页码。</param>
    /// <returns>路径。</returns>
    string FrontPage(int page = 1);
}
