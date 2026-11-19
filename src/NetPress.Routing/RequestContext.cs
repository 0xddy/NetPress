using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Routing;

/// <summary><see cref="IRequestContext"/> 的请求作用域实现；前端控制器用 <see cref="SetMain"/> 填入。</summary>
public sealed class RequestContext : IRequestContext
{
    /// <inheritdoc />
    public bool IsResolved { get; private set; }

    /// <inheritdoc />
    public RouteValues Route { get; private set; } = RouteValues.NotFound("/");

    /// <inheritdoc />
    public ContentPage Contents { get; private set; } = ContentPage.Empty;

    /// <inheritdoc />
    public Content? Content { get; private set; }

    /// <inheritdoc />
    public Term? Term { get; private set; }

    /// <inheritdoc />
    public User? Author { get; private set; }

    /// <inheritdoc />
    public DateArchive? Date => Route.Kind == RouteKind.DateArchive && Route.Year is { } year ? new DateArchive(year, Route.Month, Route.Day) : null;

    /// <inheritdoc />
    public MediaItem? Attachment { get; private set; }

    /// <inheritdoc />
    public bool IsSingular => Content is not null;

    /// <inheritdoc />
    public bool IsArchive => !Is404 && Route.Kind is RouteKind.Archive or RouteKind.TermArchive or RouteKind.AuthorArchive or RouteKind.DateArchive;

    /// <inheritdoc />
    public bool IsTermArchive => !Is404 && Route.Kind == RouteKind.TermArchive;

    /// <inheritdoc />
    public bool IsAuthorArchive => !Is404 && Route.Kind == RouteKind.AuthorArchive;

    /// <inheritdoc />
    public bool IsDateArchive => !Is404 && Route.Kind == RouteKind.DateArchive;

    /// <inheritdoc />
    public bool IsAttachment => Content is { Type: MediaContentType.Name };

    /// <inheritdoc />
    public bool IsFrontPage => !Is404 && (Route.Kind == RouteKind.FrontPage || Route.StaticFrontPage);

    /// <inheritdoc />
    public bool IsPostsPage => !Is404 && Route.PostsPage;

    /// <inheritdoc />
    public bool IsSearch => !Is404 && Route.Kind == RouteKind.Search;

    /// <inheritdoc />
    public bool Is404 { get; private set; } = true;

    /// <inheritdoc />
    public int Page => Route.Page;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> Data => _data;

    private readonly Dictionary<string, object?> _data = new(StringComparer.Ordinal);

    /// <summary>内部重新分派前清除上一个页面的查询与模板数据。</summary>
    internal void Reset()
    {
        SetMain(RouteValues.NotFound("/"), ContentPage.Empty);
        IsResolved = false;
        _data.Clear();
    }

    /// <summary>给模板放一个值（自定义页面的 <c>page.{key}</c>）。</summary>
    /// <param name="key">键。</param>
    /// <param name="value">值。</param>
    public void SetData(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _data[key] = value;
    }

    /// <inheritdoc />
    public bool IsSingularOf(string type) => Content is { } content && content.Type == type;

    /// <inheritdoc />
    public bool IsArchiveOf(string type) => !Is404 && Route.Kind == RouteKind.Archive && Route.Types.Contains(type, StringComparer.Ordinal);

    /// <inheritdoc />
    public bool IsTermArchiveOf(string taxonomy) => IsTermArchive && Route.Taxonomy == taxonomy;

    /// <summary>填入路由值与主查询结果。单页查不到内容、术语归档查不到术语、作者归档查不到作者、日期归档一条都没有、列表页码超出范围都是 404。</summary>
    /// <param name="route">路由值。</param>
    /// <param name="contents">主查询结果；404 路由给空页。</param>
    /// <param name="term">术语归档时的术语；找不到为 <see langword="null"/>。</param>
    /// <param name="author">作者归档时的作者；找不到为 <see langword="null"/>。</param>
    /// <param name="attachment">附件页时的媒体；别的页面为 <see langword="null"/>。</param>
    public void SetMain(RouteValues route, ContentPage contents, Term? term = null, User? author = null, MediaItem? attachment = null)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(contents);
        Route = route;
        IsResolved = true;
        Contents = contents;
        Content = route.Kind == RouteKind.Singular && contents.Items.Count > 0 ? contents.Items[0] : null;
        Term = route.Kind == RouteKind.TermArchive ? term : null;
        Author = route.Kind == RouteKind.AuthorArchive ? author : null;
        Attachment = IsAttachment ? attachment : null;
        Is404 = route.Kind switch
        {
            RouteKind.NotFound => true,
            RouteKind.Singular => Content is null || route.Page > NetPress.Blocks.BlockContentPagination.CountPages(Content.Body),
            RouteKind.TermArchive => Term is null || (route.Page > 1 && contents.Items.Count == 0),
            RouteKind.AuthorArchive => Author is null || (route.Page > 1 && contents.Items.Count == 0),
            RouteKind.DateArchive => contents.Items.Count == 0,   // 同 WordPress：没有一篇的日期归档是 404
            _ => route.Page > 1 && contents.Items.Count == 0,
        };
        if (route.Kind == RouteKind.Singular && Is404)
        {
            Content = null;
            Contents = ContentPage.Empty;
        }
    }
}
