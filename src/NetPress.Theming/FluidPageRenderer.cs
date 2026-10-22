using System.Globalization;
using System.Net;
using System.Text;
using Fluid;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Media;
using NetPress.Menus;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Theming.Liquid;
using NetPress.Theming.Views;
using NetPress.Users;

namespace NetPress.Theming;

/// <summary>
/// 用主题模板渲染请求：选模板（候选 + 层叠查找）→ 视图模型 → Fluid 渲染（布局、片段、head / footer 标签）→ 写响应。
/// 请求作用域；模板执行超限或解析失败按「模板错误」处理：记日志，访客看 500，开发环境附带原因。
/// </summary>
public sealed class FluidPageRenderer : IPageRenderer
{
    private readonly ThemeRuntime _theme;
    private readonly IHooks _hooks;
    private readonly IBlockRenderer _blocks;
    private readonly IPermalinkRouter _router;
    private readonly IContentTypeRegistry _types;
    private readonly ITermStore _terms;
    private readonly IUserDirectory _users;
    private readonly ICurrentUser _currentUser;
    private readonly IContentAuthorizer _authorizer;
    private readonly IMenuStore _menus;
    private readonly ICommentStore _comments;
    private readonly IMediaLibrary _media;
    private readonly SiteSnapshotProvider _site;
    private readonly IOptions<SiteOptions> _siteOptions;
    private readonly IHostEnvironment? _environment;

    /// <summary>创建渲染器。</summary>
    /// <param name="theme">主题运行时。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="blocks">区块渲染器。</param>
    /// <param name="router">固定链接路由器。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="terms">术语存储。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="currentUser">当前访客。</param>
    /// <param name="authorizer">内容资源授权。</param>
    /// <param name="menus">菜单存储。</param>
    /// <param name="comments">评论存储。</param>
    /// <param name="media">媒体库。</param>
    /// <param name="site">站点快照。</param>
    /// <param name="siteOptions">站点 URL 选项。</param>
    /// <param name="environment">宿主环境。</param>
    public FluidPageRenderer(
        ThemeRuntime theme,
        IHooks hooks,
        IBlockRenderer blocks,
        IPermalinkRouter router,
        IContentTypeRegistry types,
        ITermStore terms,
        IUserDirectory users,
        ICurrentUser currentUser,
        IContentAuthorizer authorizer,
        IMenuStore menus,
        ICommentStore comments,
        IMediaLibrary media,
        SiteSnapshotProvider site,
        IOptions<SiteOptions> siteOptions,
        IHostEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(authorizer);
        ArgumentNullException.ThrowIfNull(menus);
        ArgumentNullException.ThrowIfNull(comments);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(siteOptions);
        _theme = theme;
        _hooks = hooks;
        _blocks = blocks;
        _router = router;
        _types = types;
        _terms = terms;
        _users = users;
        _currentUser = currentUser;
        _authorizer = authorizer;
        _menus = menus;
        _comments = comments;
        _media = media;
        _site = site;
        _siteOptions = siteOptions;
        _environment = environment;
    }

    /// <inheritdoc />
    public Task RenderAsync(HttpContext http, IRequestContext request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(request);
        return RenderCoreAsync(http, request, request.Is404 ? StatusCodes.Status404NotFound : StatusCodes.Status200OK, cancellationToken);
    }

    /// <inheritdoc />
    public Task RenderPageAsync(HttpContext http, string template, IReadOnlyDictionary<string, object?> data, int statusCode = StatusCodes.Status200OK, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        ArgumentNullException.ThrowIfNull(data);
        return RenderCoreAsync(http, new CustomRequest(http.Request.Path.Value ?? "/", template, data), statusCode, cancellationToken);
    }

