using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>评论标题、字段、操作与分页叶子；所有输出共用父评论作用域。</summary>
public sealed class CommentPartBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var data = await CommentBlockData.ReadAsync(context).ConfigureAwait(false);
        if (!data.Visible)
            return Html.Empty;
        if (context.Block.Type == "core/comments-title")
            return await TitleAsync(context, data).ConfigureAwait(false);
        if (context.Block.Type.StartsWith("core/comments-pagination-", StringComparison.Ordinal))
            return await PaginationAsync(context, data).ConfigureAwait(false);
        var comment = await CommentBlockData.CurrentAsync(context, data).ConfigureAwait(false);
        if (comment is null)
            return Html.Empty;
        var translator = PostData.Translator(context.Services);
        var preview = context.Options.Preview || data.Example;
        string inner;
        switch (context.Block.Type)
        {
            case "core/comment-author-name":
                var name = comment.AuthorName.Length == 0 ? translator["CommentsBlock.Anonymous"].Value : comment.AuthorName;
                var authorUrl = CommentBlockData.SafeLink(comment.AuthorUrl);
                if (authorUrl.Length == 0 && comment.UserId is { } userId && context.Services.GetService<IUserDirectory>() is { } users)
                {
                    var authors = context.Context.GetValueOrDefault(PostAuthorReadScope.Key) as PostAuthorReadScope ?? new PostAuthorReadScope([userId]);
                    if (await authors.ReadAsync(context, userId).ConfigureAwait(false) is { } user)
                        authorUrl = CommentBlockData.SafeLink(context.Services.GetService<IPermalinkRouter>()?.AuthorArchiveFor(user.Slug));
                    context.AddCacheTag("user:" + userId.ToString(CultureInfo.InvariantCulture));
                }
                inner = context.Block.GetBoolean("isLink", true) && authorUrl.Length > 0 ? Link(authorUrl, Html.Escape(name), context, true) : Html.Escape(name);
                break;
            case "core/comment-date":
                var format = context.Block.GetString("format");
                var date = data.Example ? translator["CommentsBlock.Date"].Value : await PostData.FormatDateAsync(context.Services, comment.CreatedAt, format == "human-diff" ? null : format,
                    context.CancellationToken, format == "human-diff" ? format : context.Block.GetString("wpDateFormat")).ConfigureAwait(false);
                inner = context.Block.GetBoolean("isLink", true) ? Link(await data.LinkAsync(context, comment).ConfigureAwait(false), Html.Escape(date), context) : Html.Escape(date);
                inner = "<time datetime=\"" + Html.Escape(PostData.MachineDate(context.Services, comment.CreatedAt)) + "\">" + inner + "</time>";
                break;
            case "core/comment-content":
                if (comment.Body.Length == 0)
                    return Html.Empty;
                inner = Body(context, comment.Body);
                if (comment.Status == NetPress.Comments.CommentStatus.Pending)
                    inner = "<p><em class=\"comment-awaiting-moderation\">" + Html.Escape(translator["Comments.YourCommentIsAwaitingModeration"].Value) + "</em></p>" + inner;
                break;
            case "core/comment-edit-link":
                var principal = context.Services.GetService<ICurrentUser>()?.Principal;
                if (!preview && (principal is null || context.Services.GetService<ICapabilityChecker>() is not { } capabilities ||
                    !await capabilities.HasAsync(principal, Capabilities.CommentsModerate, context.CancellationToken).ConfigureAwait(false)))
                {
                    return Html.Empty;
                }

                inner = Link(preview ? "#comment-edit-preview" : "/admin/comments/" + comment.Id.ToString(CultureInfo.InvariantCulture), Html.Escape(translator["Common.Edit"].Value), context);
                break;
            case "core/comment-reply-link":
                var depth = context.Context.GetValueOrDefault(CommentBlockData.DepthKey) as int? ?? 1;
                if (!preview && (data.Content is null || depth >= data.Depth ||
                    !await PostCommentsData.Scope(context).IsOpenAsync(context, data.Content).ConfigureAwait(false)))
                {
                    return Html.Empty;
                }

                var page = (await data.PageAsync(context).ConfigureAwait(false)).Page;
                var href = preview ? "#comment-reply-preview" : data.ReplyLink(comment, page);
                var needsLogin = !preview && data.Settings.RequireLogin &&
                    context.Services.GetService<ICurrentUser>()?.Principal.Identities.Any(identity => identity.IsAuthenticated) != true;
                if (needsLogin)
                    href = QueryHelpers.AddQueryString("/account/login", "returnUrl", href);
                var label = Html.Escape(translator["CommentsBlock.ReplyTo", comment.AuthorName].Value);
                var replyAttributes = !preview && !needsLogin && data.Content is { } owner
                    ? string.Create(CultureInfo.InvariantCulture, $" data-np-reply-link=\"{comment.Id}\" data-np-reply-content=\"{owner.Id}\" data-np-reply-title=\"{label}\"")
                    : "";
                inner = "<a class=\"comment-reply-link\" href=\"" + Html.Escape(href) + "\" aria-label=\"" + label + "\"" + replyAttributes + ">" + Html.Escape(translator["Comments.Reply"].Value) + "</a>";
                break;
            default:
                return Html.Empty;
        }
        var classes = "np-" + context.Block.Type[5..] + " wp-block-" + context.Block.Type[5..];
        if (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align)
            classes += " " + align;
        return new Html("<div" + context.Wrapper(classes) + ">" + inner + "</div>\n");
    }

    private static async Task<Html> TitleAsync(BlockRenderContext context, CommentBlockData data)
    {
        var count = await data.CountAsync(context).ConfigureAwait(false);
        if (count == 0 && !context.Options.Preview && !data.Example)
            return Html.Empty;
        if (data.Content is null)
            count = CommentBlockData.Flatten(CommentBlockData.Samples(context, data.Settings)).Count();
        var translator = PostData.Translator(context.Services);
        var rawTitle = data.Content?.Title ?? (data.Example ? translator["CommentsBlock.ExamplePost"].Value : translator["CommentsBlock.SamplePost"].Value);
        if (data.Content is { } content)
            rawTitle = context.Services.GetService<IHooks>()?.Apply(ContentHooks.Title.For(content.Type), rawTitle, content.Ref) ?? rawTitle;
        var title = CommentBlockData.Inline(context, rawTitle);
        var showTitle = context.Block.GetBoolean("showPostTitle", true);
        var showCount = context.Block.GetBoolean("showCommentsCount", true);
        var key = showCount ? showTitle ? count == 1 ? NetPress.Localization.I18n.Mark("CommentsBlock.OneTo") : NetPress.Localization.I18n.Mark("CommentsBlock.CountTo") : count == 1 ? NetPress.Localization.I18n.Mark("CommentsBlock.One") : NetPress.Localization.I18n.Mark("CommentsBlock.Count")
            : showTitle ? count == 1 ? NetPress.Localization.I18n.Mark("CommentsBlock.ResponseTo") : NetPress.Localization.I18n.Mark("CommentsBlock.ResponsesTo") : count == 1 ? NetPress.Localization.I18n.Mark("CommentsBlock.Response") : NetPress.Localization.I18n.Mark("CommentsBlock.Responses");
        var value = translator[key, count.ToString("N0", CultureInfo.CurrentCulture), title].Value;
        var tag = context.Block.GetInt32("level", 2) is >= 1 and <= 6 and var level ? "h" + level.ToString(CultureInfo.InvariantCulture) : "p";
        var classes = "np-comments-title wp-block-comments-title";
        if (TextBlockClasses.For(context.Block.GetString("textAlign")) is { } align)
            classes += " " + align;
        var wrapper = context.WrapperAttributes with { Id = context.WrapperAttributes.Id ?? "comments" };
        return new Html("<" + tag + wrapper.ToAttributes(classes) + ">" + value + "</" + tag + ">\n");
    }

    private static async Task<Html> PaginationAsync(BlockRenderContext context, CommentBlockData data)
    {
        var page = await data.PageAsync(context).ConfigureAwait(false);
        var total = page.PageSize > 0 ? (int)Math.Ceiling(page.Total / (double)page.PageSize) : 1;
        var preview = context.Options.Preview;
        if (!preview && (!data.Settings.Paginate || total <= 1))
            return Html.Empty;
        var translator = PostData.Translator(context.Services);
        var classes = "wp-block-" + context.Block.Type[5..];
        if (context.Block.Type == "core/comments-pagination-numbers")
        {
            if (preview)
                return new Html("<div" + context.Wrapper(classes) + "><span class=\"page-numbers current\" aria-current=\"page\">1</span> <a class=\"page-numbers\" href=\"#comments-page-preview\">2</a> <span class=\"page-numbers dots\">…</span> <a class=\"page-numbers\" href=\"#comments-page-preview\">4</a></div>");
            var html = new StringBuilder("<div").Append(context.Wrapper(classes)).Append('>');
            var chosen = new SortedSet<int> { 1, total };
            for (var number = Math.Max(1L, page.Page - 2L); number <= Math.Min(total, page.Page + 2L); number++)
                chosen.Add((int)number);
            var previous = 0;
            foreach (var number in chosen)
            {
                if (previous > 0 && number > previous + 1)
                    html.Append("<span class=\"page-numbers dots\">…</span>");
                if (number == page.Page)
                    html.Append("<span class=\"page-numbers current\" aria-current=\"page\">").Append(number.ToString(CultureInfo.CurrentCulture)).Append("</span>");
                else
                    html.Append("<a class=\"page-numbers\" href=\"").Append(Html.Escape(data.PageLink(number))).Append("\">").Append(number.ToString(CultureInfo.CurrentCulture)).Append("</a>");
                previous = number;
            }
            return new Html(html.Append("</div>").ToString());
        }
        var next = context.Block.Type.EndsWith("-next", StringComparison.Ordinal);
        if (!preview && (next ? page.Page >= total : page.Page <= 1))
            return Html.Empty;
        var label = context.Block.GetString("label");
        label = label is null or "" ? translator[next ? NetPress.Localization.I18n.Mark("CommentsBlock.NewerComments") : NetPress.Localization.I18n.Mark("CommentsBlock.OlderComments")].Value : label;
        var arrow = context.Context.GetValueOrDefault("comments/paginationArrow") as string ?? "none";
        var symbol = arrow == "arrow" ? next ? "→" : "←" : arrow == "chevron" ? next ? "»" : "«" : "";
        var content = CommentBlockData.Inline(context, label);
        if (symbol.Length > 0)
        {
            var icon = "<span class=\"wp-block-comments-pagination-" + (next ? "next" : "previous") + "-arrow is-arrow-" + arrow + "\" aria-hidden=\"true\">" + symbol + "</span>";
            content = next ? content + icon : icon + content;
        }
        var href = preview ? "#comments-page-preview" : data.PageLink(page.Page + (next ? 1 : -1));
        return new Html("<a" + context.Wrapper(classes) + " href=\"" + Html.Escape(href) + "\">" + content + "</a>");
    }

    private static string Link(string href, string label, BlockRenderContext context, bool author = false)
    {
        href = CommentBlockData.SafeLink(href);
        if (href.Length == 0)
            return label;
        var blank = context.Block.GetString("linkTarget") == "_blank";
        return "<a href=\"" + Html.Escape(href) + "\"" + (blank ? " target=\"_blank\"" : "") +
            (author || blank ? " rel=\"" + (author ? "external nofollow ugc" : "") + (blank ? " noopener noreferrer" : "") + "\"" : "") + ">" + label + "</a>";
    }

    internal static string Body(BlockRenderContext context, string source)
    {
        // 先清洗再把换行转成段落；不把原始评论 HTML 写进输出。
        var safe = CommentBlockData.Inline(context, source).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return string.Concat(safe.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(value => "<p>" + value.Replace("\n", "<br>", StringComparison.Ordinal) + "</p>"));
    }
}
