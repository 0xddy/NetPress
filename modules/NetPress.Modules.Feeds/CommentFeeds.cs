using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Modules.Feeds;

/// <summary>公开评论订阅与单篇评论订阅共用评论可见性和分页定位。</summary>
internal static class CommentFeeds
{
    internal const string SitePrefix = "/comments";

    internal static RouteValues? QueryTarget(IQueryCollection query)
    {
        if (long.TryParse(query["attachment_id"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var attachment) && attachment > 0)
            return new RouteValues { Kind = RouteKind.Singular, Path = "/", Types = [MediaContentType.Name], ContentId = attachment };
        var post = query.TryGetValue("p", out var postId);
        var page = query.TryGetValue("page_id", out var pageId);
        return post != page && long.TryParse((post ? postId : pageId).ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? new RouteValues { Kind = RouteKind.Singular, Path = "/", Types = [post ? "post" : "page"], ContentId = id }
            : null;
    }

    internal static async ValueTask<Takeover<IResult>> HandleAsync(RouteValues? target, bool atom, HookContext context)
    {
        var services = context.Services;
        if (services.GetService<ICommentStore>() is not { } comments)
            return Takeover.Unhandled<IResult>();

        var token = context.CancellationToken;
        var site = services.GetRequiredService<ISiteInfo>().Current.ForPublic();
        var router = services.GetRequiredService<IPermalinkRouter>();
        var contents = services.GetRequiredService<IContentStore>();
        var types = services.GetRequiredService<IContentTypeRegistry>();
        var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
        http?.Features.Get<IPageCacheFeature>()?.Exclude();
        var owner = target is null ? null : await ResolveOwnerAsync(target, contents, types, router, http, context);
        if (target is not null && owner is null)
        {
            http?.Response.Headers.CacheControl = "private, no-store";
            return Takeover.Handled<IResult>(Results.NotFound());
        }

        var attachments = services.GetService<ISiteOptions>() is { } mediaOptions && (await mediaOptions.MediaAsync(token)).AttachmentPagesEnabled;
        var publicTypes = types.All.Where(type => type.IsPublic || attachments && type.Name == MediaContentType.Name).Select(static type => type.Name).ToArray();
        var settings = await services.GetRequiredService<ISettingStore>().GetAsync(FeedSettings.Key, FeedJsonContext.Default.FeedSettings, token) ?? new FeedSettings();
        var commentsPage = publicTypes.Length == 0 ? null : await comments.QueryAsync(new CommentQuery
        {
            ContentId = owner?.Id,
            ContentTypes = publicTypes,
            ContentStatuses = [owner?.Status ?? ContentStatus.Published],
            ExcludeRestrictedAttachmentParents = attachments && owner is null,
            Statuses = [CommentStatus.Approved],
            PageSize = Math.Clamp(settings.ItemCount, 1, 100),
            Order = CommentOrder.NewestFirst,
        }, token);
        var records = commentsPage?.Items ?? [];
        var ids = records.Select(static comment => comment.ContentId).Distinct().ToArray();
        var owners = owner is not null ? new Dictionary<long, Content> { [owner.Id] = owner } :
            ids.Length == 0 ? [] : (await contents.QueryAsync(new ContentQuery
            {
                Ids = ids,
                Types = publicTypes,
                Statuses = [ContentStatus.Published],
                PageSize = ids.Length,
                NoCache = true,
            }, token)).Items.Where(item => item.IsPublished && publicTypes.Contains(item.Type) && ids.Contains(item.Id))
                .DistinctBy(static item => item.Id).ToDictionary(static item => item.Id);

        var discussion = services.GetService<ISiteOptions>() is { } options ? await options.DiscussionAsync(token) : new DiscussionSettings();
        var locationIds = records.SelectMany(static comment => comment.ParentId is { } parent ? new[] { comment.Id, parent } : [comment.Id]).Distinct().ToArray();
        var locations = locationIds.Length > 0 && comments is ICommentLocationStore locator
            ? await locator.LocateAsync(new CommentLocationQuery(locationIds, discussion.Paginate ? discussion.CommentsPerPage : 0)
            { Threaded = CommentRules.ThreadDepth(discussion) > 1, ChronologicalPages = true, UseAncestorDateFallback = true }, token)
            : new Dictionary<long, CommentLocation>();
        var translator = services.GetService<IStringLocalizer>() ?? I18n.Source;
        var passwordGate = services.GetService<IContentPasswordGate>();
        var lockedNotice = translator[I18n.Mark("Feed.ProtectedComments")].Value;
        var items = new List<FeedItem>(records.Count);
        foreach (var comment in records)
        {
            if (!owners.TryGetValue(comment.ContentId, out var post) || router.PermalinkFor(post) is not { } permalink)
                continue;

            var postLink = site.Absolute(permalink);
            var postTitle = Title(post, translator);
            var title = owner is null ? translator[I18n.Mark("Feed.CommentOnBy"), postTitle, comment.AuthorName].Value
                : translator[I18n.Mark("Feed.CommentBy"), comment.AuthorName].Value;
            var locked = post.IsProtected && (passwordGate?.IsLocked(post) ?? true);
            var commentUrl = LinkFor(permalink, comment.Id, discussion, locations);
            var reply = comment.ParentId is { } parent && locations.TryGetValue(parent, out var parentLocation) && parentLocation.ContentId == post.Id
                ? new FeedReply(StableId(site, post, parent), site.Absolute(LinkFor(permalink, parent, discussion, locations)))
                : new FeedReply(postLink, postLink);
            items.Add(new FeedItem(title, site.Absolute(commentUrl), comment.CreatedAt, comment.UpdatedAt, comment.AuthorName, [],
                locked ? lockedNotice : FeedHandler.Plain(comment.Body),
                locked ? $"<p>{Html.Escape(lockedNotice)} <a href=\"{Html.Escape(postLink)}\">{Html.Escape(postTitle)}</a></p>" : comment.Body)
            { StableId = StableId(site, post, comment.Id), ReplyTo = reply });
        }

        var page = owner is null ? router.FrontPage() : router.PermalinkFor(owner) ?? router.FrontPage();
        var suffix = atom ? FeedHandler.AtomSuffix : FeedHandler.RssSuffix;
        var channel = new FeedChannel(owner is null ? translator[I18n.Mark("Feed.SiteCommentsTitle"), site.Name].Value
            : translator[I18n.Mark("Feed.PostCommentsTitle"), Title(owner, translator)].Value, site.Absolute(page),
            site.Absolute(FeedHandler.FeedUrl(owner is null ? SitePrefix : page, suffix)), site.Description, site.Locale,
            items.Count > 0 ? items.Max(static item => item.Updated) : services.GetRequiredService<TimeProvider>().GetUtcNow(), items);
        var cache = owners.Values.Any(static item => item.IsProtected || !item.IsPublished || item.Type == MediaContentType.Name) ? "private, no-store" : "public,max-age=300";
        return Takeover.Handled(StaticResult.Create(http, atom ? FeedWriter.Atom(channel) : FeedWriter.Rss(channel),
            atom ? "application/atom+xml; charset=utf-8" : "application/rss+xml; charset=utf-8", cache));
    }

    internal static async ValueTask AppendHeadLinksAsync(StringBuilder html, IRequestContext request, SiteInfo site, IPermalinkRouter router, HookContext context)
    {
        var services = context.Services;
        if (services.GetService<ICommentStore>() is not { } comments)
            return;

        var translator = services.GetService<IStringLocalizer>() ?? I18n.Source;
        FeedHandler.Link(html, translator[I18n.Mark("Feed.SiteCommentsDiscovery"), site.Name].Value, SitePrefix + FeedHandler.RssSuffix);
        if (!request.IsSingular || request.Content is not { } owner || router.PermalinkFor(owner) is not { } permalink ||
            services.GetRequiredService<IContentTypeRegistry>().Find(owner.Type) is not { } type || !type.IsPublic && !request.IsAttachment)
        {
            return;
        }

        var token = context.CancellationToken;
        var open = type.Supports.HasFlag(ContentFeature.Comments) && owner.CommentsOpen;
        if (open && services.GetService<ISiteOptions>() is { } options)
            open = !CommentRules.IsAutoClosed(owner, (await options.DiscussionAsync(token)).AutoCloseDays, services.GetRequiredService<TimeProvider>());
        if (open || (await comments.CountsAsync([owner.Id], token)).GetValueOrDefault(owner.Id) > 0)
        {
            FeedHandler.Link(html, translator[I18n.Mark("Feed.PostCommentsDiscovery"), site.Name, Title(owner, translator)].Value,
                FeedHandler.FeedUrl(permalink, FeedHandler.RssSuffix));
        }
    }

    private static async ValueTask<Content?> ResolveOwnerAsync(RouteValues route, IContentStore contents, IContentTypeRegistry types,
        IPermalinkRouter router, HttpContext? http, HookContext context)
    {
        var query = ContentQuery.FromRoute(route) with { NoCache = true };
        var token = context.CancellationToken;
        var signedIn = http?.User.Identities.Any(static identity => identity.IsAuthenticated) == true;
        if (signedIn)
            query = query with { Statuses = [ContentStatus.Published, ContentStatus.Private, ContentStatus.Draft, ContentStatus.Pending, ContentStatus.Scheduled] };
        var page = await contents.QueryAsync(query, token);
        if (page.Items is not [var item, ..] || !route.Types.Contains(item.Type, StringComparer.Ordinal) ||
            (route.ContentId is { } id && item.Id != id) || (route.Slug is { } slug && item.Slug != slug) ||
            router.PermalinkFor(item) is not { } permalink ||
            !(route.ContentId == item.Id && route.Path == "/") &&
            PathString.FromUriComponent(permalink.Split('?', 2)[0]).Value?.TrimEnd('/') != route.Path.TrimEnd('/'))
        {
            return null;
        }

        if (item.Type == MediaContentType.Name)
        {
            return http is not null && context.Services.GetService<ISiteOptions>() is { } mediaOptions &&
                (await mediaOptions.MediaAsync(token)).AttachmentPagesEnabled && context.Services.GetService<IAttachmentPageAccess>() is { } access &&
                await access.FindAsync(item.Id, http.User, token) is not null ? item : null;
        }

        if (types.Find(item.Type)?.IsPublic != true)
            return null;

        if (item.IsPublished)
            return item;
        if (http is null || !signedIn || item.Status is not (ContentStatus.Private or ContentStatus.Draft or ContentStatus.Pending or ContentStatus.Scheduled) ||
            context.Services.GetService<IContentAuthorizer>() is not { } authorizer)
        {
            return null;
        }
        var operation = item.Status == ContentStatus.Private ? ContentOperation.Read : ContentOperation.Edit;
        return await authorizer.CanAsync(http.User, operation, item, token) ? item : null;
    }

    private static string LinkFor(string permalink, long commentId, DiscussionSettings discussion, IReadOnlyDictionary<long, CommentLocation> locations)
    {
        var page = locations.GetValueOrDefault(commentId)?.Page ?? 0;
        return CommentLinks.ForComment(permalink, commentId, discussion.Paginate && (discussion.DefaultLastPage || page > 1) ? page : 0);
    }

    private static string StableId(SiteInfo site, Content content, long commentId) => site.Absolute(CommentLinks.ForComment(
        string.Create(CultureInfo.InvariantCulture, $"/?{(content.Type switch { "page" => "page_id", MediaContentType.Name => "attachment_id", _ => "p" })}={content.Id}"), commentId));

    private static string Title(Content content, IStringLocalizer translator) => content.Status switch
    {
        ContentStatus.Private => translator[I18n.Mark("Feed.PrivateTitle"), content.Title].Value,
        _ when content.IsProtected => translator[I18n.Mark("Feed.ProtectedTitle"), content.Title].Value,
        _ => content.Title,
    };
}