    private async Task RenderCoreAsync(HttpContext http, IRequestContext request, int statusCode, CancellationToken cancellationToken)
    {
        string template;
        string html;
        try
        {
            template = _theme.Resolver.Resolve(request, _hooks);
            var context = await CreateContextAsync(http, request, cancellationToken);
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            await _theme.Renderer.RenderViewAsync(writer, template, context);
            html = writer.ToString();
        }
        catch (Exception ex) when (ex is ParseException or InvalidOperationException or FileNotFoundException or FluidException)
        {
            _theme.LogTemplateError(request.Route.Path, ex);
            http.Response.StatusCode = StatusCodes.Status500InternalServerError;
            http.Response.ContentType = "text/html; charset=utf-8";
            var detail = _environment?.IsDevelopment() == true ? $"<pre>{System.Net.WebUtility.HtmlEncode(ex.Message)}</pre>" : "";
            await http.Response.WriteAsync($"<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>模板错误</title></head><body><h1>模板错误</h1><p>页面模板无法渲染，已记录日志。</p>{detail}</body></html>", cancellationToken);
            return;
        }

        http.Response.StatusCode = statusCode;
        http.Response.ContentType = "text/html; charset=utf-8";
        await http.Response.WriteAsync(html, Encoding.UTF8, cancellationToken);
    }

    /// <summary>端点自己渲染的页面的请求上下文：没有主查询，只有模板名与数据。</summary>
    private sealed class CustomRequest(string path, string template, IReadOnlyDictionary<string, object?> data) : IRequestContext
    {
        public RouteValues Route { get; } = new() { Kind = RouteKind.Custom, Path = path, Template = template };

        public ContentPage Contents => ContentPage.Empty;

        public Content? Content => null;

        public Term? Term => null;

        public User? Author => null;

        public bool IsSingular => false;

        public bool IsArchive => false;

        public bool IsTermArchive => false;

        public bool IsAuthorArchive => false;

        public bool IsFrontPage => false;

        public bool IsSearch => false;

        public bool Is404 => false;

        public int Page => 1;

        public IReadOnlyDictionary<string, object?> Data => data;

        public bool IsSingularOf(string type) => false;

        public bool IsArchiveOf(string type) => false;

        public bool IsTermArchiveOf(string taxonomy) => false;
    }

    private async Task<TemplateContext> CreateContextAsync(HttpContext http, IRequestContext request, CancellationToken cancellationToken)
    {
        var site = _site.Current;
        var baseUrl = _siteOptions.Value.UrlFromRequest && http.Request.Host.HasValue
            ? $"{http.Request.Scheme}://{http.Request.Host.Value}"
            : site.PrimaryUrl;

        var siteView = new SiteView { Name = site.Name, Description = site.Description, Url = baseUrl, Locale = site.Locale, TimeZone = site.TimeZone };
        var route = request.Route;
        var bodyClass = _hooks.Apply(RenderHooks.BodyClass, BodyClass(request), request);
        var requestView = new RequestView
        {
            Url = route.Path + http.Request.QueryString.Value,
            Path = route.Path,
            Page = request.Page,
            IsSingular = request.IsSingular,
            IsArchive = request.IsArchive,
            IsTermArchive = request.IsTermArchive,
            IsAuthorArchive = request.IsAuthorArchive,
            IsFrontPage = request.IsFrontPage,
            IsSearch = request.IsSearch,
            Is404 = request.Is404,
            ContentType = request.Content?.Type ?? route.Type,
            Slug = request.Content?.Slug,
            Search = route.Search,
            Taxonomy = request.Term?.Taxonomy ?? route.Taxonomy,
            Term = request.Term is { } currentTerm ? TermViewOf(currentTerm) : null,
            Author = request.Author is { } currentAuthor ? AuthorViewOf(currentAuthor) : null,
            BodyClass = bodyClass,
        };

        ContentView? content = request.Content is { } current ? new ContentView(current, _hooks, _blocks, _router.PermalinkFor(current)) : null;
        var contents = request.Contents.Items.Select(c => new ContentView(c, _hooks, _blocks, _router.PermalinkFor(c))).ToList();
        await FillTermsAsync(content, contents, request, cancellationToken);
        await FillAuthorsAsync(content, contents, request, cancellationToken);
        await FillFeaturedImagesAsync(content, contents, request, cancellationToken);
        await FillCommentCountsAsync(content, contents, request, cancellationToken);
        var menus = await ResolveMenusAsync(route, cancellationToken);
        var comments = content is not null && content.CommentsOpen ? await CommentViewsAsync(request.Content!.Id, cancellationToken) : [];
        var pagination = request.IsSingular || request.Is404 ? null : new PaginationView
        {
            Page = request.Contents.Page,
            TotalPages = request.Contents.TotalPages,
            Total = request.Contents.Total,
            PageSize = request.Contents.PageSize,
            PrevUrl = request.Contents.HasPrevious ? PageUrl(route, request.Contents.Page - 1) : null,
            NextUrl = request.Contents.HasNext ? PageUrl(route, request.Contents.Page + 1) : null,
        };

        var title = _hooks.Apply(RenderHooks.Title, DocumentTitle(request, content, site.Name), request);
        var page = new PageContext
        {
            Title = title,
            Description = content?.Excerpt is { Length: > 0 } excerpt ? excerpt : site.Description,
            Canonical = baseUrl + route.Path,
            TokensCss = _theme.TokensCss,
            Stylesheets = _theme.Stylesheets,
            HeadHtml = _hooks.Apply(RenderHooks.Head, Html.Empty, request),
            FooterHtml = _hooks.Apply(RenderHooks.Footer, Html.Empty, request),
            Pagination = pagination,
            Principal = _currentUser.Principal,
            Authorizer = _authorizer,
            Menus = menus,
        };

        var context = new TemplateContext(_theme.Options.TemplateOptions) { AllowModelMembers = false };
        context.SetValue("site", siteView);
        context.SetValue("request", requestView);
        context.SetValue("theme", _theme.CreateThemeView());
        context.SetValue("user", await UserViewAsync(cancellationToken));
        context.SetValue("menus", menus.ToDictionary(static m => m.Key, static m => (object?)m.Value.ToList(), StringComparer.Ordinal));
        context.SetValue("contents", contents);
        context.SetValue("comments", comments);
        context.SetValue("pagination", pagination);
        context.SetValue("page", request.Data.ToDictionary(static kv => kv.Key, static kv => kv.Value, StringComparer.Ordinal));

        // 防伪令牌：表单放 {{ csrf_field }}，脚本用 {{ csrf_token }}（头名见 API 的 /account/csrf）
        if (http.RequestServices.GetService<IAntiforgery>() is { } antiforgery)
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            context.SetValue("csrf_token", tokens.RequestToken ?? "");
            context.SetValue("csrf_field", new Html($"<input type=\"hidden\" name=\"{tokens.FormFieldName}\" value=\"{WebUtility.HtmlEncode(tokens.RequestToken ?? "")}\">"));
        }

