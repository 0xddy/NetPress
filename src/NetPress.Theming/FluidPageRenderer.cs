using System.Globalization;
using System.Net;
using System.Text;
using Fluid;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetPress.Assets;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Menus;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Theming.Assets;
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
    private readonly IPermalinkRouter _router;
    private readonly IContentTypeRegistry _types;
    private readonly ICurrentUser _currentUser;
    private readonly IContentAuthorizer _authorizer;
    private readonly IMenuStore _menus;
    private readonly ContentViewFactory _views;
    private readonly SiteSnapshotProvider _site;
    private readonly IOptions<SiteOptions> _siteOptions;
    private readonly IOptions<ThemingOptions> _themingOptions;
    private readonly IAssetRegistry _assets;
    private readonly AssetQueue _queue;
    private readonly IServiceProvider _services;
    private readonly IHostEnvironment? _environment;

    /// <summary>创建渲染器。</summary>
    /// <param name="theme">主题运行时。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="router">固定链接。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="currentUser">当前用户。</param>
    /// <param name="authorizer">内容授权。</param>
    /// <param name="menus">菜单存储。</param>
    /// <param name="views">内容视图工厂。</param>
    /// <param name="site">站点快照。</param>
    /// <param name="siteOptions">站点选项。</param>
    /// <param name="themingOptions">主题子系统选项（CSP 头）。</param>
    /// <param name="assets">资源注册表。</param>
    /// <param name="queue">本次请求的资源队列。</param>
    /// <param name="services">本次请求的服务作用域（标签用）。</param>
    /// <param name="environment">宿主环境（开发环境显示模板错误原因）。</param>
    public FluidPageRenderer(
        ThemeRuntime theme,
        IHooks hooks,
        IPermalinkRouter router,
        IContentTypeRegistry types,
        ICurrentUser currentUser,
        IContentAuthorizer authorizer,
        IMenuStore menus,
        ContentViewFactory views,
        SiteSnapshotProvider site,
        IOptions<SiteOptions> siteOptions,
        IOptions<ThemingOptions> themingOptions,
        IAssetRegistry assets,
        AssetQueue queue,
        IServiceProvider services,
        IHostEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(authorizer);
        ArgumentNullException.ThrowIfNull(menus);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(siteOptions);
        ArgumentNullException.ThrowIfNull(themingOptions);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(services);
        _theme = theme;
        _hooks = hooks;
        _router = router;
        _types = types;
        _currentUser = currentUser;
        _authorizer = authorizer;
        _menus = menus;
        _views = views;
        _site = site;
        _siteOptions = siteOptions;
        _themingOptions = themingOptions;
        _assets = assets;
        _queue = queue;
        _services = services;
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
        if (_themingOptions.Value.ContentSecurityPolicy is { Length: > 0 } policy)
        {
            http.Response.Headers.ContentSecurityPolicy = policy.Replace("{nonce}", _queue.Nonce, StringComparison.Ordinal);
        }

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

        public bool IsPostsPage => false;

        public bool IsSearch => false;

        public bool Is404 => false;

        public int Page => 1;

        public IReadOnlyDictionary<string, object?> Data => data;

        public bool IsSingularOf(string type) => false;

        public bool IsArchiveOf(string type) => false;

        public bool IsTermArchiveOf(string taxonomy) => false;
    }

    /// <summary>「隐私」设置里选的页面已发布才给地址（页脚的「隐私政策」链接）。</summary>
    private static async Task<string?> PrivacyPolicyUrlAsync(HttpContext http, CancellationToken cancellationToken)
    {
        if (http.RequestServices.GetService<ISiteOptions>() is not { } options || http.RequestServices.GetService<IContentStore>() is not { } contents || http.RequestServices.GetService<IPermalinkRouter>() is not { } router)
        {
            return null;
        }

        var privacy = await options.PrivacyAsync(cancellationToken);
        if (privacy.PolicyPageId is not { } id || await contents.GetAsync(id, cancellationToken) is not { } page || !page.IsPublished)
        {
            return null;
        }

        return router.PermalinkFor(page);
    }

    private async Task<TemplateContext> CreateContextAsync(HttpContext http, IRequestContext request, CancellationToken cancellationToken)
    {
        var site = _site.Current;
        var baseUrl = _siteOptions.Value.UrlFromRequest && http.Request.Host.HasValue
            ? $"{http.Request.Scheme}://{http.Request.Host.Value}"
            : site.PrimaryUrl;

        var siteView = new SiteView { Name = site.Name, Description = site.Description, Url = baseUrl, Locale = site.Locale, TimeZone = site.TimeZone, PrivacyPolicyUrl = await PrivacyPolicyUrlAsync(http, cancellationToken) };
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
            IsPostsPage = request.IsPostsPage,
            IsSearch = request.IsSearch,
            Is404 = request.Is404,
            ContentType = request.Content?.Type ?? route.Type,
            Slug = request.Content?.Slug,
            Search = route.Search,
            Taxonomy = request.Term?.Taxonomy ?? route.Taxonomy,
            Term = request.Term is { } currentTerm ? _views.TermViewOf(currentTerm) : null,
            Author = request.Author is { } currentAuthor ? _views.AuthorViewOf(currentAuthor) : null,
            BodyClass = bodyClass,
        };

        var contents = await _views.CreateAsync(request.Contents.Items, cancellationToken);
        ContentView? content = null;
        if (request.Content is { } current)
        {
            content = contents.Find(v => v.Id == current.Id) ?? (await _views.CreateAsync([current], cancellationToken))[0];
        }

        var menus = await ResolveMenusAsync(route, cancellationToken);
        // 评论：关了评论也照样显示已有的评论（同 WordPress），只是不出表单
        var comments = content is not null
            ? await _views.CommentsAsync(request.Content!.Id, route.Path, QueryInt(http, "cpage"), QueryLong(http, "replytocom"), cancellationToken)
            : CommentsView.Empty;
        var pagination = request.IsSingular || request.Is404 ? null : new PaginationView
        {
            Page = request.Contents.Page,
            TotalPages = request.Contents.TotalPages,
            Total = request.Contents.Total,
            PageSize = request.Contents.PageSize,
            PrevUrl = request.Contents.HasPrevious ? PageUrl(route, request.Contents.Page - 1) : null,
            NextUrl = request.Contents.HasNext ? PageUrl(route, request.Contents.Page + 1) : null,
        };

        Html? csrfField = null;
        string? csrfToken = null;
        if (http.RequestServices.GetService<IAntiforgery>() is { } antiforgery)
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            csrfToken = tokens.RequestToken ?? "";
            csrfField = new Html($"<input type=\"hidden\" name=\"{tokens.FormFieldName}\" value=\"{WebUtility.HtmlEncode(csrfToken)}\">");
        }

        var title = _hooks.Apply(RenderHooks.Title, DocumentTitle(request, content, site.Name), request);

        // 资源排队：插件按页面类型决定排哪些（相当于 wp_enqueue_scripts）；模板里还能 {% asset %}
        var pageAssets = new PageAssets(_assets, _queue);
        await _hooks.DoAsync(AssetHooks.Enqueue, new AssetEnqueueArgs(_queue, request), cancellationToken);
        var headHtml = await _hooks.ApplyAsync(RenderHooks.Head, Html.Empty, request, cancellationToken);
        var footerHtml = await _hooks.ApplyAsync(RenderHooks.Footer, Html.Empty, request, cancellationToken);
        var page = new PageContext
        {
            CsrfField = csrfField,
            Title = title,
            Description = content?.Excerpt is { Length: > 0 } excerpt ? excerpt : site.Description,
            Canonical = baseUrl + route.Path,
            TokensCss = _theme.TokensCss,
            Assets = pageAssets,
            StylesHref = _theme.StylesHash is { } hash ? ServiceCollectionExtensions.ThemeStylesPipeline.PathFor(hash) : null,
            HeadHtml = headHtml,
            FooterHtml = footerHtml,
            Pagination = pagination,
            Principal = _currentUser.Principal,
            Authorizer = _authorizer,
            Menus = menus,
            Services = _services,
            Request = request,
            CancellationToken = cancellationToken,
        };

        var context = new TemplateContext(_theme.Options.TemplateOptions) { AllowModelMembers = false };
        context.SetValue("site", siteView);
        context.SetValue("request", requestView);
        context.SetValue("theme", _theme.CreateThemeView());
        context.SetValue("csp_nonce", pageAssets.Nonce);
        context.SetValue("user", await UserViewAsync(cancellationToken));
        context.SetValue("menus", menus.ToDictionary(static m => m.Key, static m => (object?)m.Value.ToList(), StringComparer.Ordinal));
        context.SetValue("contents", contents);
        context.SetValue("comments", comments.Items);
        context.SetValue("comment_pagination", comments.Pagination);
        context.SetValue("show_avatars", comments.ShowAvatars);
        context.SetValue("pagination", pagination);
        context.SetValue("page", request.Data.ToDictionary(static kv => kv.Key, static kv => kv.Value, StringComparer.Ordinal));

        // 防伪令牌：表单放 {{ csrf_field }} 或 {% csrf %}，脚本用 {{ csrf_token }}（头名见 API 的 /account/csrf）
        if (csrfField is not null)
        {
            context.SetValue("csrf_token", csrfToken ?? "");
            context.SetValue("csrf_field", csrfField);
        }

        // 评论表单：评论模块启用时才有地址；「讨论」设置决定要不要登录、名字邮箱是否必填、回复的是哪条
        var commentsEnabled = http.RequestServices.GetService<ShellBuildContext>()?.Descriptor.Plugins.Any(static p => p.Id == "netpress.comments") == true;
        context.SetValue("comment_form", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["enabled"] = commentsEnabled,
            ["action"] = "/api/v1/comments/form",
            ["open"] = content?.CommentsOpen == true,
            ["require_login"] = comments.RequireLogin,
            ["require_name_email"] = comments.RequireNameEmail,
            ["login_url"] = "/account/login?returnUrl=" + Uri.EscapeDataString(route.Path),
            ["moderation"] = http.Request.Query.ContainsKey("unapproved"),
            ["parent_id"] = comments.ReplyTo?.Id,
            ["reply_to"] = comments.ReplyTo?.AuthorName,
            ["cancel_url"] = comments.CancelReplyUrl,
        });
        if (content is not null)
        {
            context.SetValue("content", content);
        }

        context.AmbientValues[PageContext.AmbientKey] = page;
        return context;
    }

    /// <summary>查询串里的页码之类的正整数；没给或不合法为 1。</summary>
    private static int QueryInt(HttpContext http, string key) =>
        int.TryParse(http.Request.Query[key].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : 1;

    /// <summary>查询串里的 ID；没给或不合法为 <see langword="null"/>。</summary>
    private static long? QueryLong(HttpContext http, string key) =>
        long.TryParse(http.Request.Query[key].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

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
        RouteKind.Archive when route.PostsPage && route.Slug is { } postsSlug => page <= 1 ? "/" + postsSlug : string.Create(CultureInfo.InvariantCulture, $"/{postsSlug}/page/{page}"),   // 「阅读」设置的文章页
        RouteKind.Archive when route.Type is { } type => _router.ArchiveFor(type, page) ?? "/",
        RouteKind.TermArchive when route.Taxonomy is { } taxonomy && route.Term is { } term => _router.TermArchiveFor(taxonomy, term, page) ?? "/",
        RouteKind.AuthorArchive when route.Author is { } author => _router.AuthorArchiveFor(author, page),
        RouteKind.Search => string.Create(CultureInfo.InvariantCulture, $"/search{(page > 1 ? $"/page/{page}" : "")}?q={Uri.EscapeDataString(route.Search ?? "")}"),
        _ => _router.FrontPage(page),
    };
}
