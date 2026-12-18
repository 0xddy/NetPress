using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Kernel.Search;
using NetPress.Routing;
using NetPress.Search;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/settings/site</c>（站点设置）、<c>/api/v1/blocks</c>（区块定义、主题预设与服务端预览）、
/// <c>/api/v1/embeds</c>（地址 → 嵌入）、<c>/api/v1/search</c>（跨公开类型搜索）。
/// </summary>
public static partial class SiteEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var settings = api.MapGroup("/settings").WithTags("设置");  // i18n: ignore
        settings.MapGet("/site", GetSite).WithName("GetSiteSettings");
        settings.MapPut("/site", UpdateSiteAsync).WithName("UpdateSiteSettings").RequireCapability(Capabilities.SiteSettings);
        settings.MapPatch("/site/identity", UpdateIdentityAsync).WithName("UpdateSiteIdentity").RequireCapability(Capabilities.SiteSettings);
        settings.MapGet("/general", GetGeneralAsync).WithName("GetGeneralSettings")
            .WithSummary("常规设置：管理员邮箱、注册开关、新用户默认角色、日期与时间格式、一周开始于（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapPut("/general", UpdateGeneralAsync).WithName("UpdateGeneralSettings")
            .WithSummary("改常规设置：只改给了的字段；角色要存在，日期 / 时间格式要能用，weekStart 是 0–6（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapGet("/reading", GetReadingAsync).WithName("GetReadingSettings")
            .WithSummary("阅读设置：主页显示什么、文章页、每页篇数、对搜索引擎的可见性（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapPut("/reading", UpdateReadingAsync).WithName("UpdateReadingSettings")
            .WithSummary("改阅读设置：只改给了的字段；静态主页要选一个已发布页面，主页与文章页不能同一个（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapGet("/discussion", GetDiscussionAsync).WithName("GetDiscussionSettings")
            .WithSummary("讨论设置：评论的开关、嵌套与分页、审核与禁用关键词、通知、头像（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapPut("/discussion", UpdateDiscussionAsync).WithName("UpdateDiscussionSettings")
            .WithSummary("改讨论设置：只改给了的字段；嵌套 1–10 层、每页 1–500 条、天数与链接数不能是负的（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapGet("/media", GetMediaAsync).WithName("GetMediaSettings")
            .WithSummary("媒体设置：三档派生尺寸与上传目录的组织方式（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapPut("/media", UpdateMediaAsync).WithName("UpdateMediaSettings")
            .WithSummary("改媒体设置：只改给了的字段；尺寸是 0–10000（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapGet("/privacy", GetPrivacyAsync).WithName("GetPrivacySettings")
            .WithSummary("隐私设置：隐私政策页面（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        settings.MapPut("/privacy", UpdatePrivacyAsync).WithName("UpdatePrivacySettings")
            .WithSummary("改隐私设置：policyPageId 要是一个存在的页面，0 表示不设（要 settings:site）")  // i18n: ignore
            .RequireCapability(Capabilities.SiteSettings);
        SettingsPageEndpoints.Map(settings);

        var blocks = api.MapGroup("/blocks").WithTags("区块");  // i18n: ignore
        blocks.MapGet("/", Definitions).WithName("ListBlockDefinitions").WithSummary("全部区块定义：编辑器按它生成 schema 与控件");  // i18n: ignore
        blocks.MapGet("/palette", Palette).WithName("GetBlockPalette").WithSummary("当前主题的颜色、字号、间距预设：编辑器的对应控件按它出选项（要登录）");  // i18n: ignore
        blocks.MapGet("/page-list", PageListAsync).WithName("GetBlockPageList");
        blocks.MapPost("/render", RenderAsync).WithName("RenderBlocks").WithSummary("服务端预览：整棵树（tree）或单个区块（block + context），清洗后渲染成 HTML 与缓存标签（要登录）");  // i18n: ignore
        blocks.MapPost("/clipboard", ReadClipboardAsync).WithName("ReadBlockClipboard").WithSummary("将剪贴板的 WordPress 正文转换成可粘贴的区块树");  // i18n: ignore
        blocks.MapPost("/bindings", BindingsAsync).WithName("ListBlockBindingFields").WithSummary("当前区块可选的绑定数据源与字段（要登录，有内容上下文时要能编辑）");  // i18n: ignore

        api.MapPost("/embeds", ResolveEmbedAsync).WithTags("区块").WithName("ResolveEmbed")  // i18n: ignore
            .WithSummary("把地址解析成嵌入：本站公开文章或白名单提供者，不认识的 422（要内容编辑或上传能力）");  // i18n: ignore

        ContentEmbedEndpoints.Map(api);

        api.MapGet("/search", SearchAsync).WithTags("搜索").WithName("Search").WithSummary("跨公开类型搜索已发布内容：q、page、pageSize；suggestions=true 返回最多20条无摘要的文章链接建议，允许空词");  // i18n: ignore
    }

    private static IResult GetSite(SiteSnapshotProvider site, ISiteInfo siteInfo) =>
        Results.Ok(SiteResponse(site.Current, siteInfo));

    private static async Task<IResult> UpdateIdentityAsync(SiteIdentityRequest body, SiteStore store, SiteSnapshotProvider site, ISiteInfo siteInfo, IObjectCache cache, CancellationToken cancellationToken)
    {
        if ((body.Name is null && body.Description is null && body.LogoId is null && body.IconId is null) ||
            (body.LogoId is null) != (body.PreviousLogoId is null) || (body.IconId is null) != (body.PreviousIconId is null) ||
            body.LogoId < 0 || body.PreviousLogoId < 0 || body.IconId < 0 || body.PreviousIconId < 0 ||
            (body.Name is null) != (body.PreviousName is null) ||
            (body.Description is null) != (body.PreviousDescription is null) || body.Name?.Length > 200 || body.Description?.Length > 1000)
        {
            return Results.BadRequest();
        }
        var result = await store.UpdateIdentityAsync(body.Name, body.PreviousName, body.Description, body.PreviousDescription,
            body.LogoId, body.PreviousLogoId, body.IconId, body.PreviousIconId, cancellationToken);
        if (result == SiteIdentityWrite.InvalidImage)
            return Results.BadRequest();
        if (result == SiteIdentityWrite.Conflict)
            return Results.Conflict();
        await site.RefreshAfterSaveAsync();
        cache.RemoveByTag(CacheTags.Shell);
        return Results.Ok(SiteResponse(site.Current, siteInfo));
    }

    private static async Task<IResult> UpdateSiteAsync(SiteSettingsRequest body, SiteStore store, SiteSnapshotProvider site, ISiteInfo siteInfo, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var current = site.Current;
        var url = body.Url ?? current.PrimaryUrl;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
        {
            return Problems.BadRequest("Site.TheSiteAddressMustBeAnAbsoluteHttpSAddress", ["url"]);
        }

        var timeZone = body.TimeZone ?? current.TimeZone;
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _))
        {
            return Problems.BadRequest("Site.TimeZoneDoesNotExist", ["timeZone"], timeZone);
        }

        var saved = await store.SaveAsync(body.Name ?? current.Name, url, body.Locale ?? current.Locale, timeZone, body.Description ?? current.Description, cancellationToken);
        await site.RefreshAfterSaveAsync();
        return Results.Ok(SiteResponse(site.Current, siteInfo));
    }

    private static SiteSettingsResponse SiteResponse(SiteSnapshot current, ISiteInfo siteInfo) =>
        new(current.Name, current.Description, siteInfo.Current.PublicUrl, current.Locale, current.TimeZone, current.IsInstalled, current.LogoId ?? 0, current.IconId ?? 0)
        {
            PrimaryUrl = current.PrimaryUrl,
            UrlFromRequest = current.UrlFromRequest,
        };

    private static async Task<IResult> GetGeneralAsync(IGeneralSettings general, CancellationToken cancellationToken) =>
        Results.Ok(Mapped(await general.GetAsync(cancellationToken)));

    /// <summary>
    /// 改常规设置：只改给了的字段，校验与后台常规选项页一致——角色要存在、日期与时间格式要能用来写时间、<c>weekStart</c> 是 0–6；
    /// 管理员邮箱给空串表示不单独指定（通知发给第一个管理员）。
    /// </summary>
    private static async Task<IResult> UpdateGeneralAsync(HttpContext http, GeneralSettingsRequest body, IGeneralSettings general, IRoleDirectory roles, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var current = await general.GetAsync(cancellationToken);
        var adminEmail = body.AdminEmail is null ? current.AdminEmail : body.AdminEmail.Trim() is { Length: > 0 } given ? given : null;
        if (adminEmail is { Length: > 0 } && (!MailAddress.TryCreate(adminEmail, out var address) || address.Address != adminEmail))
        {
            return Problems.BadRequest("Site.TheEmailAddressIsInvalid", ["adminEmail"]);
        }

        var defaultRole = body.DefaultRole?.Trim() is { Length: > 0 } role ? role : current.DefaultRole;
        if (await roles.FindAsync(defaultRole, cancellationToken) is null)
        {
            return Problems.BadRequest("Role.RoleDoesNotExist", ["defaultRole"], defaultRole);
        }

        var membership = body.Membership ?? current.Membership;
        if (await Kernel.Users.UserSecurityPolicy.RequiresPromoteForRegistrationSettingsAsync(
                http.User,
                current.Membership,
                current.DefaultRole,
                membership,
                defaultRole,
                checker,
                cancellationToken))
        {
            return CapabilityEndpointExtensions.Forbidden([Capabilities.UsersPromote]);
        }

        var dateFormat = body.DateFormat ?? current.DateFormat;
        if (!IsValidFormat(dateFormat))
        {
            return Problems.BadRequest("Site.TheDateFormatIsWrong", ["dateFormat"]);
        }

        var timeFormat = body.TimeFormat ?? current.TimeFormat;
        if (!IsValidFormat(timeFormat))
        {
            return Problems.BadRequest("Site.TheTimeFormatIsWrong", ["timeFormat"]);
        }

        var weekStart = body.WeekStart ?? (int)current.WeekStart;
        if (weekStart is < 0 or > 6)
        {
            return Problems.BadRequest("Site.WeekStartsOnMustBe", ["weekStart"]);
        }

        var saved = current with
        {
            AdminEmail = adminEmail,
            Membership = body.Membership ?? current.Membership,
            DefaultRole = defaultRole,
            DateFormat = dateFormat,
            TimeFormat = timeFormat,
            WeekStart = (DayOfWeek)weekStart,
            UrlFromRequest = body.UrlFromRequest ?? current.UrlFromRequest,
        };
        await general.SaveAsync(saved, cancellationToken);
        return Results.Ok(Mapped(saved));
    }

    private static async Task<IResult> GetReadingAsync(ISiteOptions options, CancellationToken cancellationToken) =>
        Results.Ok(Mapped(await options.ReadingAsync(cancellationToken)));

    /// <summary>改「阅读」：静态主页要选一个已发布页面，文章页也要是已发布页面且不能和主页同一个，每页篇数 1–200。</summary>
    private static async Task<IResult> UpdateReadingAsync(ReadingSettingsRequest body, ISiteOptions options, IContentStore contents, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var current = await options.ReadingAsync(cancellationToken);
        var mode = current.FrontPage;
        if (body.FrontPage is { Length: > 0 } given)
        {
            if (string.Equals(given, "page", StringComparison.OrdinalIgnoreCase))
            {
                mode = FrontPageMode.Page;
            }
            else if (string.Equals(given, "posts", StringComparison.OrdinalIgnoreCase))
            {
                mode = FrontPageMode.Posts;
            }
            else
            {
                return Problems.BadRequest("Site.FrontPageMustBePostsOrPage", ["frontPage"]);
            }
        }

        var frontPageId = body.FrontPageId is { } front ? (front > 0 ? front : null) : current.FrontPageId;
        var postsPageId = body.PostsPageId is { } posts ? (posts > 0 ? posts : null) : current.PostsPageId;
        var postsPerPage = body.PostsPerPage ?? current.PostsPerPage;
        if (mode == FrontPageMode.Page && frontPageId is null)
        {
            return Problems.BadRequest("Site.FrontPageIdIsRequired", ["frontPageId"]);
        }

        if (mode == FrontPageMode.Page && !await IsPublishedPageAsync(contents, frontPageId!.Value, cancellationToken))
        {
            return Problems.BadRequest("Site.FrontPageIdIsNotAPublishedPage", ["frontPageId"]);
        }

        if (postsPageId is { } postsPage)
        {
            if (!await IsPublishedPageAsync(contents, postsPage, cancellationToken))
            {
                return Problems.BadRequest("Site.PostsPageIdIsNotAPublishedPage", ["postsPageId"]);
            }

            if (postsPage == frontPageId)
            {
                return Problems.BadRequest("Site.TheFrontPageAndThePostsPageCannotBeThe", ["postsPageId"]);
            }
        }

        if (postsPerPage is < 1 or > 200)
        {
            return Problems.BadRequest("Site.PostsPerPageMustBeBetweenAnd", ["postsPerPage"]);
        }

        var saved = current with
        {
            FrontPage = mode,
            FrontPageId = frontPageId,
            PostsPageId = postsPageId,
            PostsPerPage = postsPerPage,
            SearchEngineVisible = body.SearchEngineVisible ?? current.SearchEngineVisible,
        };
        await options.SaveReadingAsync(saved, cancellationToken);
        return Results.Ok(Mapped(saved));
    }

    private static async Task<IResult> GetDiscussionAsync(ISiteOptions options, CancellationToken cancellationToken) =>
        Results.Ok(Mapped(await options.DiscussionAsync(cancellationToken)));

    /// <summary>改「讨论」：嵌套 1–10 层、每页 1–500 条、天数与链接数不能是负的；两个关键词列表整列替换（按行去空白、去空、去重）。</summary>
    private static async Task<IResult> UpdateDiscussionAsync(DiscussionSettingsRequest body, ISiteOptions options, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var current = await options.DiscussionAsync(cancellationToken);
        var saved = current with
        {
            AllowComments = body.AllowComments ?? current.AllowComments,
            RequireNameEmail = body.RequireNameEmail ?? current.RequireNameEmail,
            RequireLogin = body.RequireLogin ?? current.RequireLogin,
            ShowCommentCookiesOptIn = body.ShowCommentCookiesOptIn ?? current.ShowCommentCookiesOptIn,
            AutoCloseDays = body.AutoCloseDays ?? current.AutoCloseDays,
            ThreadDepth = body.ThreadDepth ?? current.ThreadDepth,
            Threaded = body.Threaded ?? current.Threaded,
            DefaultLastPage = body.DefaultLastPage ?? current.DefaultLastPage,
            Paginate = body.Paginate ?? current.Paginate,
            CommentsPerPage = body.CommentsPerPage ?? current.CommentsPerPage,
            NewestFirst = body.NewestFirst ?? current.NewestFirst,
            ModerateAll = body.ModerateAll ?? current.ModerateAll,
            ApproveKnown = body.ApproveKnown ?? current.ApproveKnown,
            MaxLinks = body.MaxLinks ?? current.MaxLinks,
            ModerationKeys = body.ModerationKeys is null ? current.ModerationKeys : Keys(body.ModerationKeys),
            Blocklist = body.Blocklist is null ? current.Blocklist : Keys(body.Blocklist),
            ShowAvatars = body.ShowAvatars ?? current.ShowAvatars,
            AvatarRating = body.AvatarRating ?? current.AvatarRating,
            AvatarDefault = body.AvatarDefault ?? current.AvatarDefault,
            NotifyAuthor = body.NotifyAuthor ?? current.NotifyAuthor,
            NotifyModeration = body.NotifyModeration ?? current.NotifyModeration,
        };
        if (saved.AutoCloseDays < 0)
        {
            return Problems.BadRequest("Site.AutoCloseDaysCannotBeNegative", ["autoCloseDays"]);
        }

        if (saved.ThreadDepth is < 1 or > 10)
        {
            return Problems.BadRequest("Site.ThreadDepthMustBeBetweenAnd", ["threadDepth"]);
        }

        if (saved.CommentsPerPage is < 1 or > 500)
        {
            return Problems.BadRequest("Site.CommentsPerPageMustBeBetweenAnd", ["commentsPerPage"]);
        }

        if (saved.MaxLinks < 0)
        {
            return Problems.BadRequest("Site.MaxLinksCannotBeNegative", ["maxLinks"]);
        }

        if (!GravatarUrl.IsRating(saved.AvatarRating))
        {
            return Problems.BadRequest("Discussion.InvalidAvatarRating", ["avatarRating"]);
        }

        if (!GravatarUrl.IsDefault(saved.AvatarDefault))
        {
            return Problems.BadRequest("Discussion.InvalidAvatarDefault", ["avatarDefault"]);
        }

        await options.SaveDiscussionAsync(saved, cancellationToken);
        return Results.Ok(Mapped(saved));
    }

    private static async Task<IResult> GetMediaAsync(ISiteOptions options, CancellationToken cancellationToken) =>
        Results.Ok(Mapped(await options.MediaAsync(cancellationToken)));

    /// <summary>改「媒体」：六个尺寸都要在 0 到 10000 之间。</summary>
    private static async Task<IResult> UpdateMediaAsync(MediaSettingsRequest body, ISiteOptions options, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var current = await options.MediaAsync(cancellationToken);
        var saved = current with
        {
            ThumbnailWidth = body.ThumbnailWidth ?? current.ThumbnailWidth,
            ThumbnailHeight = body.ThumbnailHeight ?? current.ThumbnailHeight,
            ThumbnailCrop = body.ThumbnailCrop ?? current.ThumbnailCrop,
            MediumWidth = body.MediumWidth ?? current.MediumWidth,
            MediumHeight = body.MediumHeight ?? current.MediumHeight,
            LargeWidth = body.LargeWidth ?? current.LargeWidth,
            LargeHeight = body.LargeHeight ?? current.LargeHeight,
            OrganizeByDate = body.OrganizeByDate ?? current.OrganizeByDate,
            AttachmentPagesEnabled = body.AttachmentPagesEnabled ?? current.AttachmentPagesEnabled,
            ImageDefaultAlign = body.ImageDefaultAlign?.Trim().ToLowerInvariant() ?? current.ImageDefaultAlign,
            ImageDefaultLink = body.ImageDefaultLink?.Trim().ToLowerInvariant() ?? current.ImageDefaultLink,
            ImageDefaultSize = body.ImageDefaultSize?.Trim() ?? current.ImageDefaultSize,
        };
        foreach (var (field, value) in new[]
        {
            ("thumbnailWidth", saved.ThumbnailWidth),
            ("thumbnailHeight", saved.ThumbnailHeight),
            ("mediumWidth", saved.MediumWidth),
            ("mediumHeight", saved.MediumHeight),
            ("largeWidth", saved.LargeWidth),
            ("largeHeight", saved.LargeHeight),
        })
        {
            if (value is < 0 or > MaxImageSize)
            {
                return Problems.BadRequest("Site.MustBeBetweenAnd", [field], field, MaxImageSize.ToString(CultureInfo.InvariantCulture));
            }
        }

        if (!MediaSettings.ImageAligns.Contains(saved.ImageDefaultAlign, StringComparer.Ordinal))
        {
            return Problems.BadRequest("Site.ImageDefaultAlignMustBeNoneLeftCenterOrRight", ["imageDefaultAlign"]);
        }

        if (!MediaSettings.ImageLinks.Contains(saved.ImageDefaultLink, StringComparer.Ordinal))
        {
            return Problems.BadRequest("Site.ImageDefaultLinkMustBeNoneFileOrCustom", ["imageDefaultLink"]);
        }

        if (saved.ImageDefaultSize.Length is 0 or > 50)
        {
            return Problems.BadRequest("Site.ImageDefaultSizeIsASizeNameOrFull", ["imageDefaultSize"]);
        }

        await options.SaveMediaAsync(saved, cancellationToken);
        return Results.Ok(Mapped(saved));
    }

    private static async Task<IResult> GetPrivacyAsync(ISiteOptions options, CancellationToken cancellationToken) =>
        Results.Ok(new PrivacySettingsResponse((await options.PrivacyAsync(cancellationToken)).PolicyPageId));

    /// <summary>改「隐私」：<c>policyPageId</c> 要是一个存在的页面（草稿也行，同 WordPress），0 表示不设。</summary>
    private static async Task<IResult> UpdatePrivacyAsync(PrivacySettingsRequest body, ISiteOptions options, IContentStore contents, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var current = await options.PrivacyAsync(cancellationToken);
        var pageId = body.PolicyPageId is { } given ? (given > 0 ? given : null) : current.PolicyPageId;
        if (pageId is { } id && await contents.GetAsync(id, cancellationToken) is not { Type: PageType })
        {
            return Problems.BadRequest("Site.PolicyPageIdIsNotAPage", ["policyPageId"]);
        }

        var saved = current with { PolicyPageId = pageId };
        await options.SavePrivacyAsync(saved, cancellationToken);
        return Results.Ok(new PrivacySettingsResponse(saved.PolicyPageId));
    }

    /// <summary>页面的内容类型名。</summary>
    private const string PageType = "page";

    /// <summary>派生尺寸的上限（同后台媒体设置页）。</summary>
    private const int MaxImageSize = 10000;

    private static async Task<bool> IsPublishedPageAsync(IContentStore contents, long id, CancellationToken cancellationToken) =>
        await contents.GetAsync(id, cancellationToken) is { Type: PageType, Status: ContentStatus.Published };

    /// <summary>关键词整列替换时的清洗（同后台页：去空白、去空行、去重）。</summary>
    private static IReadOnlyList<string> Keys(IEnumerable<string> values) =>
        [.. values.Select(static value => value?.Trim() ?? "").Where(static value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static ReadingSettingsResponse Mapped(ReadingSettings settings) =>
        new(settings.FrontPage == FrontPageMode.Page ? "page" : "posts", settings.FrontPageId, settings.PostsPageId, settings.PostsPerPage, settings.SearchEngineVisible);

    private static DiscussionSettingsResponse Mapped(DiscussionSettings settings) => new()
    {
        AllowComments = settings.AllowComments,
        RequireNameEmail = settings.RequireNameEmail,
        RequireLogin = settings.RequireLogin,
        ShowCommentCookiesOptIn = settings.ShowCommentCookiesOptIn,
        AutoCloseDays = settings.AutoCloseDays,
        ThreadDepth = settings.ThreadDepth,
        Threaded = settings.Threaded,
        DefaultLastPage = settings.DefaultLastPage,
        Paginate = settings.Paginate,
        CommentsPerPage = settings.CommentsPerPage,
        NewestFirst = settings.NewestFirst,
        ModerateAll = settings.ModerateAll,
        ApproveKnown = settings.ApproveKnown,
        MaxLinks = settings.MaxLinks,
        ModerationKeys = settings.ModerationKeys,
        Blocklist = settings.Blocklist,
        ShowAvatars = settings.ShowAvatars,
        AvatarRating = settings.AvatarRating,
        AvatarDefault = settings.AvatarDefault,
        NotifyAuthor = settings.NotifyAuthor,
        NotifyModeration = settings.NotifyModeration,
    };

    private static MediaSettingsResponse Mapped(MediaSettings settings) =>
        new(settings.ThumbnailWidth, settings.ThumbnailHeight, settings.ThumbnailCrop, settings.MediumWidth, settings.MediumHeight, settings.LargeWidth, settings.LargeHeight, settings.OrganizeByDate, settings.ImageDefaultAlign, settings.ImageDefaultLink, settings.ImageDefaultSize)
        { AttachmentPagesEnabled = settings.AttachmentPagesEnabled };

    private static GeneralSettingsResponse Mapped(GeneralSettings settings) =>
        new(settings.AdminEmail, settings.Membership, settings.DefaultRole, settings.DateFormat, settings.TimeFormat, (int)settings.WeekStart)
        {
            UrlFromRequest = settings.UrlFromRequest,
        };

    private static bool IsValidFormat(string? format) => GeneralSettings.IsValidFormat(format);

    /// <summary>
    /// 全部区块定义（要登录）。响应带内容哈希的强 ETag：注册表随 Shell 冻结，所以同一个 Shell 下这份 JSON 不会变，
    /// 编辑器带 <c>If-None-Match</c> 回来就是 304。重建 Shell（装插件、换主题）后哈希自然变，所以不让中间层缓存。
    /// </summary>
    private static IResult Definitions(HttpContext http, IBlockRegistry blocks, IBlockStyleRegistry styles, IBlockBindingRegistry bindings, IReadOnlyList<PluginContext> plugins, IStringLocalizer translator)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var payload = new BlockDefinitionsResponse { Items = [.. blocks.All.Select(d => BlockMappers.ToResponse(d, styles, plugins, translator, http.RequestServices.GetRequiredService<IStringLocalizerFactory>(), http.RequestServices.GetService<NetPress.Contents.Taxonomies.ITaxonomyRegistry>(), http.RequestServices.GetService<NetPress.Themes.IThemeTranslations>()))] };
        foreach (var source in bindings.All)
        {
            if (PluginAssetUrls.Resolve(source.Editor, source.PluginId, plugins) is { } module)
            {
                payload.BindingEditors ??= new(StringComparer.Ordinal);
                payload.BindingEditors.Add(source.Name, module);
            }
        }
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, ApiJsonContext.Default.BlockDefinitionsResponse);
        var etag = Etags.OfContent(json);
        http.Response.Headers.CacheControl = "private, no-cache";
        http.Response.Headers.ETag = etag;
        return Etags.NotModified(http, etag)
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : Results.Bytes(json, "application/json; charset=utf-8");
    }

    private static async Task<IResult> PageListAsync(HttpContext http, IContentStore store, IPermalinkRouter router, ApiOptions options, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
            return CapabilityEndpointExtensions.Unauthenticated();
        var (page, size) = Paging.Read(http, ContentQuery.MaxPageSize, Math.Min(ContentQuery.MaxPageSize, options.MaxPageSize));
        var result = await store.ReadPublishedPageLinksAsync(router, page, size, cancellationToken);
        Paging.WriteHeaders(http, page, size, result.Total);
        return Results.Ok(new PageResponse<PageListEntry>(result.Items, page, size, result.Total));
    }

    /// <summary>
    /// 当前主题合并后的颜色、字号、间距预设（要登录）。和 <c>/blocks</c> 一样带内容哈希的强 ETag：
    /// 预设随 Shell（主题、变体、用户覆盖层）固定，重建 Shell 后哈希自然变。
    /// </summary>
    /// <remarks>主题子系统还没把 <see cref="IThemePalette"/> 注册进来的站点返回空预设数组，而不是 500。</remarks>
    private static IResult Palette(HttpContext http, IStringLocalizer translator)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var palette = http.RequestServices.GetService<IThemePalette>();
        var payload = new BlockPaletteResponse
        {
            Colors = Presets(palette?.Colors, translator),
            FontSizes = Presets(palette?.FontSizes, translator),
            FluidTypography = palette?.FluidTypography,
            FontFamilies = Presets(palette?.FontFamilies, translator),
            Gradients = Presets(palette?.Gradients, translator),
            Shadows = Presets(palette?.Shadows, translator),
            Duotones = palette is null ? [] : [.. palette.Duotones.Select(p => p with { Name = ApiText.Translate(translator, p.Name) })],
            BlockDuotones = palette?.BlockDuotones ?? new Dictionary<string, ThemeDuotonePreset?>(),
            ImageLightboxVariants = palette?.ImageLightboxVariants ?? new Dictionary<string, bool>(),
            SupportsCustomDuotone = palette?.SupportsCustomDuotone ?? true,
            Spacing = Presets(palette?.Spacing, translator),
            SpacingUnits = palette?.SpacingUnits,
            ButtonWidths = Presets(palette?.ButtonWidths ?? BlockButtonWidth.Defaults, translator),
            ViewportBreakpoints = palette?.ViewportBreakpoints,
            SupportsStickyPosition = palette?.SupportsStickyPosition ?? false,
            ImageLightboxEnabled = palette?.ImageLightboxEnabled ?? false,
            CanEditImageLightbox = palette?.CanEditImageLightbox ?? true,
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, ApiJsonContext.Default.BlockPaletteResponse);
        var etag = Etags.OfContent(json);
        http.Response.Headers.CacheControl = "private, no-cache";
        http.Response.Headers.ETag = etag;
        return Etags.NotModified(http, etag)
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : Results.Bytes(json, "application/json; charset=utf-8");
    }

    private static IReadOnlyList<ThemePresetResponse> Presets(IReadOnlyList<ThemePreset>? presets, IStringLocalizer translator) =>
        presets is null ? [] : [.. presets.Select(p => new ThemePresetResponse(p.Slug, ApiText.Translate(translator, p.Name), p.Value))];

    /// <summary>
    /// 服务端预览（要登录）：给 <c>block</c> 就只渲染那一个区块并回它的缓存标签，否则渲染整棵树（<c>tree</c>，旧名字 <c>body</c>）。
    /// 两条路都按调用者的 <c>html:unfiltered</c> 能力先清洗，再以预览方式渲染（不走区块缓存、不排队资源）。
    /// </summary>
    private static async Task<IResult> RenderAsync(HttpContext http, BlockRenderRequest body, IBlockRenderer renderer, IBlockSanitizer sanitizer,
        IRichTextSanitizer richText, ICapabilityChecker checker, IContentTypeRegistry types, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var capabilities = await checker.CapabilitiesAsync(http.User, cancellationToken);
        if (!capabilities.Contains(Capabilities.SiteThemes) && !types.All.Any(type => type.ShowInAdmin &&
            capabilities.Contains(Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Edit))))
        {
            return CapabilityEndpointExtensions.Forbidden([]);
        }

        var (context, error) = await BlockPreviewContext.ReadAsync(http, body.Context, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        if (body.PatternThumbnail && body.Block is null)
        {
            context = new Dictionary<string, object?>(context, StringComparer.Ordinal)
            {
                [BlockContextKeys.PatternThumbnail] = true,
            };
        }

        var clean = new SanitizeContext(false) { AllowCustomCss = true, DropUnsafeUrls = true };
        if (body.Context?.TemplatePartDraft is { } part)
        {
            if (part is not { Slug: { Length: > 0 and <= 240 } slug, Body: { } draft })
                return Results.BadRequest();
            if (!await checker.HasAsync(http.User, Capabilities.SiteThemes, cancellationToken))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            context = new Dictionary<string, object?>(context, StringComparer.Ordinal)
            {
                [BlockContextKeys.TemplatePartDraft] = KeyValuePair.Create(slug, sanitizer.Sanitize(draft, clean)),
            };
        }

        var options = new BlockRenderOptions { Preview = true, Context = context };
        if (body.Block is { } block)
        {
            var sanitized = sanitizer.Sanitize(new BlockTree { Blocks = [block] }, clean);
            var single = await renderer.RenderBlockAsync(sanitized.Blocks.Count > 0 ? sanitized.Blocks[0] : block, options, cancellationToken);
            // 未知块的只读结果在短代码等投影完成后也要保持惰性。
            var html = body.SafeHtml ? richText.SanitizeBlock(single.Html.Value) : single.Html.Value;
            return Results.Ok(new BlockRenderResponse(html, single.CacheTags) { Styles = body.SafeHtml ? [] : single.Styles, BindingValues = single.BindingValues });
        }

        var tree = sanitizer.Sanitize(body.Tree ?? body.Body ?? BlockTree.Empty, clean);
        var result = await renderer.RenderDocumentAsync(tree, options, cancellationToken);
        return Results.Ok(new BlockRenderResponse(result.Html.ToString(), result.CacheTags) { Styles = result.Styles, BindingValues = result.BindingValues });
    }

    private static async Task<IResult> ReadClipboardAsync(HttpContext http, BlockClipboardRequest body, IBlockSanitizer sanitizer,
        ICapabilityChecker checker, IContentTypeRegistry types, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var capabilities = await checker.CapabilitiesAsync(http.User, cancellationToken);
        if (!capabilities.Contains(Capabilities.SiteThemes) && !types.All.Any(type => type.ShowInAdmin &&
            capabilities.Contains(Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Edit))))
        {
            return CapabilityEndpointExtensions.Forbidden([]);
        }

        if (body.Markup is not { Length: > 0 } markup || !markup.Contains("<!-- wp:", StringComparison.Ordinal))
        {
            return Results.BadRequest();
        }
        if (http.RequestServices.GetService<IWordPressBlockReader>() is not { } reader)
        {
            return Results.StatusCode(StatusCodes.Status501NotImplemented);
        }

        var tree = sanitizer.Sanitize(reader.ReadClipboard(markup), new SanitizeContext(false) { DropUnsafeUrls = true });
        return Results.Json(tree, BlockTreeJsonContext.Default.BlockTree);
    }

    private static async Task<IResult> BindingsAsync(HttpContext http, BlockRenderRequest body, IBlockRegistry blocks, IBlockBindingRegistry bindings, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        if (body.Block is not { } block || blocks.Find(block.Type) is null)
        {
            return Problems.BadRequest("Site.ARegisteredBlockIsRequired", ["block"]);
        }

        var (context, error) = await BlockPreviewContext.ReadAsync(http, body.Context, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        var input = new BlockBindingFieldsContext(block, context, http.RequestServices, cancellationToken);
        var sources = new List<BlockBindingSourceResponse>();
        foreach (var source in bindings.All)
        {
            var fields = source.GetFields is { } getFields ? await getFields(input) : [];
            sources.Add(new BlockBindingSourceResponse
            {
                Name = source.Name,
                Label = translator[source.Label],
                Fields = [.. fields.Select(field => new BlockBindingFieldResponse
                {
                    Name = field.Name, Label = translator[field.Label], Type = BlockMappers.Name(field.Type), Args = field.Args, Value = field.Value,
                })],
            });
        }

        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new BlockBindingSourcesResponse { Items = sources });
    }

    /// <summary>把地址解析成嵌入，无法解析时返回 422。前台按同样规则重新生成媒体。</summary>
    private static async Task<IResult> ResolveEmbedAsync(EmbedRequest body, HttpContext http, ICapabilityChecker checker, IContentTypeRegistry types,
        IEmbedResolver resolver, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var user = http.User;
        if (user.Identity?.IsAuthenticated != true && !user.IsSystem())
            return CapabilityEndpointExtensions.Unauthenticated();

        var capabilities = await checker.CapabilitiesAsync(user, cancellationToken);
        if (!capabilities.Contains(Capabilities.MediaUpload) && !types.All.Any(type => type.ShowInAdmin &&
            capabilities.Contains(Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Edit))))
        {
            return CapabilityEndpointExtensions.Forbidden([]);
        }

        if (string.IsNullOrWhiteSpace(body.Url))
        {
            return Problems.BadRequest("Site.TheUrlIsRequired", ["url"]);
        }

        if (await resolver.ResolveAsync(body.Url, cancellationToken) is not { } embed)
        {
            return Problems.Problem(StatusCodes.Status422UnprocessableEntity, "Site.ThisAddressIsNotSupported", "Embed.CannotEmbed");
        }

        EmbedPlayback? playback;
        try
        {
            playback = embed.Playback ?? (body.IncludePlayback && http.RequestServices.GetService<IEmbedPlaybackReader>() is { } reader
                ? await reader.ReadAsync(embed, cancellationToken).ConfigureAwait(false) : null);
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return Problems.Problem(StatusCodes.Status422UnprocessableEntity, "Site.ThisAddressIsNotSupported", "Embed.CannotEmbed");
        }
        return Results.Ok(new EmbedResponse(embed.Provider, embed.Html.ToString(), embed.Title, embed.Url)
        {
            BackgroundPlayerUrl = embed.BackgroundPlayerUrl,
            Playback = playback,
        });
    }

    private static async Task<IResult> SearchAsync(HttpContext http, IContentTypeRegistry types, IContentStore contents, IPermalinkRouter router, IHooks hooks, ApiOptions options, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (router.Match("/search").Kind != RouteKind.Search)
        {
            return Results.NotFound();
        }

        var q = ContentEndpoints.Value(http.Request.Query["q"]) ?? ContentEndpoints.Value(http.Request.Query["search"]);
        var suggestions = string.Equals(http.Request.Query["suggestions"].ToString(), "true", StringComparison.OrdinalIgnoreCase);
        var suggestionType = suggestions ? ContentEndpoints.Value(http.Request.Query["type"]) : null;
        if (string.IsNullOrWhiteSpace(q) && !suggestions)
        {
            return Problems.BadRequest("Site.TheSearchTermQIsRequired");
        }

        var (page, size) = Paging.Read(http, ContentQuery.DefaultPageSize, options.MaxPageSize);
        if (suggestions)
        {
            page = 1;
            size = Math.Min(size, 20);
        }
        var publicTypes = types.All.Where(t => t.IsPublic &&
            (!suggestions || t.Name != NetPress.Media.MediaContentType.Name) &&
            (suggestionType is null || t.Name == suggestionType)).Select(static t => t.Name).ToList();
        if (publicTypes.Count == 0)
        {
            Paging.WriteHeaders(http, page, size, 0);
            return Results.Ok(new PageResponse<SearchHit>([], page, size, 0));
        }

        var hasDocumentHook = hooks.HasHandlers(SearchHooks.Document);
        var hasHitHook = hooks.HasHandlers(SearchHooks.Hit);
        var provider = http.RequestServices.GetService<ISearchProvider>();
        var passwords = http.RequestServices.GetService<IContentPasswordGate>();
        var logger = http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("NetPress.Api.Search");
        var skipProviderForFallback = false;

        if (suggestions && !string.IsNullOrWhiteSpace(q))
        {
            if (provider is { Capabilities.SupportsSuggestions: true })
            {
                IReadOnlyList<SearchSuggestion>? suggested = null;
                var suggestFailed = false;
                try
                {
                    suggested = await provider.SuggestAsync(new SearchSuggestRequest(q, publicTypes, size), cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    suggestFailed = true;
                    if (hasDocumentHook)
                    {
                        if (logger is not null)
                            Log.SuggestFailClosed(logger, provider.Name, ex);
                        return SearchUnavailable(http);
                    }

                    if (logger is not null)
                        Log.SuggestFallback(logger, provider.Name, ex);
                }

                if (!suggestFailed && suggested is not null)
                {
                    if (suggested.Count == 0)
                    {
                        if (hasDocumentHook && await IsLocalIndexUninitializedAsync(http, provider, cancellationToken))
                        {
                            if (logger is not null)
                                Log.SearchFailClosed(logger, provider.Name, "suggest-index-uninitialized");
                            return SearchUnavailable(http);
                        }

                        // 引擎正常返回空建议即表示无匹配标题，不再回退主库避免穿透 SearchHooks.Document 排除规则。
                        ApplySearchHitCacheHeaders(http, hasHitHook, hasProtected: false);
                        Paging.WriteHeaders(http, page, size, 0);
                        return Results.Ok(new PageResponse<SearchHit>([], page, size, 0));
                    }

                    var loaded = await contents.QueryAsync(new ContentQuery
                    {
                        Ids = [.. suggested.Select(static s => s.ContentId)],
                        Types = publicTypes,
                        Statuses = [ContentStatus.Published],
                        Page = 1,
                        PageSize = suggested.Count,
                        NoCache = !provider.Capabilities.SupportsTransactionalIndexing,
                    }, cancellationToken);
                    var byId = loaded.Items.ToDictionary(static c => c.Id);
                    var ordered = new List<SearchHit>(suggested.Count);
                    var hasProtected = false;
                    foreach (var s in suggested)
                    {
                        if (byId.TryGetValue(s.ContentId, out var c))
                        {
                            hasProtected |= c.IsProtected;
                            if (await BuildHitAsync(http, hooks, passwords, router, c, q, isSuggestion: true, snippet: null, hasHitHook, cancellationToken) is { } hit)
                            {
                                ordered.Add(hit);
                            }
                        }
                    }

                    var suggestTotal = SearchPagination.AdjustTotal(suggested.Count, page, size, suggested.Count, ordered.Count);
                    ApplySearchHitCacheHeaders(http, hasHitHook, hasProtected);
                    Paging.WriteHeaders(http, page, size, suggestTotal);
                    return Results.Ok(new PageResponse<SearchHit>(ordered, page, size, suggestTotal));
                }
            }
            else if (hasDocumentHook)
            {
                if (logger is not null)
                    Log.SearchFailClosed(logger, provider?.Name ?? "none", "suggestions-unsupported");
                return SearchUnavailable(http);
            }
        }

        if (!suggestions && !string.IsNullOrWhiteSpace(q))
        {
            var hasExpressionHook = hooks.HasHandlers(ContentQueryHooks.Expression);
            if (provider is null)
            {
                if (hasDocumentHook)
                {
                    if (logger is not null)
                        Log.SearchFailClosed(logger, "none", "provider-missing");
                    return SearchUnavailable(http);
                }
            }
            else if (!hasExpressionHook || hasDocumentHook)
            {
                var request = new SearchRequest
                {
                    Query = q,
                    Types = publicTypes,
                    Statuses = [ContentStatus.Published],
                    ExcludeProtected = true,
                    Order = SearchSortOrder.Relevance,
                    Page = page,
                    PageSize = size,
                    IncludeSnippets = hasHitHook && provider.Capabilities.SupportsSnippets,
                };
                var modified = await hooks.ApplyAsync(SearchHooks.Querying, request, new SearchQueryArgs(provider.Name, http.RequestServices), cancellationToken);
                if (modified is not null)
                {
                    var effectiveTypes = modified.Types.Count == 0
                        ? publicTypes
                        : [.. modified.Types.Where(t => publicTypes.Contains(t, StringComparer.Ordinal))];
                    if (modified.Types.Count > 0 && effectiveTypes.Count == 0)
                    {
                        ApplySearchHitCacheHeaders(http, hasHitHook, hasProtected: false);
                        Paging.WriteHeaders(http, page, size, 0);
                        return Results.Ok(new PageResponse<SearchHit>([], page, size, 0));
                    }

                    // 安全不变量：SearchHooks.Querying 只能收紧检索范围，绝不能放宽宿主授权边界。
                    request = modified with
                    {
                        Types = effectiveTypes,
                        ExcludeProtected = true,
                        Visibility = null,
                        Statuses = [ContentStatus.Published],
                    };
                }

                SearchResult? searchResult = null;
                var fallbackToQuery = false;
                try
                {
                    searchResult = await provider.SearchAsync(request, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (hasDocumentHook)
                    {
                        if (logger is not null)
                            Log.SearchFailClosedException(logger, provider.Name, ex);
                        return SearchUnavailable(http);
                    }

                    if (logger is not null)
                        Log.SearchFallback(logger, provider.Name, ex);
                    skipProviderForFallback = true;
                    fallbackToQuery = true;
                }

                if (!fallbackToQuery && searchResult is not null)
                {
                    if (searchResult.Total == 0 && await IsLocalIndexUninitializedAsync(http, provider, cancellationToken))
                    {
                        if (hasDocumentHook)
                        {
                            if (logger is not null)
                                Log.SearchFailClosed(logger, provider.Name, "index-uninitialized");
                            return SearchUnavailable(http);
                        }

                        skipProviderForFallback = true;
                    }
                    else if (searchResult.Hits.Count == 0)
                    {
                        ApplySearchHitCacheHeaders(http, hasHitHook, hasProtected: false);
                        Paging.WriteHeaders(http, searchResult.Page, searchResult.PageSize, searchResult.Total);
                        return Results.Ok(new PageResponse<SearchHit>([], searchResult.Page, searchResult.PageSize, searchResult.Total));
                    }
                    else
                    {
                        var hitIds = searchResult.Hits.Select(static h => h.ContentId).Distinct().ToArray();
                        var loaded = await contents.QueryAsync(new ContentQuery
                        {
                            Ids = hitIds,
                            Types = request.Types,
                            Statuses = [ContentStatus.Published],
                            ExcludeProtected = true,
                            Page = 1,
                            PageSize = hitIds.Length,
                            NoCache = !provider.Capabilities.SupportsTransactionalIndexing,
                        }, cancellationToken);
                        var byId = loaded.Items.ToDictionary(static c => c.Id);
                        var items = new List<SearchHit>(searchResult.Hits.Count);
                        var hasProtected = false;
                        foreach (var hit in searchResult.Hits)
                        {
                            if (byId.TryGetValue(hit.ContentId, out var c))
                            {
                                hasProtected |= c.IsProtected;
                                if (await BuildHitAsync(http, hooks, passwords, router, c, q, isSuggestion: false, hit.Snippet, hasHitHook, cancellationToken) is { } mapped)
                                {
                                    items.Add(mapped);
                                }
                            }
                        }

                        var adjustedTotal = SearchPagination.AdjustTotal(searchResult.Total, searchResult.Page, searchResult.PageSize, searchResult.Hits.Count, items.Count);
                        ApplySearchHitCacheHeaders(http, hasHitHook, hasProtected);
                        Paging.WriteHeaders(http, searchResult.Page, searchResult.PageSize, adjustedTotal);
                        return Results.Ok(new PageResponse<SearchHit>(items, searchResult.Page, searchResult.PageSize, adjustedTotal));
                    }
                }
            }
        }

        var fallbackState = skipProviderForFallback ? http.RequestServices.GetService<SearchFallbackState>() : null;
        fallbackState?.SkipProvider = true;

        ContentPage result;
        try
        {
            result = await contents.QueryAsync(new ContentQuery
            {
                Types = publicTypes,
                Statuses = [ContentStatus.Published],
                Search = string.IsNullOrWhiteSpace(q) ? null : q,
                SearchBody = !suggestions && !string.IsNullOrWhiteSpace(q),
                Order = !suggestions && !string.IsNullOrWhiteSpace(q) ? ContentOrder.SearchRelevance : ContentOrder.PublishedDescending,
                Page = page,
                PageSize = size,
            }, cancellationToken);
        }
        finally
        {
            fallbackState?.SkipProvider = false;
        }

        var fallbackHits = new List<SearchHit>(result.Items.Count);
        var fallbackHasProtected = false;
        foreach (var c in result.Items)
        {
            fallbackHasProtected |= c.IsProtected;
            if (await BuildHitAsync(http, hooks, passwords, router, c, q, suggestions, snippet: null, hasHitHook, cancellationToken) is { } mapped)
            {
                fallbackHits.Add(mapped);
            }
        }

        var fallbackTotal = SearchPagination.AdjustTotal(result.Total, result.Page, result.PageSize, result.Items.Count, fallbackHits.Count);
        ApplySearchHitCacheHeaders(http, hasHitHook, fallbackHasProtected);
        Paging.WriteHeaders(http, result.Page, result.PageSize, fallbackTotal);
        return Results.Ok(new PageResponse<SearchHit>(fallbackHits, result.Page, result.PageSize, fallbackTotal));
    }

    private static IResult SearchUnavailable(HttpContext http)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        return Problems.Problem(StatusCodes.Status503ServiceUnavailable, "Errors.Unavailable", "Errors.Unavailable");
    }

    private static async Task<bool> IsLocalIndexUninitializedAsync(HttpContext http, ISearchProvider provider, CancellationToken cancellationToken)
    {
        if (!SearchProviderGuards.IsLocalDatabaseProvider(provider))
        {
            return false;
        }

        var runtimeState = http.RequestServices.GetService<SearchIndexRuntimeState>();
        var localState = runtimeState?.LocalState ?? LocalSearchIndexState.Unknown;
        if (localState == LocalSearchIndexState.Ready)
        {
            return false;
        }

        if (localState is LocalSearchIndexState.Cleared or LocalSearchIndexState.Rebuilding)
        {
            return true;
        }

        var database = http.RequestServices.GetService<NetPressDbContext>();
        if (database is null)
        {
            return false;
        }

        var hasIndexed = await database.SearchDocuments.AsNoTracking().AnyAsync(cancellationToken);
        if (hasIndexed)
        {
            runtimeState?.MarkLocalIndexInitializedFromIncremental();
            return false;
        }

        var hasIndexable = await database.Contents.AsNoTracking()
            .AnyAsync(static c => c.Status == ContentStatus.Published || c.Status == ContentStatus.Private, cancellationToken);
        if (!hasIndexable)
        {
            runtimeState?.MarkLocalIndexInitializedFromIncremental();
            return false;
        }

        return true;
    }

    private static void ApplySearchHitCacheHeaders(HttpContext http, bool hasHitHook, bool hasProtected)
    {
        var headers = http.Response.Headers;
        if (hasHitHook || hasProtected)
        {
            var vary = headers.GetCommaSeparatedValues(HeaderNames.Vary);
            if (!vary.Contains("*", StringComparer.Ordinal))
            {
                if (!vary.Contains(HeaderNames.Cookie, StringComparer.OrdinalIgnoreCase))
                    headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Cookie);
                if (!vary.Contains(HeaderNames.Authorization, StringComparer.OrdinalIgnoreCase))
                    headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Authorization);
            }
        }

        if (hasProtected || (hasHitHook && (RequestIdentity.IsAuthenticated(http.User) || http.Request.Headers.ContainsKey(HeaderNames.Authorization))))
        {
            if (!headers.GetCommaSeparatedValues(HeaderNames.CacheControl).Contains("no-store", StringComparer.OrdinalIgnoreCase))
                headers.CacheControl = "private, no-store";
        }
    }

    private static async Task<SearchHit?> BuildHitAsync(
        HttpContext http,
        IHooks hooks,
        IContentPasswordGate? passwords,
        IPermalinkRouter router,
        Content content,
        string? query,
        bool isSuggestion,
        string? snippet,
        bool hasHitHook,
        CancellationToken cancellationToken)
    {
        var initialExcerpt = isSuggestion || content.IsProtected ? null : content.Excerpt;
        var initialSnippet = isSuggestion || content.IsProtected ? null : snippet;
        var hitText = new SearchHitText(content.Title, initialExcerpt, initialSnippet);
        if (hasHitHook)
        {
            var filtered = await hooks.ApplyAsync(SearchHooks.Hit, hitText, new SearchHitArgs(content, query, isSuggestion, http), cancellationToken);
            if (filtered is null || filtered.Excluded)
            {
                return null;
            }

            var locked = content.IsProtected && (passwords is null || passwords.IsLocked(content));
            hitText = new SearchHitText(
                filtered.Title ?? content.Title,
                isSuggestion || locked ? null : filtered.Excerpt,
                isSuggestion || locked ? null : filtered.Snippet);
        }

        return Mappers.ToHit(content, hitText, router);
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1620, Level = LogLevel.Warning, Message = "公开搜索已启用 SearchHooks.Document，已按 fail-closed 返回 503（提供者={Provider}，原因={Reason}）。")]
        public static partial void SearchFailClosed(ILogger logger, string provider, string reason);

        [LoggerMessage(EventId = 1621, Level = LogLevel.Warning, Message = "公开搜索提供者「{Provider}」查询异常；因已注册 SearchHooks.Document，已按 fail-closed 返回 503。")]
        public static partial void SearchFailClosedException(ILogger logger, string provider, Exception exception);

        [LoggerMessage(EventId = 1622, Level = LogLevel.Warning, Message = "公开搜索提供者「{Provider}」查询异常，已回退内容查询路径。")]
        public static partial void SearchFallback(ILogger logger, string provider, Exception exception);

        [LoggerMessage(EventId = 1623, Level = LogLevel.Warning, Message = "搜索建议提供者「{Provider}」查询异常；因已注册 SearchHooks.Document，已按 fail-closed 返回 503。")]
        public static partial void SuggestFailClosed(ILogger logger, string provider, Exception exception);

        [LoggerMessage(EventId = 1624, Level = LogLevel.Warning, Message = "搜索建议提供者「{Provider}」查询异常，已回退内容查询路径。")]
        public static partial void SuggestFallback(ILogger logger, string provider, Exception exception);
    }
}
