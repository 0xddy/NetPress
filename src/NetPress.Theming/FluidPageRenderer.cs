using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Fluid;
using Fluid.Values;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Kernel.Http;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Media;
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
public sealed partial class FluidPageRenderer : IPageRenderer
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
        var is404 = statusCode == StatusCodes.Status404NotFound || string.Equals(template, "404", StringComparison.Ordinal);
        return RenderCoreAsync(http, new CustomRequest(http.Request.Path.Value ?? "/", template, data, is404), statusCode, cancellationToken);
    }

    /// <inheritdoc />
    public Task RenderCustomPageAsync(HttpContext http, string template, IReadOnlyDictionary<string, object?> data, PageRenderOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);
        var is404 = options.StatusCode == StatusCodes.Status404NotFound || string.Equals(template, "404", StringComparison.Ordinal);
        var cacheable = options.Cacheable && !is404 && options.StatusCode == StatusCodes.Status200OK;
        return RenderCoreAsync(http, new CustomRequest(http.Request.Path.Value ?? "/", template, data, is404, cacheable, options.CacheTags), options.StatusCode, cancellationToken);
    }

    private async Task RenderCoreAsync(HttpContext http, IRequestContext request, int statusCode, CancellationToken cancellationToken)
    {
        string html;
        PageContext? page = null;
        var preview = http.Features.Get<ITemplatePreviewFeature>();
        var editorCanvas = http.Features.Get<IContentEditorCanvasFeature>();
        if (request is CustomRequest && preview is not null &&
            !string.Equals(request.Route.Template, Path.GetFileNameWithoutExtension(preview.TemplatePath), StringComparison.Ordinal))
        {
            preview = null;
        }
        var staticPreview = preview is not null || editorCanvas is not null
            || ThemeRuntime.HasFragmentStylePreview(http)
            || http.Features.Get<NetPress.Sites.SiteInfo>() is not null;
        var customCacheable = request is CustomRequest { Cacheable: true };
        var documentCache = http.Features.Get<IPageCacheFeature>();
        if (request is CustomRequest customRequest && customRequest.Cacheable && documentCache is not null)
        {
            foreach (var cacheTag in customRequest.CacheTags)
            {
                if (!string.IsNullOrWhiteSpace(cacheTag))
                    documentCache.AddTag(cacheTag);
            }
        }
        var publicDocument = !staticPreview && (request is not CustomRequest || customCacheable)
            && statusCode == StatusCodes.Status200OK
            && (customCacheable || request.Data.Count == 0) && (request.Content is null or { IsPublished: true, IsProtected: false })
            && (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
            && !http.User.Identities.Any(static i => i.IsAuthenticated)
            && !http.Request.Headers.ContainsKey(HeaderNames.Authorization) && !http.Request.Headers.ContainsKey(HeaderNames.Cookie)
            && !http.Request.Query.ContainsKey("preview") && !http.Request.Query.ContainsKey("password");
        var cache = !staticPreview && (request is not CustomRequest || customCacheable) && statusCode == StatusCodes.Status200OK
            ? documentCache as PublicPageCacheRequest : null;
        var cacheFragments = !staticPreview
            && request is not CustomRequest && statusCode == StatusCodes.Status200OK && PublicReadCache.AllowsRequest(http)
            && (request.Content is null or { IsPublished: true, IsProtected: false })
            && !http.Request.Query.ContainsKey("preview") && !http.Request.Query.ContainsKey("password");
        try
        {
            if (cache is not null && await cache.ReadAsync(http, request, _queue.Nonce, cancellationToken) is { } cached)
            {
                html = cached;
            }
            else
            {
                var policyId = http.RequestServices.GetService<ISiteOptions>() is { } options
                    ? (await options.PrivacyAsync(cancellationToken)).PolicyPageId : null;
                var privacyPolicy = request.Content is { Type: "page" } current && current.Id == policyId;
                var (context, content) = await CreateContextAsync(http, request, preview?.UseExamples == true, policyId, privacyPolicy,
                    cacheFragments, documentCache, cancellationToken);
                using var writer = new StringWriter(CultureInfo.InvariantCulture);
                page = (PageContext)context.AmbientValues[PageContext.AmbientKey];
                var pageAssets = page.Assets;
                pageAssets.DeferOutput();
                if (staticPreview)
                {
                    pageAssets.OmitScripts();
                }
                if (editorCanvas is { ContentOnly: true } && content is not null)
                {
                    await RenderEditorDocumentAsync(http, writer, page, content);
                }
                else
                {
                    var template = preview?.TemplatePath ?? _theme.Resolver.Resolve(request, _hooks, privacyPolicy);
                    await _theme.RenderPageTemplateAsync(writer, template, context, cancellationToken);
                }
                if (publicDocument)
                    await pageAssets.PrepareLinksAsync(http, cancellationToken);
                html = pageAssets.CompleteOutput(MainContentLink.Bind(writer.ToString()));
                if (staticPreview && html.Contains("autofocus", StringComparison.OrdinalIgnoreCase))
                {
                    html = PreviewAutofocusRegex().Replace(html, "$1");
                }
                if (publicDocument && PublicReadCache.AllowsResponse(http.Response))
                {
                    foreach (var transform in http.RequestServices.GetServices<IPublicDocumentTransform>())
                        html = await transform.TransformAsync(http, html, cancellationToken) ?? html;
                }
                cache?.Stage(http, request, _queue.Nonce, html);
                cache?.ApplyEarlyHints(http);
            }
        }
        catch (Exception ex) when (ex is ParseException or System.Text.Json.JsonException or InvalidOperationException or FileNotFoundException or FluidException)
        {
            _theme.LogTemplateError(request.Route.Path, ex);
            http.Response.StatusCode = StatusCodes.Status500InternalServerError;
            http.Response.ContentType = "text/html; charset=utf-8";
            var translator = _services.GetService<IStringLocalizer>() ?? I18n.Source;
            var lang = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(_site.Current.Locale) ? "zh-CN" : _site.Current.Locale);
            var errorTitle = System.Net.WebUtility.HtmlEncode(translator["Theming.TemplateErrorTitle"]);
            var errorMessage = System.Net.WebUtility.HtmlEncode(translator["Theming.TemplateErrorMessage"]);
            var detail = _environment?.IsDevelopment() == true ? $"<pre>{System.Net.WebUtility.HtmlEncode(ex.Message)}</pre>" : "";
            await http.Response.WriteAsync($"<!doctype html><html lang=\"{lang}\"><head><meta charset=\"utf-8\"><title>{errorTitle}</title></head><body><h1>{errorTitle}</h1><p>{errorMessage}</p>{detail}</body></html>", cancellationToken);
            return;
        }

        http.Response.StatusCode = preview is not null && statusCode == StatusCodes.Status404NotFound
            ? StatusCodes.Status200OK
            : statusCode;
        http.Response.ContentType = "text/html; charset=utf-8";
        if (_themingOptions.Value.ContentSecurityPolicy is { Length: > 0 } policy)
        {
            http.Response.Headers.ContentSecurityPolicy = policy.Replace("{nonce}", _queue.Nonce, StringComparison.Ordinal);
        }

        if (page is not null && !http.Response.HasStarted)
            await page.PublishFragmentsAsync();

        var delivery = publicDocument ? await PublicResponseDelivery.SelectAsync(http, PublicResponseKind.Document, cancellationToken) : null;
        cache?.CaptureDelivery(_themingOptions.Value.ContentSecurityPolicy, _queue.Nonce, delivery);
        if (delivery is null)
        {
            await http.Response.WriteAsync(html, Encoding.UTF8, cancellationToken);
            return;
        }

        var body = Encoding.UTF8.GetBytes(html);
        var tag = delivery is { MaxAge: not null, ETag: true }
            ? new EntityTagHeaderValue("\"" + Convert.ToHexStringLower(SHA256.HashData(body)) + "\"", isWeak: true)
            : null;
        var result = Results.File(body, http.Response.ContentType, entityTag: tag);
        await PublicResponseDelivery.ExecuteAsync(http, delivery, result.ExecuteAsync, variesByIdentity: true);
    }

    private async Task RenderEditorDocumentAsync(HttpContext http, TextWriter writer, PageContext page, ContentView content)
    {
        var title = content.Model.Title;
        var untitled = string.IsNullOrWhiteSpace(title);
        if (untitled)
            title = (http.RequestServices.GetService<IStringLocalizer>() ?? I18n.Source)["CodeEditor.AddTitle"].Value;
        var escapedTitle = WebUtility.HtmlEncode(title);
        var locale = WebUtility.HtmlEncode(_site.Current.Locale);
        var body = await content.BodyAsync(page, editorDocument: true);
        writer.Write($$"""
            <!doctype html><html lang="{{locale}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{{escapedTitle}}</title><link rel="stylesheet" href="{{EditorStylesPipeline.RoutePath}}">
            <style nonce="{{page.Assets.Nonce}}">
            body.npe-canvas { margin: 0; padding: 0; }
            .np-editor-document { padding: 4rem var(--npe-root-padding, 24px) 2rem; }
            .np-editor-document > h1 { margin: 0 auto 1.5rem; max-width: var(--np-layout-content, 720px); overflow-wrap: anywhere; }
            .np-editor-document > h1[data-placeholder] { opacity: .5; }
            </style>
            """);
        page.Assets.WriteHead(writer);
        writer.Write($"""
            </head><body class="npe-canvas singular"><main class="np-editor-document">
            <h1{(untitled ? " data-placeholder" : "")}>{escapedTitle}</h1>
            <div class="np-post-content is-layout-constrained">{body.Value}</div></main></body></html>
            """);
    }

    /// <summary>端点自己渲染的页面的请求上下文：没有主查询，只有模板名与数据。</summary>
    internal sealed class CustomRequest(string path, string template, IReadOnlyDictionary<string, object?> data, bool is404 = false, bool cacheable = false, IReadOnlyList<string>? cacheTags = null) : IRequestContext
    {
        internal bool Cacheable => cacheable;

        internal IReadOnlyList<string> CacheTags => cacheTags ?? [];

        public RouteValues Route { get; } = new() { Kind = RouteKind.Custom, Path = path, Template = template };

        public ContentPage Contents => ContentPage.Empty;

        public Content? Content => null;

        public Term? Term => null;

        public User? Author => null;

        public DateArchive? Date => null;

        public MediaItem? Attachment => null;

        public bool IsSingular => false;

        public bool IsArchive => false;

        public bool IsTermArchive => false;

        public bool IsAuthorArchive => false;

        public bool IsDateArchive => false;

        public bool IsAttachment => false;

        public bool IsFrontPage => false;

        public bool IsPostsPage => false;

        public bool IsSearch => false;

        public bool Is404 => is404;

        public int Page => 1;

        public IReadOnlyDictionary<string, object?> Data => data;

        public bool IsSingularOf(string type) => false;

        public bool IsArchiveOf(string type) => false;

        public bool IsTermArchiveOf(string taxonomy) => false;
    }

    /// <summary>「隐私」设置里选的页面已发布才给地址（页脚的「隐私政策」链接）。</summary>
    private static async Task<string?> PrivacyPolicyUrlAsync(HttpContext http, long? policyId, CancellationToken cancellationToken)
    {
        if (policyId is not { } id || http.RequestServices.GetService<IContentStore>() is not { } contents ||
            http.RequestServices.GetService<IPermalinkRouter>() is not { } router ||
            await contents.GetAsync(id, cancellationToken) is not { IsPublished: true, Type: "page" } page)
        {
            return null;
        }

        return router.PermalinkFor(page);
    }

    /// <summary>为各设备选最小的足尺寸派生文件，附件较小时回退到原件。</summary>
    private static Html SiteIconLinks(IMediaLibrary library, MediaItem image)
    {
        string Url(int size)
        {
            foreach (var variant in image.Variants.Where(v => v.Value.Width >= size && v.Value.Height >= size)
                .OrderBy(v => (long)v.Value.Width * v.Value.Height))
            {
                var candidate = library.UrlFor(image, variant.Key);
                if (Blocks.InlineImage.IsSafeSource(candidate))
                    return Html.Escape(candidate);
            }
            return Html.Escape(image.Url);
        }
        return new Html($"<link rel=\"icon\" href=\"{Url(32)}\" sizes=\"32x32\">\n" +
            $"<link rel=\"icon\" href=\"{Url(192)}\" sizes=\"192x192\">\n" +
            $"<link rel=\"apple-touch-icon\" href=\"{Url(180)}\">\n" +
            $"<meta name=\"msapplication-TileImage\" content=\"{Url(270)}\">\n");
    }

    private async Task<(TemplateContext Context, ContentView? Content)> CreateContextAsync(HttpContext http, IRequestContext request, bool useTemplateExamples,
        long? policyId, bool privacyPolicy, bool cacheFragments, IPageCacheFeature? documentCache, CancellationToken cancellationToken)
    {
        var site = _site.Current;
        if (http.Features.Get<NetPress.Sites.SiteInfo>() is { } identity)
            site = site with { Name = identity.Name, Description = identity.Description, LogoId = identity.LogoId, IconId = identity.IconId };
        var baseUrl = site.UrlFromRequest && http.Request.Host.HasValue && !string.IsNullOrWhiteSpace(http.Request.Scheme)
            ? $"{http.Request.Scheme}://{http.Request.Host.Value}"
            : site.PrimaryUrl;

        ImageView? logo = null;
        ImageView? icon = null;
        var iconLinks = Html.Empty;
        if ((site.LogoId.HasValue || site.IconId.HasValue) && http.RequestServices.GetService<IMediaLibrary>() is { } media)
        {
            var ids = new[] { site.LogoId, site.IconId }.OfType<long>().Distinct().ToArray();
            var images = await media.ForIdsAsync(ids, cancellationToken);
            if (images.GetValueOrDefault(site.LogoId ?? 0) is { IsImage: true } logoImage && Blocks.InlineImage.IsSafeSource(logoImage.Url))
                logo = _views.ImageViewOf(logoImage);
            if (images.GetValueOrDefault(site.IconId ?? 0) is { IsImage: true } iconImage && Blocks.InlineImage.IsSafeSource(iconImage.Url))
            {
                icon = _views.ImageViewOf(iconImage);
                iconLinks = SiteIconLinks(media, iconImage);
            }
        }
        var siteView = new SiteView
        {
            Name = site.Name,
            Description = site.Description,
            Url = baseUrl,
            Locale = site.Locale,
            TimeZone = site.TimeZone,
            Logo = logo,
            Icon = icon,
            PrivacyPolicyUrl = await PrivacyPolicyUrlAsync(http, policyId, cancellationToken),
        };
        var route = request.Route;
        var bodyClass = _hooks.Apply(RenderHooks.BodyClass, BodyClass(request, privacyPolicy), request);
        var requestView = new RequestView
        {
            Url = route.Path + http.Request.QueryString.Value,
            Path = route.Path,
            Page = request.Page,
            IsSingular = request.IsSingular,
            IsArchive = request.IsArchive,
            IsTermArchive = request.IsTermArchive,
            IsAuthorArchive = request.IsAuthorArchive,
            IsDateArchive = request.IsDateArchive,
            IsAttachment = request.IsAttachment,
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
            Date = request.Date is { } currentDate ? DateViewOf(currentDate, site.Locale) : null,
            BodyClass = bodyClass,
        };

        Action<string>? addCacheTag = documentCache is null ? null : documentCache.AddTag;
        var contents = await _views.CreateAsync(request.Contents.Items, addCacheTag, cancellationToken);
        ContentView? content = null;
        if (request.Content is { } current)
        {
            content = contents.Find(v => v.Id == current.Id) ?? (await _views.CreateAsync([current], addCacheTag, cancellationToken))[0];
        }

        var menus = await ResolveMenusAsync(request, siteView.PrivacyPolicyUrl, cancellationToken);
        // 评论：关了评论也照样显示已有的评论（同 WordPress），只是不出表单
        var commentPath = request.Content is { } owner ? _router.PermalinkFor(owner) ?? route.Path : route.Path;
        if (request.Content is { } commentOwner && http.RequestServices.GetService<ICommentPendingAccess>() is { } pendingAccess)
            commentPath = pendingAccess.Preserve(commentPath, commentOwner.Id);
        var comments = content is { Protected: false }
            ? await _views.CommentsAsync(request.Content!.Id, commentPath, QueryInt(http, "cpage"), QueryLong(http, "replytocom"), cancellationToken)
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

        // 普通浏览页不应因建模板上下文就写访客 cookie。表单、标签和变量首次使用时才取同一组令牌。
        var antiforgery = http.RequestServices.GetService<IAntiforgery>();
        var tokens = antiforgery is null ? null : new Lazy<AntiforgeryTokenSet>(() => antiforgery.GetAndStoreTokens(http));
        var csrfField = tokens is null ? null : new Lazy<Html>(() => new Html(
            $"<input type=\"hidden\" name=\"{tokens.Value.FormFieldName}\" value=\"{WebUtility.HtmlEncode(tokens.Value.RequestToken)}\">"));

        var isLocked = content is { Protected: true };
        var defaultTitle = DocumentTitle(request, content, site.Name);
        var title = NormalizeMetadataText(_hooks.Apply(RenderHooks.Title, defaultTitle, request)) ?? defaultTitle;
        var canonicalPath = CanonicalPath(request);
        var canonicalBase = baseUrl.TrimEnd('/');
        var metadata = new PageMetadata(
            title,
            DefaultDescription(request, content, site.Description),
            canonicalBase + (canonicalPath.StartsWith('/') ? canonicalPath : "/" + canonicalPath),
            Html.Empty);
        metadata = NormalizeMetadata(
            await _hooks.ApplyAsync(RenderHooks.MetadataDefaults, metadata, request, cancellationToken),
            isLocked,
            defaultTitle);
        var renderedMetadata = await _hooks.TakeoverAsync(RenderHooks.Metadata, new PageMetadataArgs(request, metadata), cancellationToken);
        if (renderedMetadata is { Handled: true, Value: { } replacement })
            metadata = NormalizeMetadata(replacement, isLocked, defaultTitle);

        // 资源排队：插件按页面类型决定排哪些（相当于 wp_enqueue_scripts）；模板里还能 {% asset %}
        var pageAssets = new PageAssets(_assets, _queue);
        await _hooks.DoAsync(AssetHooks.Enqueue, new AssetEnqueueArgs(_queue, request), cancellationToken);
        var headHtml = await _hooks.ApplyAsync(RenderHooks.Head, new Html(iconLinks.Value + metadata.Extra.Value), request, cancellationToken);
        var footerHtml = await _hooks.ApplyAsync(RenderHooks.Footer, Html.Empty, request, cancellationToken);
        var page = new PageContext
        {
            UseTemplateExamples = useTemplateExamples,
            DeferredCsrfField = csrfField,
            ReadCreatedCsrfToken = tokens is null ? null : () => tokens.IsValueCreated ? tokens.Value.RequestToken : null,
            CacheFragments = cacheFragments,
            DocumentCache = documentCache,
            Title = metadata.Title,
            Description = metadata.Description,
            Canonical = metadata.Canonical,
            TokensCss = _theme.TokensCss,
            Assets = pageAssets,
            StylesHref = _theme.StylesHash is { } hash ? ServiceCollectionExtensions.ThemeStylesPipeline.PathFor(hash) : null,
            PreviewStylesCss = _theme.PreviewStylesCss,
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
        context.SetValue("csp_nonce", new FactoryValue(() =>
        {
            page.MarkFragmentEffect();
            return StringValue.Create(pageAssets.Nonce);
        }));
        context.SetValue("user", await UserViewAsync(cancellationToken));
        context.SetValue("menus", menus.ToDictionary(static m => m.Key, static m => (object?)m.Value.ToList(), StringComparer.Ordinal));
        context.SetValue("contents", contents);
        context.SetValue("comments", comments.Items);
        context.SetValue("comment_pagination", comments.Pagination);
        context.SetValue("show_avatars", comments.ShowAvatars);
        context.SetValue("pagination", pagination);
        context.SetValue("page", request.Data.ToDictionary(static kv => kv.Key, static kv => kv.Value, StringComparer.Ordinal));

        // 防伪令牌：表单放 {{ csrf_field }} 或 {% csrf %}，脚本用 {{ csrf_token }}（头名见 API 的 /account/csrf）
        if (csrfField is not null && tokens is not null)
        {
            context.SetValue("csrf_token", new FactoryValue(() =>
            {
                page.MarkFragmentEffect();
                return StringValue.Create(tokens.Value.RequestToken ?? "");
            }));
            context.SetValue("csrf_field", new FactoryValue(() => StringValue.Create(page.CsrfField?.Value ?? "", encode: false)));
        }

        // 评论表单：评论模块启用时才有地址；「讨论」设置决定要不要登录、名字邮箱是否必填、回复的是哪条
        var commentsEnabled = http.RequestServices.GetService<ShellBuildContext>()?.Descriptor.Plugins.Any(static p => p.Id == "netpress.comments") == true;
        var commentForm = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["enabled"] = commentsEnabled,
            ["content_id"] = content?.Id,
            ["action"] = "/api/v1/comments/form",
            ["open"] = content is { Protected: false, CommentsOpen: true },
            ["require_login"] = comments.RequireLogin,
            ["require_name_email"] = comments.RequireNameEmail,
            ["login_url"] = "/account/login?returnUrl=" + Uri.EscapeDataString(CommentLinks.PageFor(commentPath, QueryInt(http, "cpage"), "")),
            ["parent_id"] = comments.ReplyTo?.Id,
            ["reply_to"] = comments.ReplyTo?.AuthorName,
            ["cancel_url"] = comments.CancelReplyUrl ?? CommentLinks.PageFor(commentPath, QueryInt(http, "cpage")),
            ["return_url"] = CommentLinks.PageFor(commentPath, QueryInt(http, "cpage"), ""),
        };
        if (commentsEnabled && content?.CommentsOpen == true)
        {
            var discussion = _services.GetService<ISiteOptions>() is { } settings ? await settings.DiscussionAsync(cancellationToken) : new DiscussionSettings();
            if (content.Protected == false && comments.Items.Any(static item => item.CanReply))
                _services.GetService<CommentReplyAssets>()?.Enqueue();
            await CommentFormIdentity.PopulateAsync(commentForm, http, discussion, cancellationToken);
        }
        context.SetValue("comment_form", commentForm);
        if (content is not null)
        {
            context.SetValue("content", content);
        }

        context.AmbientValues[PageContext.AmbientKey] = page;
        return (context, content);
    }

    /// <summary>查询串里的评论页码；没给或不合法为 0，交给讨论默认页设置。</summary>
    private static int QueryInt(HttpContext http, string key) =>
        int.TryParse(http.Request.Query[key].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : 0;

    /// <summary>查询串里的 ID；没给或不合法为 <see langword="null"/>。</summary>
    private static long? QueryLong(HttpContext http, string key) =>
        long.TryParse(http.Request.Query[key].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    /// <summary>
    /// 主题声明的每个位置都解析一遍（照 WordPress <c>_wp_menu_item_classes_by_context</c>）：当前页的项标 <c>is_current</c>，
    /// 自下而上算出 <c>is_current_parent</c>（直接子项是当前页）与 <c>is_current_ancestor</c>（子孙里有当前页）；
    /// 指向静态首页或站点首页的标 <c>is_home</c>，指向隐私政策页的标 <c>is_privacy_policy</c>；
    /// 术语项再按 <see cref="MenuTermContextAsync"/> 标 <c>is_current_parent</c>、<c>current_object_parent</c>、<c>current_object_ancestor</c>。
    /// </summary>
    private async Task<Dictionary<string, IReadOnlyList<MenuItemView>>> ResolveMenusAsync(IRequestContext request, string? privacyPolicyUrl, CancellationToken cancellationToken)
    {
        var route = request.Route;
        var resolved = new Dictionary<string, IReadOnlyList<ResolvedMenuItem>>(StringComparer.Ordinal);
        foreach (var location in _theme.CreateThemeView().Menus.Keys)
        {
            resolved[location] = await _menus.ResolveAsync(location, cancellationToken);
        }

        // 静态首页（「阅读」设置）只在有菜单项时才读
        long? frontPageId = null;
        if (resolved.Values.Any(static items => items.Count > 0) && _services.GetService<ISiteOptions>() is { } options)
        {
            var reading = await options.ReadingAsync(cancellationToken);
            frontPageId = reading.FrontPage == FrontPageMode.Page ? reading.FrontPageId : null;
        }

        // 术语语境只在菜单里有术语项时才算
        var terms = resolved.Values.Any(static items => HasTermItem(items)) ? await MenuTermContextAsync(request, cancellationToken) : null;
        var home = _site.Current.PrimaryUrl.TrimEnd('/');
        var requestBase = _site.Current.UrlFromRequest
            && _services.GetService<IHttpContextAccessor>()?.HttpContext is { Request: { Host.HasValue: true, Scheme: { Length: > 0 } scheme } req }
            ? $"{scheme}://{req.Host.Value}"
            : null;
        var result = new Dictionary<string, IReadOnlyList<MenuItemView>>(StringComparer.Ordinal);
        foreach (var (location, items) in resolved)
        {
            result[location] = [.. items.Select(Convert)];
        }

        return result;

        MenuItemView Convert(ResolvedMenuItem item)
        {
            var children = item.Children.Select(Convert).ToList();
            var kind = item.Item.Kind;
            var isHome = kind switch
            {
                MenuItemKinds.Content => frontPageId is { } front && item.Item.TargetId == front,
                MenuItemKinds.Url => item.Url is { } link && (link.TrimEnd('/').Length == 0
                    || (home.Length > 0 && string.Equals(link.TrimEnd('/'), home, StringComparison.OrdinalIgnoreCase))
                    || (requestBase is not null && string.Equals(link.TrimEnd('/'), requestBase, StringComparison.OrdinalIgnoreCase))),
                _ => false,
            };

            // 术语项：所属分类法下是单篇挂着的术语 → 父项；是这些术语（或当前归档术语）的祖先 → 祖先（当前归档术语自己除外）
            var termParent = false;
            var termAncestor = false;
            if (terms is not null && kind == MenuItemKinds.Term && item.Item.TargetId is { } termId && item.ObjectName is { } taxonomy)
            {
                termParent = terms.Parents.TryGetValue(taxonomy, out var parents) && parents.Contains(termId);
                termAncestor = terms.Ancestors.TryGetValue(taxonomy, out var ancestors) && ancestors.Contains(termId) && termId != terms.Self;
            }

            return new MenuItemView
            {
                Id = item.Item.Id,
                Label = item.Label,
                Url = item.Url,
                Kind = kind,
                Object = item.ObjectName ?? "custom",
                TitleAttribute = item.Item.TitleAttribute,
                OpenInNewTab = item.Item.OpenInNewTab,
                CssClasses = item.Item.CssClasses,
                Rel = item.Item.Rel,
                Description = item.Item.Description,
                IsCurrent = item.Url is { } url && string.Equals(url, route.Path, StringComparison.Ordinal),
                IsCurrentParent = termParent || children.Any(static c => c.IsCurrent),
                IsCurrentAncestor = children.Any(static c => c.IsCurrent || c.IsCurrentAncestor),
                CurrentObjectAncestor = termAncestor ? terms!.ObjectName : null,
                CurrentObjectParent = termParent ? terms!.ObjectName : null,
                IsHome = isHome,
                IsPrivacyPolicy = privacyPolicyUrl is not null && string.Equals(item.Url, privacyPolicyUrl, StringComparison.Ordinal),
                Children = children,
                Fields = item.Item.Fields.ToDictionary(static f => f.Key, static f => JsonValues.ToObject(f.Value), StringComparer.Ordinal),
            };
        }
    }

    private static bool HasTermItem(IEnumerable<ResolvedMenuItem> items) =>
        items.Any(static i => i.Item.Kind == MenuItemKinds.Term || HasTermItem(i.Children));

    /// <summary>
    /// 菜单术语项的语境（照 <c>_wp_menu_item_classes_by_context</c> 的 <c>$possible_object_parents</c> 与 <c>$possible_taxonomy_ancestors</c>）：
    /// 单篇不分层的内容（如文章）时，它在各分层分类法里挂着的术语是「父项」（<c>current-menu-parent</c> 与 <c>current-{类型}-parent</c>），
    /// 这些术语连同祖先术语是「祖先」（<c>current-{类型}-ancestor</c>）；分层分类法的术语归档时，当前术语的祖先术语是「祖先」
    /// （<c>current-{分类法}-ancestor</c>）。别的页面为 <see langword="null"/>。
    /// </summary>
    private async Task<MenuTermContext?> MenuTermContextAsync(IRequestContext request, CancellationToken cancellationToken)
    {
        if (_services.GetService<ITaxonomyRegistry>() is not { } taxonomies || _services.GetService<ITermStore>() is not { } store)
        {
            return null;
        }

        var parents = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        var ancestors = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        string objectName;
        long? self = null;
        if (request.IsSingular && request.Content is { } content && _types.Find(content.Type) is { } type && !type.Supports.HasFlag(ContentFeature.Hierarchy))
        {
            foreach (var (taxonomy, ids) in content.Terms)
            {
                if (ids.Count > 0 && taxonomies.Find(taxonomy) is { Hierarchical: true })
                {
                    parents[taxonomy] = [.. ids];
                    ancestors[taxonomy] = [.. ids];
                }
            }

            objectName = content.Type;
        }
        else if (request.IsTermArchive && request.Term is { } term && taxonomies.Find(term.Taxonomy) is { Hierarchical: true })
        {
            ancestors[term.Taxonomy] = [term.Id];
            self = term.Id;
            objectName = term.Taxonomy;
        }
        else
        {
            return null;
        }

        // 沿父术语一层层往上找（父术语与子术语同一分类法）；集合去重，成环也会停
        var frontier = ancestors.Values.SelectMany(static ids => ids).Distinct().ToList();
        while (frontier.Count > 0)
        {
            var next = new List<long>();
            foreach (var chunk in frontier.Chunk(TermQuery.MaxPageSize))
            {
                foreach (var found in (await store.QueryAsync(new TermQuery { Ids = chunk, PageSize = chunk.Length }, cancellationToken)).Items)
                {
                    if (found.ParentId is { } parentId && ancestors.TryGetValue(found.Taxonomy, out var set) && set.Add(parentId))
                    {
                        next.Add(parentId);
                    }
                }
            }

            frontier = next;
        }

        return new MenuTermContext(objectName, parents, ancestors, self);
    }

    /// <summary>菜单术语项的语境，见 <see cref="MenuTermContextAsync"/>。</summary>
    /// <param name="ObjectName">类名 <c>current-{x}-parent</c> / <c>current-{x}-ancestor</c> 里的 x：单篇时是内容类型名，术语归档时是分类法名。</param>
    /// <param name="Parents">分类法 → 「父项」术语 ID。</param>
    /// <param name="Ancestors">分类法 → 「祖先」术语 ID（含起点术语）。</param>
    /// <param name="Self">术语归档的当前术语（不算它自己的祖先）。</param>
    private sealed record MenuTermContext(string ObjectName, Dictionary<string, HashSet<long>> Parents, Dictionary<string, HashSet<long>> Ancestors, long? Self);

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
        var translator = _services.GetService<IStringLocalizer>() ?? I18n.Source;
        if (request.Is404)
        {
            return $"{translator["Theming.NotFoundTitle"]} · {siteName}";
        }

        if (content is not null)
        {
            return $"{content.Title} · {siteName}";
        }

        return request.Route.Kind switch
        {
            RouteKind.Search => $"{string.Format(CultureInfo.InvariantCulture, translator["Theming.SearchTitle"], request.Route.Search)} · {siteName}",
            RouteKind.Archive when request.Route.Type is { } type => $"{_types.Find(type)?.Label ?? type} · {siteName}",
            RouteKind.TermArchive when request.Term is { } term => $"{term.Name} · {siteName}",
            RouteKind.AuthorArchive when request.Author is { } author => $"{author.DisplayName} · {siteName}",
            RouteKind.DateArchive when request.Date is { } date => $"{DateLabel(date, Culture(_site.Current.Locale))} · {siteName}",
            _ => siteName,
        };
    }

    private static string? DefaultDescription(IRequestContext request, ContentView? content, string? siteDescription)
    {
        if (content is { Protected: true })
        {
            return null;
        }

        if (content is not null)
        {
            return NormalizeMetadataText(content.Excerpt) ?? NormalizeMetadataText(siteDescription);
        }

        if (request.IsTermArchive && request.Term is { } term)
        {
            return NormalizeMetadataText(term.Description) ?? NormalizeMetadataText(siteDescription);
        }

        if (request.IsAuthorArchive && request.Author is { } author)
        {
            return NormalizeMetadataText(author.Bio) ?? NormalizeMetadataText(siteDescription);
        }

        return NormalizeMetadataText(siteDescription);
    }

    private static PageMetadata NormalizeMetadata(PageMetadata metadata, bool locked, string fallbackTitle) =>
        metadata with
        {
            Title = NormalizeMetadataText(metadata.Title) ?? fallbackTitle,
            Description = locked ? null : NormalizeMetadataText(metadata.Description),
            Canonical = NormalizeMetadataText(metadata.Canonical),
        };

    private static string? NormalizeMetadataText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>日期归档的视图：标题按站点区域性（中文「2026年10月」，英文「October 2026」），地址由路由器拼。</summary>
    private DateArchiveView DateViewOf(DateArchive date, string locale)
    {
        var culture = Culture(locale);
        return new DateArchiveView
        {
            Year = date.Year,
            Month = date.Month,
            Day = date.Day,
            Label = DateLabel(date, culture),
            Url = _router.DateArchiveFor(date),
            YearUrl = _router.DateArchiveFor(new DateArchive(date.Year)),
            MonthUrl = date.Month is { } month ? _router.DateArchiveFor(new DateArchive(date.Year, month)) : null,
        };
    }

    /// <summary>日期归档的标题：日用长日期格式、月用年月格式、年只写年（中文加「年」）。</summary>
    private static string DateLabel(DateArchive date, CultureInfo culture)
    {
        if (date.IsDay)
        {
            return date.Start.ToString(culture.DateTimeFormat.LongDatePattern, culture);
        }

        if (date.IsMonth)
        {
            return date.Start.ToString(culture.DateTimeFormat.YearMonthPattern, culture);
        }

        return culture.TwoLetterISOLanguageName == "zh" ? string.Create(culture, $"{date.Year}年") : date.Year.ToString(culture);
    }

    private static CultureInfo Culture(string locale)
    {
        try
        {
            return CultureInfo.GetCultureInfo(locale);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.GetCultureInfo("zh-CN");
        }
    }

    private static string BodyClass(IRequestContext request, bool privacyPolicy)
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
            if (privacyPolicy)
                classes.Add("privacy-policy");
            if (request.IsAttachment)
            {
                classes.Add("attachment");
            }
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

            if (request.Date is { } date)
            {
                classes.Add("date");
                classes.Add(date.IsDay ? "day" : date.IsMonth ? "month" : "year");
            }
        }

        if (request.Page > 1)
        {
            classes.Add("paged");
        }

        return string.Join(' ', classes);
    }

    private string CanonicalPath(IRequestContext request)
    {
        var route = request.Route;
        if (request.Is404 || route.Kind == RouteKind.Custom)
        {
            return route.Path;
        }

        if (request.Content is { } singular)
        {
            var path = route.StaticFrontPage ? _router.FrontPage() : (_router.PermalinkFor(singular) ?? route.Path);
            return request.Page > 1
                ? Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(path, "page", request.Page.ToString(CultureInfo.InvariantCulture))
                : path;
        }

        return route.Kind switch
        {
            RouteKind.FrontPage => _router.FrontPage(request.Page),
            RouteKind.TermArchive when request.Term is { } term => _router.TermArchiveFor(term.Taxonomy, term.Slug, request.Page) ?? route.Path,
            RouteKind.AuthorArchive when request.Author is { } author => _router.AuthorArchiveFor(author.Slug, request.Page),
            RouteKind.Archive or RouteKind.DateArchive or RouteKind.Search => _router.PageFor(route, request.Page),
            _ => route.Path,
        };
    }

    private string PageUrl(RouteValues route, int page) => _router.PageFor(route, page);

    [GeneratedRegex(@"(<(?:input|textarea|select|button)\b[^>]*?)\s+autofocus(?:\s*=\s*(?:""[^""]*""|'[^']*'|[^\s""'=<>`]+))?(?=[\s/>])", RegexOptions.IgnoreCase)]
    private static partial Regex PreviewAutofocusRegex();
}
