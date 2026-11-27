using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>独立的最新文章列表；查询、作者与特色图均按当前站点数据解析。</summary>
public sealed partial class LatestPostsBlock : BlockRenderer
{
    private const string RenderingKey = "netpress.latestPostsRendering";

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Services.GetService<IContentStore>() is not { } store)
            return Html.Empty;
        var block = context.Block;
        var query = BuildQuery(block);
        context.AddCacheTag(CacheTags.Type("post"));
        context.AddCacheTag(CacheTags.Terms);
        var posts = (await store.QueryAsync(query, context.CancellationToken).ConfigureAwait(false)).Items;
        if (posts.Count == 0 && context.Options.Preview)
            return Html.Empty;
        var translator = PostData.Translator(context.Services);
        var sanitizer = context.Sanitizer();
        var authors = new Dictionary<long, User>();
        var authorIds = posts.Where(static item => item.AuthorId.HasValue).Select(static item => item.AuthorId!.Value).Distinct().ToArray();
        if (block.GetBoolean("displayAuthor") && authorIds.Length > 0 && context.Services.GetService<IUserDirectory>() is { } users)
        {
            var page = await users.QueryAsync(new UserQuery { Ids = authorIds, PageSize = UserQuery.MaxPageSize }, context.CancellationToken).ConfigureAwait(false);
            foreach (var user in page.Items)
                authors[user.Id] = user;
            foreach (var id in authorIds)
                context.AddCacheTag("user:" + id.ToString(CultureInfo.InvariantCulture));
        }
        IReadOnlyList<FeaturedImage?>? featuredImages = null;
        if (block.GetBoolean("displayFeaturedImage"))
        {
            var size = block.GetString("featuredImageSizeSlug") ?? "thumbnail";
            if (context.Services.GetService<IFeaturedImageResolver>() is { } resolver)
            {
                featuredImages = await resolver.ResolveManyAsync(posts, new FeaturedImageResolveOptions
                {
                    Size = size,
                    AddCacheTag = context.AddCacheTag,
                }, context.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                var media = new Dictionary<long, MediaItem>();
                var mediaIds = posts.Where(static item => item.FeaturedMediaId.HasValue).Select(static item => item.FeaturedMediaId!.Value).Distinct().ToArray();
                var library = context.Services.GetService<IMediaLibrary>();
                if (mediaIds.Length > 0 && library is not null)
                {
                    var page = await library.QueryAsync(new MediaQuery { Ids = mediaIds, PageSize = MediaQuery.MaxPageSize }, context.CancellationToken).ConfigureAwait(false);
                    foreach (var image in page.Items)
                        media[image.Id] = image;
                    foreach (var id in mediaIds)
                        context.AddCacheTag("media:" + id.ToString(CultureInfo.InvariantCulture));
                }

                var fallback = new FeaturedImage?[posts.Count];
                for (var index = 0; index < posts.Count; index++)
                {
                    var item = posts[index];
                    var loaded = item.FeaturedMediaId is { } id ? media.GetValueOrDefault(id) : null;
                    fallback[index] = FeaturedImage.From(item, loaded, library is null ? null : library.UrlFor, size);
                }

                featuredImages = fallback;
            }
        }
        var grid = block.Attrs is { } attrs && attrs.TryGetProperty("layout", out var layout) && layout.ValueKind == JsonValueKind.Object &&
            layout.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "grid";
        var classes = "np-block-latest-posts np-block-latest-posts__list" + (grid ? " is-grid" : "") +
            (block.GetBoolean("displayPostDate") ? " has-dates" : "") + (block.GetBoolean("displayAuthor") ? " has-author" : "");
        if (grid && block.Attrs!.Value.GetProperty("layout").TryGetProperty("columnCount", out var columnCount) && columnCount.ValueKind == JsonValueKind.Number && columnCount.TryGetInt32(out var columns) && columns > 0)
        {
            classes += " columns-" + columns.ToString(CultureInfo.InvariantCulture);
            if (block.Attrs.Value.GetProperty("layout").TryGetProperty("minimumColumnWidth", out var minimum) && minimum.ValueKind == JsonValueKind.String && minimum.GetString()?.Length > 0)
                classes += " has-native-responsive-grid";
        }
        var html = new StringBuilder("<ul").Append(context.Wrapper(classes)).Append('>');
        for (var i = 0; i < posts.Count; i++)
        {
            var post = posts[i];
            context.AddCacheTag(CacheTags.Content(post.Id));
            if (PostData.Permalink(context, post) is not { } url)
                continue;
            var title = context.Services.GetService<IHooks>()?.Apply(ContentHooks.Title.For(post.Type), post.Title, post.Ref) ?? post.Title;
            if (title is "" or "0")
                title = translator["PageList.NoTitle"].Value;
            html.Append("<li>");
            if (featuredImages is not null && featuredImages[i] is { } image)
                AppendImage(image, url, title);
            html.Append("<a class=\"np-block-latest-posts__post-title\" href=\"").Append(Html.Escape(url)).Append("\">").Append(Html.Escape(title)).Append("</a>");
            if (block.GetBoolean("displayAuthor") && post.AuthorId is { } author && authors.TryGetValue(author, out var user) && user.DisplayName.Length > 0)
                html.Append("<div class=\"np-block-latest-posts__post-author\">").Append(Html.Escape(translator["LatestPosts.Byline", user.DisplayName].Value)).Append("</div>");
            if (block.GetBoolean("displayPostDate"))
            {
                var at = post.PublishedAt ?? post.CreatedAt;
                html.Append("<time class=\"np-block-latest-posts__post-date\" datetime=\"").Append(Html.Escape(PostData.MachineDate(context.Services, at))).Append("\">")
                    .Append(Html.Escape(await PostData.FormatDateAsync(context.Services, at, null, context.CancellationToken).ConfigureAwait(false))).Append("</time>");
            }
            if (block.GetBoolean("displayPostContent"))
            {
                var full = block.GetString("displayPostContentRadio") == "full_post";
                html.Append(full ? "<div class=\"np-block-latest-posts__post-full-content\">" : "<div class=\"np-block-latest-posts__post-excerpt\">");
                if (!string.IsNullOrEmpty(post.Password))
                {
                    html.Append(Html.Escape(translator["LatestPosts.PasswordProtected"].Value));
                }
                else if (full)
                {
                    var rendering = context.Context.GetValueOrDefault(RenderingKey) as IReadOnlySet<long> ?? new HashSet<long>();
                    if (!rendering.Contains(post.Id))
                    {
                        var itemContext = new Dictionary<string, object?>(context.Context, StringComparer.Ordinal);
                        foreach (var (key, value) in PostData.ContextFor(post))
                            itemContext[key] = value;
                        itemContext[RenderingKey] = new HashSet<long>(rendering) { post.Id };
                        html.Append((await context.RenderContentAsync(post.Body, itemContext).ConfigureAwait(false)).Value);
                    }
                }
                else if (!string.IsNullOrEmpty(post.Excerpt))
                {
                    var excerpt = sanitizer.SanitizeBlock(post.Excerpt);
                    if (context.Options.Preview)
                    {
                        using var excerptDocument = new HtmlParser().ParseDocument(excerpt);
                        html.Append(Html.Escape(excerptDocument.Body?.TextContent ?? ""));
                    }
                    else
                    {
                        html.Append(excerpt);
                    }
                }
                else
                {
                    var length = Math.Clamp(block.GetInt32("excerptLength", 55), 10, 100);
                    var (text, truncated) = Excerpt(post, context.Options.Preview ? 55 : length, translator["LatestPosts.WordCountType"].Value, sanitizer);
                    if (context.Options.Preview)
                    {
                        // 原生编辑器先取 REST 的缺省摘要，再按空格截词；访客按站点的词/字符口径截取。
                        if (truncated)
                            text += " […]";
                        var words = text.Trim().Split(' ');
                        truncated = length < words.Length;
                        text = truncated ? string.Join(' ', words.Take(length)) : text;
                    }
                    html.Append(Html.Escape(text));
                    if (truncated)
                    {
                        html.Append("… <a class=\"np-block-latest-posts__read-more\" href=\"").Append(Html.Escape(url)).Append("\" rel=\"noopener\">")
                            .Append(Html.Escape(translator["ContentBoundary.ReadMore"].Value)).Append("<span class=\"screen-reader-text\">")
                            .Append(Html.Escape(translator["ReadMore.ScreenReaderSuffix", title].Value)).Append("</span></a>");
                    }
                }
                html.Append("</div>");
            }
            html.Append("</li>\n");
        }
        return new Html(html.Append("</ul>\n").ToString());

        void AppendImage(FeaturedImage image, string url, string title)
        {
            var align = block.GetString("featuredImageAlign");
            html.Append("<div class=\"np-block-latest-posts__featured-image").Append(align is "left" or "center" or "right" ? " align" + align : "").Append("\">");
            var link = block.GetBoolean("addLinkToFeaturedImage");
            if (link)
                html.Append("<a href=\"").Append(Html.Escape(url)).Append("\" aria-label=\"").Append(Html.Escape(title)).Append("\">");
            html.Append("<img src=\"").Append(Html.Escape(image.Url)).Append("\" alt=\"").Append(Html.Escape(image.Alt)).Append('"');
            if (image.Width is { } width && width > 0)
                html.Append(" width=\"").Append(width.ToString(CultureInfo.InvariantCulture)).Append('"');
            if (image.Height is { } height && height > 0)
                html.Append(" height=\"").Append(height.ToString(CultureInfo.InvariantCulture)).Append('"');
            var style = new StringBuilder();
            foreach (var dimension in new[] { "Width", "Height" })
            {
                if (context.Attrs.TryGetProperty("featuredImageSize" + dimension, out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetDouble(out var px) && double.IsFinite(px) && px >= 0)
                    style.Append("max-").Append(dimension.ToLowerInvariant()).Append(':').Append(px.ToString(CultureInfo.InvariantCulture)).Append("px;");
            }
            if (style.Length > 0)
                html.Append(" style=\"").Append(style).Append('"');
            html.Append(" loading=\"lazy\" decoding=\"async\">");
            if (link)
                html.Append("</a>");
            html.Append("</div>");
        }
    }

    internal static ContentQuery BuildQuery(Block block)
    {
        var query = QueryBlock.Build(new QueryAttrs("post", block.GetInt32("postsToShow", 5), null, null, null, null, null,
            block.GetString("orderBy") ?? "date", block.GetString("order") ?? "desc", "ignore", false, false, null));
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attrs)
            return query;
        if (attrs.TryGetProperty("selectedAuthor", out var author) && author.ValueKind == JsonValueKind.Number && author.TryGetInt64(out var id) && id != 0)
            query = query with { AuthorId = id };
        if (attrs.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Array && categories.GetArrayLength() > 0)
        {
            var ids = categories.EnumerateArray().Where(static item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _))
                .Select(static item => item.GetProperty("id").GetInt64()).Distinct().ToArray();
            query = query with { TermFilters = [new TermFilter("category", [], ids.Length > 0 ? ids : [0L], IncludeChildren: false)] };
        }
        return query;
    }

    private static (string Text, bool Truncated) Excerpt(Content post, int length, string countType, IRichTextSanitizer sanitizer)
    {
        var source = new StringBuilder();
        foreach (var block in BlockVisibilitySupport.PublishedBlocks(post.Body.Blocks))
        {
            string[] names = block.Type == "core/pullquote" ? ["value", "citation"] : block.Type is "core/preformatted" or "core/verse" ? ["content"] : ["text", "html", "caption", "citation"];
            foreach (var name in names)
            {
                if (block.GetString(name) is { Length: > 0 } value)
                    source.Append(' ').Append(value);
            }
        }
        using var document = new HtmlParser().ParseDocument(sanitizer.SanitizeBlock(source.ToString()));
        var text = Spaces().Replace(document.Body?.TextContent ?? "", " ").Trim(' ');
        if (countType.StartsWith("characters", StringComparison.Ordinal))
        {
            var runes = text.EnumerateRunes().Take(length + 1).ToArray();
            return (string.Concat(runes.Take(length).Select(static rune => rune.ToString())), runes.Length > length);
        }
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return (string.Join(' ', words.Take(length)), words.Length > length);
    }

    [GeneratedRegex("[\\n\\r\\t ]+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
