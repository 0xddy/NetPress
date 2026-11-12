using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>按发布时间和 ID 查找当前文章前后的链接，支持直接共有术语和私密文章权限。</summary>
public sealed class PostNavigationLinkBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var direction = context.Block.GetString("type") ?? "next";
        if (direction is not ("next" or "previous"))
            return Html.Empty;
        var previous = direction == "previous";
        var translator = PostData.Translator(context.Services);
        var custom = context.Block.GetString("label");
        var label = custom is null or "" or "0" ? null : custom;
        var sanitizer = context.Services.GetService<IRichTextSanitizer>() ?? new RichTextSanitizer();
        var showTitle = context.Block.GetBoolean("showTitle");
        var arrow = context.Block.GetString("arrow") switch
        {
            "arrow" => previous ? "←" : "→",
            "chevron" => previous ? "«" : "»",
            _ => string.Empty,
        };
        var defaultLabel = translator[previous ? NetPress.Localization.I18n.Mark("PostNavigation.Previous") : NetPress.Localization.I18n.Mark("PostNavigation.Next")].Value;
        var classes = "np-block-post-navigation-link post-navigation-link-" + direction;
        var align = context.Block.GetString("textAlign");
        if (align is "left" or "center" or "right")
            classes += " has-text-align-" + align;
        var wrapper = context.Wrapper(classes);
        if (context.Options.Preview || context.Options.UseTemplateExamples && PostData.ContentId(context.Context) is null)
        {
            var previewLabel = label is null ? Html.Escape(defaultLabel) : QuoteBlock.SanitizeCitation(label, sanitizer);
            if (label is null && showTitle)
            {
                previewLabel = context.Options.UseTemplateExamples ? string.Empty : Html.Escape(translator[previous
                    ? NetPress.Localization.I18n.Mark("PostNavigation.PreviousPrefix") : NetPress.Localization.I18n.Mark("PostNavigation.NextPrefix")].Value);
            }
            var preview = "<a>" + previewLabel + "</a>" + (showTitle ? " <a href=\"#post-navigation-pseudo-link\">" + Html.Escape(translator["PostNavigation.ExampleTitle"].Value) + "</a>" : string.Empty);
            return new Html("<div" + wrapper + ">" + WithArrow(preview, arrow, previous, context.Block.GetString("arrow")) + "</div>\n");
        }
        var request = context.Services.GetService<IRequestContext>();
        if (request?.IsSingular != true)
            return Html.Empty;
        var current = await PostData.CurrentAsync(context).ConfigureAwait(false);
        if (current is null)
            return new Html("<div" + wrapper + "></div>\n");
        var isAttachment = request.IsAttachment && request.Content?.Id == current.Id;
        if (isAttachment && request.Attachment?.AttachedTo is { } parentId)
            current = current with { ParentId = parentId };
        context.AddCacheTag(CacheTags.Type(current.Type));
        var taxonomy = context.Block.GetString("taxonomy") ?? string.Empty;
        if (taxonomy.Length > 0)
            context.AddCacheTag(CacheTags.Terms);
        var needsDate = label?.Contains("%date", StringComparison.Ordinal) == true;
        var scope = context.Context.GetValueOrDefault(PostNavigationReadScope.Key) as PostNavigationReadScope ?? new PostNavigationReadScope();
        var target = await scope.ReadAsync(context, current, previous, taxonomy, isAttachment, needsDate).ConfigureAwait(false);
        if (target is null)
            return new Html("<div" + wrapper + "></div>\n");
        context.AddCacheTag("content:" + target.Item.Id.ToString(CultureInfo.InvariantCulture));
        var router = context.Services.GetService<IPermalinkRouter>();
        var url = target.Content is { } full ? router?.PermalinkFor(full) : router?.PermalinkFor(target.Item.Type, target.Item.Slug);
        if (string.IsNullOrEmpty(url))
            return new Html("<div" + wrapper + "></div>\n");
        var title = target.Item.Title.Length == 0 ? translator[previous ? NetPress.Localization.I18n.Mark("PostNavigation.PreviousPost") : NetPress.Localization.I18n.Mark("PostNavigation.NextPost")].Value : target.Item.Title;
        title = context.Services.GetService<IHooks>()?.Apply(ContentHooks.Title.For(target.Item.Type), title, new ContentRef(target.Item.Id, target.Item.Type)) ?? title;
        var safeLabel = label is null ? Html.Escape(defaultLabel) : QuoteBlock.SanitizeCitation(label, sanitizer);
        var link = safeLabel;
        var outside = string.Empty;
        if (showTitle)
        {
            if (context.Block.GetBoolean("linkLabel"))
            {
                var prefix = label is null ? Html.Escape(translator[previous ? NetPress.Localization.I18n.Mark("PostNavigation.PreviousPrefix") : NetPress.Localization.I18n.Mark("PostNavigation.NextPrefix")].Value) : safeLabel;
                link = "<span class=\"post-navigation-link__label\">" + prefix + "</span> <span class=\"post-navigation-link__title\">%title</span>";
            }
            else
            {
                link = "%title";
                if (label is not null && arrow.Length == 0)
                    outside = "<span class=\"post-navigation-link__label\">" + safeLabel + "</span> ";
            }
        }
        link = link.Replace("%title", Html.Escape(title), StringComparison.Ordinal);
        if (link.Contains("%date", StringComparison.Ordinal))
        {
            var dated = target.Content ?? (context.Services.GetService<IContentStore>() is { } store ? await store.GetAsync(target.Item.Id, context.CancellationToken).ConfigureAwait(false) : null);
            if (dated is not null)
                link = link.Replace("%date", Html.Escape(await PostData.FormatDateAsync(context.Services, dated.PublishedAt ?? dated.CreatedAt, null, context.CancellationToken).ConfigureAwait(false)), StringComparison.Ordinal);
        }
        var anchor = "<a href=\"" + Html.Escape(url) + "\" rel=\"" + (previous ? "prev" : "next") + "\">" + link + "</a>";
        return new Html("<div" + wrapper + ">" + outside + WithArrow(anchor, arrow, previous, context.Block.GetString("arrow")) + "</div>\n");
    }

    private static string WithArrow(string link, string arrow, bool previous, string? style)
    {
        if (arrow.Length == 0)
            return link;
        var span = "<span class=\"np-block-post-navigation-link__arrow-" + (previous ? "previous" : "next") + " is-arrow-" + style + "\" aria-hidden=\"true\">" + arrow + "</span>";
        return previous ? span + link : link + span;
    }
}