        // 评论表单：评论模块启用时才有地址
        var commentsEnabled = http.RequestServices.GetService<ShellBuildContext>()?.Descriptor.Plugins.Any(static p => p.Id == "netpress.comments") == true;
        context.SetValue("comment_form", new Dictionary<string, object?>(StringComparer.Ordinal) { ["enabled"] = commentsEnabled, ["action"] = "/api/v1/comments/form" });
        if (content is not null)
        {
            context.SetValue("content", content);
        }

        context.AmbientValues[PageContext.AmbientKey] = page;
        return context;
    }

    /// <summary>列表里的内容与当前内容的术语一次取完，填进视图。</summary>
    private async Task FillTermsAsync(ContentView? content, List<ContentView> contents, IRequestContext request, CancellationToken cancellationToken)
    {
        var ids = request.Contents.Items.Select(static c => c.Id).ToList();
        if (request.Content is { } current && !ids.Contains(current.Id))
        {
            ids.Add(current.Id);
        }

        if (ids.Count == 0)
        {
            return;
        }

        var byContent = await _terms.ForContentsAsync(ids, cancellationToken);
        for (var i = 0; i < contents.Count; i++)
        {
            Fill(contents[i], request.Contents.Items[i].Id);
        }

        if (content is not null && request.Content is { } own)
        {
            Fill(content, own.Id);
        }

        void Fill(ContentView view, long id)
        {
            if (!byContent.TryGetValue(id, out var byTaxonomy))
            {
                return;
            }

            foreach (var (taxonomy, terms) in byTaxonomy)
            {
                view.Terms[taxonomy] = [.. terms.Select(TermViewOf)];
            }
        }
    }

    /// <summary>列表里的内容与当前内容的作者一次取完，填进视图。</summary>
    private async Task FillAuthorsAsync(ContentView? content, List<ContentView> contents, IRequestContext request, CancellationToken cancellationToken)
    {
        var ids = request.Contents.Items.Where(static c => c.AuthorId is not null).Select(static c => c.AuthorId!.Value).ToList();
        if (request.Content?.AuthorId is { } own)
        {
            ids.Add(own);
        }

        if (ids.Count == 0)
        {
            return;
        }

        var users = await _users.ForIdsAsync([.. ids.Distinct()], cancellationToken);
        for (var i = 0; i < contents.Count; i++)
        {
            if (request.Contents.Items[i].AuthorId is { } authorId && users.TryGetValue(authorId, out var author))
            {
                contents[i].Author = AuthorViewOf(author);
            }
        }

        if (content is not null && request.Content?.AuthorId is { } current && users.TryGetValue(current, out var currentAuthor))
        {
            content.Author = AuthorViewOf(currentAuthor);
        }
    }

    /// <summary>特色图一次批量取完。</summary>
    private async Task FillFeaturedImagesAsync(ContentView? content, List<ContentView> contents, IRequestContext request, CancellationToken cancellationToken)
    {
        var ids = request.Contents.Items.Where(static c => c.FeaturedMediaId is not null).Select(static c => c.FeaturedMediaId!.Value).ToList();
        if (request.Content?.FeaturedMediaId is { } own)
        {
            ids.Add(own);
        }

        if (ids.Count == 0)
        {
            return;
        }

        var items = await _media.ForIdsAsync([.. ids.Distinct()], cancellationToken);
        for (var i = 0; i < contents.Count; i++)
        {
            if (request.Contents.Items[i].FeaturedMediaId is { } mediaId && items.TryGetValue(mediaId, out var item))
            {
                contents[i].FeaturedImage = ImageViewOf(item);
            }
        }

        if (content is not null && request.Content?.FeaturedMediaId is { } current && items.TryGetValue(current, out var currentItem))
        {
            content.FeaturedImage = ImageViewOf(currentItem);
        }
    }

    /// <summary>评论数与是否开放评论。</summary>
    private async Task FillCommentCountsAsync(ContentView? content, List<ContentView> contents, IRequestContext request, CancellationToken cancellationToken)
    {
        var ids = request.Contents.Items.Select(static c => c.Id).ToList();
        if (request.Content is { } own && !ids.Contains(own.Id))
        {
            ids.Add(own.Id);
        }

        var counts = ids.Count == 0 ? new Dictionary<long, int>() : await _comments.CountsAsync(ids, cancellationToken);
        for (var i = 0; i < contents.Count; i++)
        {
            var item = request.Contents.Items[i];
            contents[i].CommentCount = counts.GetValueOrDefault(item.Id);
            contents[i].CommentsOpen = _types.Find(item.Type)?.Supports.HasFlag(ContentFeature.Comments) == true;
        }

        if (content is not null && request.Content is { } current)
        {
            content.CommentCount = counts.GetValueOrDefault(current.Id);
            content.CommentsOpen = _types.Find(current.Type)?.Supports.HasFlag(ContentFeature.Comments) == true;
        }
    }

    private async Task<List<CommentView>> CommentViewsAsync(long contentId, CancellationToken cancellationToken)
    {
        var tree = await _comments.TreeAsync(contentId, cancellationToken);
        return [.. tree.Select(Convert)];

        static CommentView Convert(CommentNode node) => new()
        {
            Id = node.Comment.Id,
            ParentId = node.Comment.ParentId,
            AuthorName = node.Comment.AuthorName,
            IsByUser = node.Comment.UserId is not null,
            Body = new Html(node.Comment.Body),
            CreatedAt = node.Comment.CreatedAt,
            Replies = [.. node.Replies.Select(Convert)],
        };
    }

    /// <summary>主题声明的每个位置都解析一遍；当前页的项标 <c>is_current</c>。</summary>
    private async Task<Dictionary<string, IReadOnlyList<MenuItemView>>> ResolveMenusAsync(RouteValues route, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, IReadOnlyList<MenuItemView>>(StringComparer.Ordinal);
        foreach (var location in _theme.CreateThemeView().Menus.Keys)
        {
            var items = await _menus.ResolveAsync(location, cancellationToken);
            result[location] = [.. items.Select(Convert)];
        }

        return result;

        MenuItemView Convert(ResolvedMenuItem item) => new()
        {
            Id = item.Item.Id,
            Label = item.Label,
            Url = item.Url,
            Kind = item.Item.Kind,
            IsCurrent = item.Url is { } url && string.Equals(url, route.Path, StringComparison.Ordinal),
            Children = [.. item.Children.Select(Convert)],
            Fields = item.Item.Fields.ToDictionary(static f => f.Key, static f => JsonValues.ToObject(f.Value), StringComparer.Ordinal),
        };
    }

    private ImageView ImageViewOf(MediaItem item) => new()
    {
        Id = item.Id,
        Url = item.Url,
        Alt = item.Alt,
        Caption = item.Caption,
        Width = item.Width ?? 0,
        Height = item.Height ?? 0,
        MimeType = item.MimeType,
        Sizes = item.Variants.Keys.ToDictionary(static k => k, k => _media.UrlFor(item, k), StringComparer.Ordinal),
    };

    private AuthorView AuthorViewOf(User user) => new()
    {
        Id = user.Id,
        DisplayName = user.DisplayName,
        Slug = user.Slug,
        Url = _router.AuthorArchiveFor(user.Slug),
        Bio = user.Bio,
    };

    private async Task<UserView> UserViewAsync(CancellationToken cancellationToken)
    {
        var user = await _currentUser.GetUserAsync(cancellationToken);
        if (user is null)
        {
            return new UserView { IsAuthenticated = _currentUser.IsAuthenticated, Id = _currentUser.Id, UserName = _currentUser.Principal.Identity?.Name ?? "" };
        }

        return new UserView
        {
            IsAuthenticated = true,
            Id = user.Id,
            UserName = user.UserName,
            DisplayName = user.DisplayName,
            Slug = user.Slug,
            Roles = [.. user.Roles],
            Url = _router.AuthorArchiveFor(user.Slug),
        };
    }

    private TermView TermViewOf(Term term) => new()
    {
        Id = term.Id,
        Name = term.Name,
        Slug = term.Slug,
        Taxonomy = term.Taxonomy,
        Url = _router.TermArchiveFor(term.Taxonomy, term.Slug) ?? "",
        Description = term.Description,
        Count = term.Count,
        ParentId = term.ParentId,
        Fields = term.Fields.ToDictionary(static f => f.Key, static f => JsonValues.ToObject(f.Value), StringComparer.Ordinal),
    };

    private string DocumentTitle(IRequestContext request, ContentView? content, string siteName)
    {
        if (request.Is404)
        {
            return $"未找到 · {siteName}";
        }

        if (content is not null)
        {
            return $"{content.Title} · {siteName}";
        }

        return request.Route.Kind switch
        {
            RouteKind.Search => $"搜索：{request.Route.Search} · {siteName}",
            RouteKind.Archive when request.Route.Type is { } type => $"{_types.Find(type)?.Label ?? type} · {siteName}",
            RouteKind.TermArchive when request.Term is { } term => $"{term.Name} · {siteName}",
            RouteKind.AuthorArchive when request.Author is { } author => $"{author.DisplayName} · {siteName}",
            _ => siteName,
        };
    }

    private static string BodyClass(IRequestContext request)
    {
        var classes = new List<string>(4);
        if (request.Is404)
        {
            classes.Add("error404");
        }
        else if (request.Content is { } content)
        {
            classes.Add("singular");
            classes.Add("singular-" + content.Type);
        }
        else
        {
            classes.Add(request.Route.Kind switch
            {
                RouteKind.FrontPage => "home",
                RouteKind.Search => "search",
                _ => "archive",
            });
            if (request.Route.Kind == RouteKind.Archive && request.Route.Type is { } type)
            {
                classes.Add("archive-" + type);
            }

            if (request.Term is { } term)
            {
                classes.Add("taxonomy-" + term.Taxonomy);
                classes.Add("term-" + term.Slug);
            }

            if (request.Author is { } author)
            {
                classes.Add("author");
                classes.Add("author-" + author.Slug);
            }
        }

        if (request.Page > 1)
        {
            classes.Add("paged");
        }

        return string.Join(' ', classes);
    }

    private string PageUrl(RouteValues route, int page) => route.Kind switch
    {
        RouteKind.Archive when route.Type is { } type => _router.ArchiveFor(type, page) ?? "/",
        RouteKind.TermArchive when route.Taxonomy is { } taxonomy && route.Term is { } term => _router.TermArchiveFor(taxonomy, term, page) ?? "/",
        RouteKind.AuthorArchive when route.Author is { } author => _router.AuthorArchiveFor(author, page),
        RouteKind.Search => string.Create(CultureInfo.InvariantCulture, $"/search{(page > 1 ? $"/page/{page}" : "")}?q={Uri.EscapeDataString(route.Search ?? "")}"),
        _ => _router.FrontPage(page),
    };
}
