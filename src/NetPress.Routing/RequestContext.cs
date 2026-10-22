using NetPress.Contents;

namespace NetPress.Routing;

/// <summary><see cref="IRequestContext"/> 的请求作用域实现；前端控制器用 <see cref="SetMain"/> 填入。</summary>
public sealed class RequestContext : IRequestContext
{
    /// <inheritdoc />
    public RouteValues Route { get; private set; } = RouteValues.NotFound("/");

    /// <inheritdoc />
    public ContentPage Contents { get; private set; } = ContentPage.Empty;

    /// <inheritdoc />
    public Content? Content { get; private set; }

    /// <inheritdoc />
    public bool IsSingular => Content is not null;

    /// <inheritdoc />
    public bool IsArchive => !Is404 && Route.Kind == RouteKind.Archive;

    /// <inheritdoc />
    public bool IsFrontPage => !Is404 && Route.Kind == RouteKind.FrontPage;

    /// <inheritdoc />
    public bool IsSearch => !Is404 && Route.Kind == RouteKind.Search;

    /// <inheritdoc />
    public bool Is404 { get; private set; } = true;

    /// <inheritdoc />
    public int Page => Route.Page;

    /// <inheritdoc />
    public bool IsSingularOf(string type) => Content is { } content && content.Type == type;

    /// <inheritdoc />
    public bool IsArchiveOf(string type) => IsArchive && Route.Types.Contains(type, StringComparer.Ordinal);

    /// <summary>填入路由值与主查询结果。单页查不到内容、列表页码超出范围都是 404。</summary>
    /// <param name="route">路由值。</param>
    /// <param name="contents">主查询结果；404 路由给空页。</param>
    public void SetMain(RouteValues route, ContentPage contents)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(contents);
        Route = route;
        Contents = contents;
        Content = route.Kind == RouteKind.Singular && contents.Items.Count > 0 ? contents.Items[0] : null;
        Is404 = route.Kind switch
        {
            RouteKind.NotFound => true,
            RouteKind.Singular => Content is null,
            _ => route.Page > 1 && contents.Items.Count == 0,
        };
    }
}
