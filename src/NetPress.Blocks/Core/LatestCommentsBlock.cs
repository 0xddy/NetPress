using System.Globalization;
using System.Text;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Routing;
using NetPress.Settings;

namespace NetPress.Blocks;

/// <summary>全站最新评论，先按公开内容过滤再取数量，批量读取文章、位置、作者与头像。</summary>
public sealed class LatestCommentsBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var translator = PostData.Translator(context.Services);
        var avatar = context.Block.GetBoolean("displayAvatar", true);
        var date = context.Block.GetBoolean("displayDate", true);
        var mode = context.Block.GetString("displayContent") ?? "excerpt";
        if (context.Block.GetString("displayContent") is null && context.Attrs.TryGetProperty("displayExcerpt", out var old) && old.ValueKind is JsonValueKind.True or JsonValueKind.False)
            mode = old.GetBoolean() ? "excerpt" : "none";
        var classes = "np-block-latest-comments wp-block-latest-comments" + (avatar ? " has-avatars" : "") + (date ? " has-dates" : "") + (mode != "none" ? " has-excerpts" : "");
        context.AddCacheTag(CacheTags.Comments);
        context.AddCacheTag(CacheTags.Settings(DiscussionSettings.Key));
        context.AddCacheTag(CacheTags.Settings(GeneralSettings.Key));
        var publicTypes = context.Services.GetService<IContentTypeRegistry>()?.All.Where(value => value.IsPublic).Select(value => value.Name).ToArray() ?? [];
        foreach (var type in publicTypes)
            context.AddCacheTag(CacheTags.Type(type));
        if (publicTypes.Length == 0 || context.Services.GetService<ICommentStore>() is not { } store ||
            context.Services.GetService<IContentStore>() is not { } contents || context.Services.GetService<IPermalinkRouter>() is not { } router)
        {
            return Empty();
        }

        var size = Math.Clamp(context.Block.GetInt32("commentsToShow", 5), 1, 100);
        var result = await store.QueryAsync(new CommentQuery
        {
            Statuses = [CommentStatus.Approved],
            ContentStatuses = [ContentStatus.Published],
            ContentTypes = publicTypes,
            Order = CommentOrder.NewestFirst,
            PageSize = size
        }, context.CancellationToken).ConfigureAwait(false);
        if (result.Items.Count == 0)
            return Empty();
        var ids = result.Items.Select(value => value.ContentId).Distinct().ToArray();
        var ownerPage = await contents.QueryAsync(new ContentQuery { Ids = ids, Types = publicTypes, Statuses = [ContentStatus.Published], PageSize = ids.Length, NoCache = context.Options.Preview }, context.CancellationToken).ConfigureAwait(false);
        var owners = ownerPage.Items.Where(value => ids.Contains(value.Id) && value.IsPublished && publicTypes.Contains(value.Type)).DistinctBy(value => value.Id).ToDictionary(value => value.Id);
        var settings = context.Services.GetService<ISiteOptions>() is { } options ? await options.DiscussionAsync(context.CancellationToken).ConfigureAwait(false) : new DiscussionSettings();
        IReadOnlyDictionary<long, CommentLocation> locations = new Dictionary<long, CommentLocation>();
        if (settings.Paginate && store is ICommentLocationStore locator)
        {
            locations = await locator.LocateAsync(new CommentLocationQuery([.. result.Items.Select(value => value.Id)], settings.CommentsPerPage)
            { Threaded = CommentRules.ThreadDepth(settings) > 1, ChronologicalPages = true, IncludeOwnPending = !context.Options.Preview, UseAncestorDateFallback = true }, context.CancellationToken).ConfigureAwait(false);
        }

        var authors = new PostAuthorReadScope([.. result.Items.Where(value => value.UserId.HasValue).Select(value => value.UserId!.Value).Distinct()]);
        var avatars = new AvatarReadScope();
        var html = new StringBuilder("<ol").Append(context.Wrapper(classes)).Append('>');
        var emitted = 0;
        foreach (var comment in result.Items)
        {
            if (!owners.TryGetValue(comment.ContentId, out var owner) || CommentBlockData.SafeLink(router.PermalinkFor(owner)) is not { Length: > 0 } permalink)
                continue;
            context.AddCacheTag(CacheTags.Content(owner.Id));
            if (!context.Options.Preview && context.Services.GetService<ICommentPendingAccess>() is { } access)
                permalink = access.Preserve(permalink, owner.Id);
            var page = locations.GetValueOrDefault(comment.Id)?.Page;
            var url = CommentLinks.ForComment(permalink, comment.Id, settings.Paginate && page.HasValue && (settings.DefaultLastPage || page > 1) ? page.Value : 0);
            html.Append("<li class=\"wp-block-latest-comments__comment\">");
            if (avatar)
            {
                var definition = context.Services.GetService<IBlockRegistry>()?.Find("core/avatar");
                if (definition is not null)
                {
                    var block = CommentBlockData.Block("core/avatar", "recent-avatar-" + comment.Id.ToString(CultureInfo.InvariantCulture), new { size = 48, isLink = false });
                    var values = new Dictionary<string, object?> { [BlockContextKeys.CommentId] = comment.Id, [BlockContextKeys.Comment] = comment, [PostAuthorReadScope.Key] = authors, [AvatarReadScope.Key] = avatars };
                    var avatarContext = new BlockRenderContext(block, definition, [], values, context.Services, context.CancellationToken,
                        options: context.Options with { Preview = false });
                    var image = await new AvatarBlock().RenderAsync(avatarContext).ConfigureAwait(false);
                    foreach (var tag in avatarContext.CacheTags)
                        context.AddCacheTag(tag);
                    using var document = new HtmlParser().ParseDocument(image.Value);
                    if (document.QuerySelector("img") is { } img)
                    {
                        img.SetAttribute("class", (img.GetAttribute("class") ?? "") + " wp-block-latest-comments__comment-avatar");
                        html.Append(img.OuterHtml);
                    }
                }
            }
            var authorUrl = CommentBlockData.SafeLink(comment.AuthorUrl);
            if (authorUrl.Length == 0 && comment.UserId is { } userId)
            {
                if (await authors.ReadAsync(context, userId).ConfigureAwait(false) is { } user)
                    authorUrl = CommentBlockData.SafeLink(router.AuthorArchiveFor(user.Slug));
                context.AddCacheTag("user:" + userId.ToString(CultureInfo.InvariantCulture));
            }
            var authorName = Html.Escape(comment.AuthorName.Length == 0 ? translator["CommentsBlock.Anonymous"].Value : comment.AuthorName);
            var author = authorUrl.Length > 0 ? "<a class=\"wp-block-latest-comments__comment-author\" href=\"" + Html.Escape(authorUrl) + "\">" + authorName + "</a>"
                : "<span class=\"wp-block-latest-comments__comment-author\">" + authorName + "</span>";
            var title = context.Services.GetService<IHooks>()?.Apply(ContentHooks.Title.For(owner.Type), owner.Title, owner.Ref) ?? owner.Title;
            var titleHtml = CommentBlockData.Inline(context, title.Length == 0 ? translator["BreadcrumbsBlock.NoTitle"].Value : title);
            var post = "<a class=\"wp-block-latest-comments__comment-link\" href=\"" + Html.Escape(url) + "\">" + titleHtml + "</a>";
            html.Append("<article><footer class=\"wp-block-latest-comments__comment-meta\">").Append(translator["LatestCommentsBlock.AuthorOnPost", author, post].Value);
            if (date)
            {
                html.Append("<time datetime=\"").Append(Html.Escape(PostData.MachineDate(context.Services, comment.CreatedAt))).Append("\" class=\"wp-block-latest-comments__comment-date\">")
                .Append(Html.Escape(await PostData.FormatDateAsync(context.Services, comment.CreatedAt, null, context.CancellationToken).ConfigureAwait(false))).Append("</time>");
            }

            html.Append("</footer>");
            if (mode != "none")
            {
                var locked = context.Services.GetService<IContentPasswordGate>()?.IsLocked(owner) ?? owner.IsProtected;
                var body = locked ? Html.Escape(translator["LatestCommentsBlock.PasswordProtected"].Value) : mode == "full" ? comment.Body : Excerpt(context, comment.Body);
                html.Append("<div class=\"wp-block-latest-comments__comment-excerpt\">").Append(CommentPartBlock.Body(context, body)).Append("</div>");
            }
            html.Append("</article></li>");
            emitted++;
        }
        return emitted == 0 ? Empty() : new Html(html.Append("</ol>\n").ToString());

        Html Empty() => new("<div" + context.Wrapper(classes + " no-comments") + ">" + Html.Escape(translator["LatestCommentsBlock.Empty"].Value) + "</div>\n");
    }

    private static string Excerpt(BlockRenderContext context, string source)
    {
        using var document = new HtmlParser().ParseDocument(source);
        var words = (document.Body?.TextContent ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (PostData.Translator(context.Services)["LatestPosts.WordCountType"].Value.StartsWith("characters", StringComparison.Ordinal))
        {
            var runes = string.Join(' ', words).EnumerateRunes().Take(21).ToArray();
            return Html.Escape(string.Concat(runes.Take(20).Select(value => value.ToString())) + (runes.Length > 20 ? "…" : ""));
        }
        return Html.Escape(string.Join(' ', words.Take(20)) + (words.Length > 20 ? "…" : ""));
    }
}