internal sealed record PostNavigationTarget(ContentOutline Item, Content? Content);

/// <summary>同一渲染内复用邻接查询，不跨身份或发布状态缓存。</summary>
internal sealed class PostNavigationReadScope
{
    internal const string Key = "netpress.postNavigationReadScope";
    private readonly Dictionary<(long Id, string Type, DateTimeOffset Date, long? Parent, bool Previous, string Taxonomy, bool Attachment, bool DateNeeded), Task<PostNavigationTarget?>> _reads = [];

    internal Task<PostNavigationTarget?> ReadAsync(BlockRenderContext context, Content current, bool previous, string taxonomy, bool attachment, bool dateNeeded)
    {
        var key = (current.Id, current.Type, current.PublishedAt ?? current.CreatedAt, current.ParentId, previous, taxonomy, attachment, dateNeeded);
        if (!_reads.TryGetValue(key, out var task))
            _reads[key] = task = ReadCoreAsync(context, current, previous, taxonomy, attachment, dateNeeded);
        return task;
    }

    private static async Task<PostNavigationTarget?> ReadCoreAsync(BlockRenderContext context, Content current, bool previous, string taxonomy, bool attachment, bool dateNeeded)
    {
        if (context.Services.GetService<IContentStore>() is not { } store)
            return null;
        if (attachment)
        {
            return previous && current.ParentId is > 0 &&
                await store.GetAsync(current.ParentId.Value, context.CancellationToken).ConfigureAwait(false) is { } parent ? Target(parent) : null;
        }
        IReadOnlyList<TermFilter> filters = [];
        if (taxonomy.Length > 0)
        {
            if (context.Services.GetService<ITaxonomyRegistry>()?.Find(taxonomy) is null)
                return null;
            var termsScope = context.Context.GetValueOrDefault(PostTermsReadScope.Key) as PostTermsReadScope ?? new PostTermsReadScope([]);
            var terms = await termsScope.ReadAsync(context, current.Id).ConfigureAwait(false);
            if (terms.GetValueOrDefault(taxonomy) is not { Count: > 0 } assigned)
                return null;
            filters = [new TermFilter(taxonomy, [], [.. assigned.Select(static term => term.Id)], IncludeChildren: false)];
        }
        var statuses = new List<string> { ContentStatus.Published };
        long? privateAuthor = null;
        if (context.Services.GetService<ICurrentUser>() is { IsAuthenticated: true } user)
        {
            var type = context.Services.GetService<IContentTypeRegistry>()?.Find(current.Type);
            var canReadPrivate = user.Principal.IsSystem() || (context.Services.GetService<ICapabilityChecker>() is { } capabilities
                && await capabilities.HasAsync(user.Principal, Capabilities.Content(type?.EffectiveCapabilityType ?? current.Type, Capabilities.ReadPrivate), context.CancellationToken).ConfigureAwait(false));
            if (canReadPrivate || user.Id is not null)
            {
                statuses.Add(ContentStatus.Private);
                privateAuthor = canReadPrivate ? null : user.Id;
            }
        }
        var cursor = new ContentCursor(current.PublishedAt ?? current.CreatedAt, current.Id);
        var query = new ContentQuery
        {
            Types = [current.Type],
            Statuses = statuses,
            PageSize = 1,
            PrivateAuthorId = privateAuthor,
            PublishedBeforeCursor = previous ? cursor : null,
            PublishedAfterCursor = previous ? null : cursor,
            Order = previous ? ContentOrder.PublishedDescending : ContentOrder.PublishedAscending,
            TermFilters = filters,
        };
        if (!dateNeeded && store is IContentOutlineStore outlines && context.Services.GetService<IPermalinkRouter>() is ISlugPermalinkRouter router && router.CanLinkBySlug(current.Type))
        {
            var page = await outlines.QueryOutlineAsync(query, context.CancellationToken).ConfigureAwait(false);
            return page.Items.Count > 0 ? new PostNavigationTarget(page.Items[0], null) : null;
        }
        var result = await store.QueryAsync(query, context.CancellationToken).ConfigureAwait(false);
        return result.Items.Count > 0 ? Target(result.Items[0]) : null;
    }

    private static PostNavigationTarget Target(Content content) => new(new ContentOutline(content.Id, content.ParentId, content.Type, content.Slug, content.Title), content);
}
