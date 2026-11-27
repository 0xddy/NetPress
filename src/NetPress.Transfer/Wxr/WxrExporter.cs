using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Sites;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Transfer.Wxr;

/// <summary><see cref="IWxrExporter"/> 的实现：照 WordPress export.php 的输出一项项写（<c>XmlWriter</c> 流式，CDATA 里的 <c>]]&gt;</c> 拆开）。</summary>
public sealed class WxrExporter : IWxrExporter, IWordPressBlockWriter
{
    private const int PageSize = ContentQuery.MaxPageSize;

    private readonly IContentStore _contents;
    private readonly ITermStore _terms;
    private readonly IUserDirectory _users;
    private readonly ICommentStore? _comments;
    private readonly IMediaLibrary? _media;
    private readonly IContentTypeRegistry _types;
    private readonly ITaxonomyRegistry _taxonomies;
    private readonly IBlockRenderer _blocks;
    private readonly HtmlBlockConverter _projectionConverter = new();
    private static readonly BlockRenderOptions SavedRenderOptions = new() { ProcessShortcodes = false };
    private readonly IPermalinkRouter _router;
    private readonly ISiteInfo _site;
    private readonly TimeProvider _time;
    private readonly ILogger<WxrExporter> _logger;
    private readonly IRichTextSanitizer? _richText;
    private readonly IEditorNoteStore? _editorNotes;
    private readonly IBlockRegistry? _registry;

    /// <summary>创建导出器。</summary>
    /// <param name="contents">内容存储。</param>
    /// <param name="terms">术语存储。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="taxonomies">分类法注册表。</param>
    /// <param name="blocks">区块渲染（正文输出成 HTML）。</param>
    /// <param name="router">固定链接（<c>link</c>）。</param>
    /// <param name="site">站点信息（名称、地址、时区）。</param>
    /// <param name="time">时钟（<c>pubDate</c>）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="comments">评论存储；评论模块没启用时没有。</param>
    /// <param name="media">媒体库；没有媒体子系统时附件只有内容行。</param>
    /// <param name="richText">现有富文本清洗器；独立调用未提供时脚注按字面编码。</param>
    /// <param name="editorNotes">私有编辑批注；与普通评论分开读取，导出仍用原生 note 类型。</param>
    /// <param name="registry">区块注册表，用于区分仍可用的插件块和需要保留原生分隔符的未知块。</param>
    public WxrExporter(IContentStore contents, ITermStore terms, IUserDirectory users, IContentTypeRegistry types, ITaxonomyRegistry taxonomies, IBlockRenderer blocks, IPermalinkRouter router, ISiteInfo site, TimeProvider time, ILogger<WxrExporter> logger, ICommentStore? comments = null, IMediaLibrary? media = null, IRichTextSanitizer? richText = null, IEditorNoteStore? editorNotes = null, IBlockRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(taxonomies);
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _contents = contents;
        _terms = terms;
        _users = users;
        _types = types;
        _taxonomies = taxonomies;
        _blocks = blocks;
        _router = router;
        _site = site;
        _time = time;
        _logger = logger;
        _comments = comments;
        _media = media;
        _richText = richText;
        _editorNotes = editorNotes;
        _registry = registry;
    }

    /// <inheritdoc />
    public async Task<int> ExportAsync(Stream output, WxrExportOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        var types = ResolveTypes(options);
        var site = _site.Current;
        var zone = TimeZones.Resolve(site.TimeZone);

        // 第一遍游标分批扫描轻量元数据（作者 ID、术语与查询块依赖），不把全部正文和评论驻留在内存中。
        var authorIds = new HashSet<long>();
        var exportedTerms = new Dictionary<long, Term>();
        var queryReferencedTermIds = new HashSet<long>();
        foreach (var type in types)
        {
            var query = BuildQuery(type, options, zone);
            await foreach (var batch in QueryBatchesAsync(query, cancellationToken).ConfigureAwait(false))
            {
                foreach (var content in batch)
                {
                    if (content.AuthorId is { } authorId)
                    {
                        authorIds.Add(authorId);
                    }

                    foreach (var block in content.Body.Flatten())
                    {
                        if (block.Type == "core/avatar" && AvatarTransfer.UserId(block) is > 0 and var avatarUserId)
                        {
                            authorIds.Add(avatarUserId);
                        }
                        else if (block.Type == "core/query")
                        {
                            foreach (var referencedAuthor in QueryTransfer.ReferencedAuthors(block))
                            {
                                authorIds.Add(referencedAuthor);
                            }
                            foreach (var referencedTerm in await QueryTransfer.ReferencedTermsAsync(block, _terms, cancellationToken).ConfigureAwait(false))
                            {
                                queryReferencedTermIds.Add(referencedTerm);
                            }
                        }
                    }

                    if (_comments is not null)
                    {
                        await CollectCommentAuthorsAsync(content.Id, authorIds, cancellationToken).ConfigureAwait(false);
                    }
                    if (_editorNotes is not null)
                    {
                        await CollectEditorNoteAuthorsAsync(content.Id, authorIds, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (!options.IsAll && batch.Count > 0)
                {
                    var batchTerms = await _terms.ForContentsAsync([.. batch.Select(static c => c.Id)], cancellationToken).ConfigureAwait(false);
                    foreach (var term in batchTerms.Values.SelectMany(static t => t.Values).SelectMany(static t => t))
                    {
                        exportedTerms[term.Id] = term;
                    }
                }
            }
        }

        var authors = authorIds.Count == 0
            ? new Dictionary<long, User>()
            : new Dictionary<long, User>(await _users.ForIdsAsync([.. authorIds], cancellationToken).ConfigureAwait(false));
        if (options.IsAll)
        {
            await LoadAllTermsAsync(exportedTerms, cancellationToken).ConfigureAwait(false);
        }

        // 受限类型导出也携带查询筛选依赖，不要求这些术语恰好关联宿主页面。
        foreach (var id in queryReferencedTermIds)
        {
            var current = id;
            while (!exportedTerms.ContainsKey(current) && await _terms.GetAsync(current, cancellationToken).ConfigureAwait(false) is { } term)
            {
                exportedTerms[term.Id] = term;
                if (term.ParentId is not { } parent)
                    break;
                current = parent;
            }
        }

        // 父术语排在子术语前面（WordPress 导入器按出现顺序建，父不在就先留空再补）
        var terms = exportedTerms.Values
            .OrderBy(static term => term.ParentId is null ? 0 : 1)
            .ThenBy(static term => term.Taxonomy, StringComparer.Ordinal)
            .ThenBy(static term => term.Id)
            .ToList();

        var exportedCount = 0;
        var settings = new XmlWriterSettings { Async = true, Indent = true, Encoding = new UTF8Encoding(false), CloseOutput = false };
        var writer = XmlWriter.Create(output, settings);
        await using (writer.ConfigureAwait(false))
        {
            await writer.WriteStartDocumentAsync();
            await writer.WriteCommentAsync(" 这是 NetPress 生成的 WordPress eXtended RSS（WXR）文件，是站点的一份导出。可以用 WordPress 或 NetPress 的「工具 → 导入」导入。 ");
            await writer.WriteStartElementAsync(null, "rss", null);
            await writer.WriteAttributeStringAsync(null, "version", null, "2.0");
            await writer.WriteAttributeStringAsync("xmlns", "excerpt", null, WxrNamespaces.Excerpt.NamespaceName);
            await writer.WriteAttributeStringAsync("xmlns", "content", null, WxrNamespaces.Content.NamespaceName);
            await writer.WriteAttributeStringAsync("xmlns", "wfw", null, WxrNamespaces.Wfw.NamespaceName);
            await writer.WriteAttributeStringAsync("xmlns", "dc", null, WxrNamespaces.Dc.NamespaceName);
            await writer.WriteAttributeStringAsync("xmlns", "wp", null, WxrNamespaces.Wp.NamespaceName);
            await writer.WriteStartElementAsync(null, "channel", null);

            await writer.WriteElementStringAsync(null, "title", null, site.Name);
            await writer.WriteElementStringAsync(null, "link", null, site.Url);
            await writer.WriteElementStringAsync(null, "description", null, site.Description ?? "");
            await writer.WriteElementStringAsync(null, "pubDate", null, _time.GetUtcNow().ToString("r", CultureInfo.InvariantCulture));
            await writer.WriteElementStringAsync(null, "language", null, site.Locale);
            await Wp(writer, "wxr_version", WxrNamespaces.Version);
            await Wp(writer, "base_site_url", site.Url);
            await Wp(writer, "base_blog_url", site.Url);

            foreach (var author in authors.Values.OrderBy(static u => u.Id))
            {
                await writer.WriteStartElementAsync("wp", "author", null);
                await Wp(writer, "author_id", author.Id.ToString(CultureInfo.InvariantCulture));
                await WpCData(writer, "author_login", author.UserName);
                await WpCData(writer, "author_email", author.Email);
                await WpCData(writer, "author_display_name", author.DisplayName);
                await WpCData(writer, "author_first_name", "");
                await WpCData(writer, "author_last_name", "");
                await writer.WriteEndElementAsync();
            }

            var termSlugs = terms.ToDictionary(static t => t.Id, static t => t.Slug);
            foreach (var term in terms)
            {
                var parent = term.ParentId is { } parentId && termSlugs.TryGetValue(parentId, out var parentSlug) ? parentSlug : "";
                if (term.Taxonomy == TaxonomyNames.Category)
                {
                    await writer.WriteStartElementAsync("wp", "category", null);
                    await Wp(writer, "term_id", term.Id.ToString(CultureInfo.InvariantCulture));
                    await WpCData(writer, "category_nicename", term.Slug);
                    await WpCData(writer, "category_parent", parent);
                    await WpCData(writer, "cat_name", term.Name);
                    await WpCData(writer, "category_description", term.Description ?? "");
                }
                else if (term.Taxonomy == TaxonomyNames.Tag)
                {
                    await writer.WriteStartElementAsync("wp", "tag", null);
                    await Wp(writer, "term_id", term.Id.ToString(CultureInfo.InvariantCulture));
                    await WpCData(writer, "tag_slug", term.Slug);
                    await WpCData(writer, "tag_name", term.Name);
                    await WpCData(writer, "tag_description", term.Description ?? "");
                }
                else
                {
                    await writer.WriteStartElementAsync("wp", "term", null);
                    await Wp(writer, "term_id", term.Id.ToString(CultureInfo.InvariantCulture));
                    await WpCData(writer, "term_taxonomy", DomainFor(term.Taxonomy));
                    await WpCData(writer, "term_slug", term.Slug);
                    await WpCData(writer, "term_parent", parent);
                    await WpCData(writer, "term_name", term.Name);
                    await WpCData(writer, "term_description", term.Description ?? "");
                }

                await writer.WriteEndElementAsync();
            }

            await writer.WriteElementStringAsync(null, "generator", null, "https://github.com/netpress NetPress");

            // 第二遍按相同游标分批读取并直接流式写入 <item>，每批刷新到输出流。
            foreach (var type in types)
            {
                var query = BuildQuery(type, options, zone);
                await foreach (var batch in QueryBatchesAsync(query, cancellationToken).ConfigureAwait(false))
                {
                    var batchIds = batch.Select(static c => c.Id).ToList();
                    var batchTerms = await _terms.ForContentsAsync(batchIds, cancellationToken).ConfigureAwait(false);
                    var batchMediaIds = batch.Where(static c => c.Type == MediaContentType.Name).Select(static c => c.Id).ToList();
                    var batchMedia = _media is null || batchMediaIds.Count == 0
                        ? new Dictionary<long, MediaItem>()
                        : await _media.ForIdsAsync(batchMediaIds, cancellationToken).ConfigureAwait(false);
                    var batchPermalinks = _router is IBatchPermalinkRouter batchRouter
                        ? await batchRouter.PermalinkForBatchAsync(batch, cancellationToken).ConfigureAwait(false)
                        : null;

                    var missingAuthors = batch
                        .Where(c => c.AuthorId is { } id && !authors.ContainsKey(id))
                        .Select(static c => c.AuthorId!.Value)
                        .Distinct()
                        .ToList();
                    if (missingAuthors.Count > 0)
                    {
                        foreach (var (id, user) in await _users.ForIdsAsync(missingAuthors, cancellationToken).ConfigureAwait(false))
                        {
                            authors[id] = user;
                        }
                    }

                    for (var i = 0; i < batch.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var content = batch[i];
                        var comments = await LoadCommentsAsync(content.Id, cancellationToken).ConfigureAwait(false);
                        var notes = await LoadEditorNotesAsync(content.Id, cancellationToken).ConfigureAwait(false);
                        var permalink = batchPermalinks is not null
                            ? batchPermalinks[i]
                            : _router.PermalinkFor(content);
                        await WriteItemAsync(writer, content, authors, batchTerms.GetValueOrDefault(content.Id), batchMedia.GetValueOrDefault(content.Id), permalink, site, zone, comments, notes, cancellationToken);
                        exportedCount++;
                    }

                    await writer.FlushAsync();
                }
            }

            await writer.WriteEndElementAsync();   // channel
            await writer.WriteEndElementAsync();   // rss
            await writer.WriteEndDocumentAsync();
            await writer.FlushAsync();
        }

        TransferLog.Exported(_logger, exportedCount, options.Content);
        return exportedCount;
    }

    private List<string> ResolveTypes(WxrExportOptions options)
    {
        if (options.IsAll)
        {
            var types = _types.All
                .Where(static t => t.IsPublic || t.ShowInAdmin || t.Name is MediaContentType.Name or NavigationContent.Type or NavigationOverlayTemplate.Type)
                .Select(static t => t.Name)
                .ToList();
            if (_types.Find(MediaContentType.Name) is not null && !types.Contains(MediaContentType.Name, StringComparer.Ordinal))
            {
                types.Add(MediaContentType.Name);
            }
            return types;
        }

        if (_types.Find(options.Content) is null)
        {
            throw new ContentException($"内容类型 {options.Content} 未注册");
        }

        return [options.Content];
    }

    /// <summary>构造单类型的游标基础查询：按类型导时下推作者、状态、分类与站点时区年月范围，都不走查询缓存，按发布时间正序。</summary>
    private static ContentQuery BuildQuery(string type, WxrExportOptions options, TimeZoneInfo zone)
    {
        var query = new ContentQuery { Types = [type], NoCache = true, Page = 1, PageSize = PageSize, Order = ContentOrder.PublishedAscending };
        if (!options.IsAll)
        {
            if (options.AuthorId is { } author)
            {
                query = query with { AuthorId = author };
            }

            if (options.Status is { Length: > 0 } status)
            {
                query = query with { Statuses = [status] };
            }

            if (options.Category is { Length: > 0 } category && type == PostTypeName)
            {
                query = query.InTerm(TaxonomyNames.Category, category);
            }

            if (options.From is { } from)
            {
                query = query with { PublicationFrom = LocalMonthStartUtc(from.Year, from.Month, zone) };
            }

            if (options.To is { } to)
            {
                var nextMonth = new DateOnly(to.Year, to.Month, 1).AddMonths(1);
                query = query with { PublicationUntil = LocalMonthStartUtc(nextMonth.Year, nextMonth.Month, zone) };
            }
        }

        return query;
    }

    private static DateTimeOffset LocalMonthStartUtc(int year, int month, TimeZoneInfo zone)
    {
        var local = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private async IAsyncEnumerable<IReadOnlyList<Content>> QueryBatchesAsync(ContentQuery baseQuery, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ContentCursor? cursor = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await _contents.QueryAsync(cursor is null ? baseQuery : baseQuery with { PublishedAfterCursor = cursor }, cancellationToken).ConfigureAwait(false);
            if (page.Items.Count == 0)
            {
                yield break;
            }

            yield return page.Items;
            if (page.Items.Count < PageSize)
            {
                yield break;
            }

            var last = page.Items[^1];
            cursor = new ContentCursor(last.PublishedAt ?? last.CreatedAt, last.Id);
        }
    }

    private async Task CollectCommentAuthorsAsync(long contentId, HashSet<long> authorIds, CancellationToken cancellationToken)
    {
        for (var page = 1; ; page++)
        {
            var comments = await _comments!.QueryAsync(new CommentQuery { ContentId = contentId, Page = page, PageSize = CommentQuery.MaxPageSize, Order = CommentOrder.OldestFirst }, cancellationToken).ConfigureAwait(false);
            foreach (var comment in comments.Items)
            {
                if (comment.UserId is { } userId)
                {
                    authorIds.Add(userId);
                }
            }
            if (comments.Items.Count < CommentQuery.MaxPageSize)
            {
                break;
            }
        }
    }

    private async Task CollectEditorNoteAuthorsAsync(long contentId, HashSet<long> authorIds, CancellationToken cancellationToken)
    {
        for (var page = 1; ; page++)
        {
            var notes = await _editorNotes!.QueryAsync(contentId, page, CommentQuery.MaxPageSize, cancellationToken).ConfigureAwait(false);
            foreach (var note in notes.Items)
            {
                if (note.UserId is { } userId)
                {
                    authorIds.Add(userId);
                }
                foreach (var mentioned in EditorNoteTransfer.MentionedUsers(note.Body))
                {
                    authorIds.Add(mentioned);
                }
            }
            if (notes.Items.Count < notes.PageSize)
            {
                break;
            }
        }
    }

    private async Task<List<Comment>> LoadCommentsAsync(long contentId, CancellationToken cancellationToken)
    {
        var result = new List<Comment>();
        if (_comments is null)
        {
            return result;
        }

        for (var page = 1; ; page++)
        {
            var comments = await _comments.QueryAsync(new CommentQuery { ContentId = contentId, Page = page, PageSize = CommentQuery.MaxPageSize, Order = CommentOrder.OldestFirst }, cancellationToken).ConfigureAwait(false);
            if (comments.Items.Count > 0)
            {
                result.AddRange(comments.Items);
            }
            if (comments.Items.Count < CommentQuery.MaxPageSize)
            {
                break;
            }
        }

        return result;
    }

    private async Task<List<Comment>> LoadEditorNotesAsync(long contentId, CancellationToken cancellationToken)
    {
        var result = new List<Comment>();
        if (_editorNotes is null)
        {
            return result;
        }

        for (var page = 1; ; page++)
        {
            var notes = await _editorNotes.QueryAsync(contentId, page, CommentQuery.MaxPageSize, cancellationToken).ConfigureAwait(false);
            if (notes.Items.Count > 0)
            {
                result.AddRange(notes.Items);
            }
            if (notes.Items.Count < notes.PageSize)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>「所有内容」导全部分类法的全部术语。</summary>
    private async Task LoadAllTermsAsync(Dictionary<long, Term> terms, CancellationToken cancellationToken)
    {
        foreach (var taxonomy in _taxonomies.All)
        {
            for (var page = 1; ; page++)
            {
                var result = await _terms.QueryAsync(new TermQuery { Taxonomy = taxonomy.Name, Page = page, PageSize = TermQuery.MaxPageSize, Order = TermOrder.Slug }, cancellationToken).ConfigureAwait(false);
                foreach (var term in result.Items)
                {
                    terms[term.Id] = term;
                }

                if (result.Items.Count < TermQuery.MaxPageSize)
                {
                    break;
                }
            }
        }
    }

    private async Task WriteItemAsync(XmlWriter writer, Content content, Dictionary<long, User> authors, IReadOnlyDictionary<string, IReadOnlyList<Term>>? terms, MediaItem? media, string? permalink, SiteInfo site, TimeZoneInfo zone, IReadOnlyList<Comment> comments, IReadOnlyList<Comment> editorNotes, CancellationToken cancellationToken)
    {
        var isMedia = content.Type == MediaContentType.Name;
        var published = content.PublishedAt ?? content.CreatedAt;
        var link = permalink is not null ? site.Absolute(permalink) : site.Absolute(string.Create(CultureInfo.InvariantCulture, $"/?p={content.Id}"));

        await writer.WriteStartElementAsync(null, "item", null);
        await writer.WriteElementStringAsync(null, "title", null, content.Title);
        await writer.WriteElementStringAsync(null, "link", null, link);
        await writer.WriteElementStringAsync(null, "pubDate", null, published.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture));
        await CData(writer, "dc", "creator", content.AuthorId is { } authorId && authors.TryGetValue(authorId, out var author) ? author.UserName : "");
        await writer.WriteStartElementAsync(null, "guid", null);
        await writer.WriteAttributeStringAsync(null, "isPermaLink", null, "false");
        await writer.WriteStringAsync(site.Absolute(string.Create(CultureInfo.InvariantCulture, $"/?p={content.Id}")));
        await writer.WriteEndElementAsync();
        await writer.WriteElementStringAsync(null, "description", null, "");
        var offsets = isMedia || content.Body.IsEmpty ? null : new List<int>(content.Body.Blocks.Count);
        var publicBody = isMedia ? media?.Description ?? "" : await RenderAsync(content.Body, cancellationToken, rootOffsets: offsets);
        await CData(writer, "content", "encoded", publicBody);
        await CData(writer, "excerpt", "encoded", isMedia ? media?.Caption ?? "" : content.Excerpt ?? "");
        await Wp(writer, "post_id", content.Id.ToString(CultureInfo.InvariantCulture));
        await WpCData(writer, "post_date", Local(published, zone));
        await WpCData(writer, "post_date_gmt", Utc(published));
        await WpCData(writer, "post_modified", Local(content.UpdatedAt, zone));
        await WpCData(writer, "post_modified_gmt", Utc(content.UpdatedAt));
        await WpCData(writer, "comment_status", content.CommentsOpen ? "open" : "closed");
        await WpCData(writer, "ping_status", "closed");
        var overlay = content.Type == NavigationOverlayTemplate.Type;
        await WpCData(writer, "post_name", overlay && content.Fields.TryGetValue(NavigationOverlayTemplate.SlugField, out var partSlug) &&
            partSlug.ValueKind == JsonValueKind.String ? partSlug.GetString()! : content.Slug);
        await WpCData(writer, "status", isMedia ? "inherit" : StatusToWordPress(content.Status));
        await Wp(writer, "post_parent", (isMedia ? media?.AttachedTo : content.ParentId)?.ToString(CultureInfo.InvariantCulture) ?? "0");
        await Wp(writer, "menu_order", content.SortOrder.ToString(CultureInfo.InvariantCulture));
        await WpCData(writer, "post_type", TypeToWordPress(content.Type));
        await WpCData(writer, "post_password", content.Password ?? "");
        await Wp(writer, "is_sticky", content.Sticky ? "1" : "0");
        if (overlay && content.Fields.TryGetValue(NavigationOverlayTemplate.ThemeField, out var theme) && theme.ValueKind == JsonValueKind.String)
        {
            foreach (var (domain, name) in new[] { ("wp_theme", theme.GetString()!), ("wp_template_part_area", "navigation-overlay") })
            {
                await writer.WriteStartElementAsync(null, "category", null);
                await writer.WriteAttributeStringAsync(null, "domain", null, domain);
                await writer.WriteAttributeStringAsync(null, "nicename", null, name);
                await WriteCDataAsync(writer, name);
                await writer.WriteEndElementAsync();
            }
        }

        if (isMedia && media is not null)
        {
            await WpCData(writer, "attachment_url", site.Absolute(media.Url));
        }

        if (terms is not null)
        {
            foreach (var (taxonomy, list) in terms)
            {
                foreach (var term in list)
                {
                    await writer.WriteStartElementAsync(null, "category", null);
                    await writer.WriteAttributeStringAsync(null, "domain", null, DomainFor(taxonomy));
                    await writer.WriteAttributeStringAsync(null, "nicename", null, term.Slug);
                    await WriteCDataAsync(writer, term.Name);
                    await writer.WriteEndElementAsync();
                }
            }
        }

        if (isMedia && media is not null)
        {
            await MetaAsync(writer, WxrNamespaces.AttachedFileMeta, media.Path);
            if (media.MimeType.StartsWith("audio/", StringComparison.Ordinal))
            {
                await MetaAsync(writer, AudioAttachmentMetadata.Key, AudioAttachmentMetadata.Export(content));
                await MetaAsync(writer, WxrNamespaces.ThumbnailMeta, (content.FeaturedMediaId ?? 0).ToString(CultureInfo.InvariantCulture));
            }
            if (media.Alt.Length > 0)
            {
                await MetaAsync(writer, WxrNamespaces.AltMeta, media.Alt);
            }
        }
        else
        {
            if (offsets is not null)
            {
                var snapshot = content.Body.ToJson();
                await MetaAsync(writer, WxrNamespaces.BlocksMeta, snapshot);
                await MetaAsync(writer, WxrNamespaces.BodyProjectionMeta, WxrBodyProjection.Create(_projectionConverter, content.Body, snapshot, publicBody, offsets));
            }
            var footnotes = content.Body.Flatten().FirstOrDefault(static block => block.Type == "core/footnotes");
            if (footnotes is not null)
            {
                var notes = footnotes.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty("notes", out var values)
                    ? BlockFootnotes.Notes(values, value => _richText?.SanitizeBlockInline(value) ?? WebUtility.HtmlEncode(value)) : [];
                await MetaAsync(writer, WxrNamespaces.FootnotesMeta, notes.ToJsonString());
            }

            if (content.Template is { Length: > 0 } template)
            {
                await MetaAsync(writer, WxrNamespaces.TemplateMeta, template);
            }

            if (content.Type == PatternContent.Type && !PatternContent.IsSynced(content))
            {
                await MetaAsync(writer, WxrNamespaces.PatternSyncMeta, PatternContent.Unsynced);   // WordPress 只给不同步的样板写这一项
            }

            if (content.FeaturedMediaId is { } featured)
            {
                await MetaAsync(writer, WxrNamespaces.ThumbnailMeta, featured.ToString(CultureInfo.InvariantCulture));
            }
            else if (content.FeaturedImageUrl is { Length: > 0 } featuredUrl)
            {
                await MetaAsync(writer, WxrNamespaces.FeaturedImageUrlMeta, featuredUrl);
                if (content.FeaturedImageAlt is { Length: > 0 } featuredAlt)
                {
                    await MetaAsync(writer, WxrNamespaces.FeaturedImageAltMeta, featuredAlt);
                }
            }
        }

        if (content.Fields.Count > 0)
        {
            await MetaAsync(writer, WxrNamespaces.FieldsMeta, JsonSerializer.Serialize(new Dictionary<string, JsonElement>(content.Fields), BlockTreeJsonContext.Default.DictionaryStringJsonElement));
            if (!overlay && _types.Find(content.Type) is { } definition)
            {
                foreach (var field in definition.Fields)
                {
                    if (content.Fields.TryGetValue(field.Name, out var value))
                    {
                        foreach (var row in WxrPublicFields.Export(field, value))
                            await MetaAsync(writer, field.Name, row);
                    }
                }
            }
        }


        foreach (var (key, values) in content.CustomFields)
        {
            if (!WxrPublicFields.IsPublic(key))
                continue;
            foreach (var value in values)
                await MetaAsync(writer, key, WxrMetaValues.WriteString(value));
        }

        foreach (var comment in comments)
        {
            await WriteCommentAsync(writer, comment, zone, false);
        }

        foreach (var note in editorNotes)
        {
            await WriteCommentAsync(writer, note, zone, true);
        }

        await writer.WriteEndElementAsync();
    }

    private static async Task WriteCommentAsync(XmlWriter writer, Comment comment, TimeZoneInfo zone, bool editorNote)
    {
        await writer.WriteStartElementAsync("wp", "comment", null);
        await Wp(writer, "comment_id", comment.Id.ToString(CultureInfo.InvariantCulture));
        await WpCData(writer, "comment_author", comment.AuthorName);
        await WpCData(writer, "comment_author_email", comment.AuthorEmail ?? "");
        await WpCData(writer, "comment_author_url", comment.AuthorUrl ?? "");
        await WpCData(writer, "comment_author_IP", comment.AuthorIp ?? "");
        await WpCData(writer, "comment_date", Local(comment.CreatedAt, zone));
        await WpCData(writer, "comment_date_gmt", Utc(comment.CreatedAt));
        await WpCData(writer, "comment_content", comment.Body);
        await WpCData(writer, "comment_approved", comment.Status switch { CommentStatus.Approved => "1", CommentStatus.Spam => "spam", CommentStatus.Trashed => "trash", _ => "0" });
        await WpCData(writer, "comment_type", editorNote ? "note" : "comment");
        await Wp(writer, "comment_parent", (comment.ParentId ?? 0).ToString(CultureInfo.InvariantCulture));
        await Wp(writer, "comment_user_id", (comment.UserId ?? 0).ToString(CultureInfo.InvariantCulture));
        if (editorNote && comment.Fields.TryGetValue("_wp_note_status", out var action)
            && action.ValueKind == JsonValueKind.String && action.GetString() is "resolved" or "reopen")
        {
            await writer.WriteStartElementAsync("wp", "commentmeta", null);
            await WpCData(writer, "meta_key", "_wp_note_status");
            await WpCData(writer, "meta_value", action.GetString()!);
            await writer.WriteEndElementAsync();
        }
        await writer.WriteEndElementAsync();
    }

    /// <summary>
    /// 正文 HTML：每个顶层区块渲染出来，有 WordPress 对应物的叶子区块包上 <c>&lt;!-- wp:xxx --&gt;</c> 注释（WordPress 导入后就是区块，不是一整块经典内容）；
    /// 按钮组与分组递归输出保存结构，其余容器（多列）与经典块只输出 HTML。
    /// </summary>
    Task<string> IWordPressBlockWriter.WriteAsync(BlockTree tree, CancellationToken cancellationToken) =>
        RenderAsync(tree, cancellationToken);

    private async Task<string> RenderAsync(BlockTree body, CancellationToken cancellationToken, bool insideSubmenu = false, IReadOnlyDictionary<long, MediaItem>? audioMedia = null, QuerySaveIds? queryIds = null, List<int>? rootOffsets = null)
    {
        if (body.IsEmpty)
        {
            return "";
        }

        queryIds ??= new QuerySaveIds(body);

        if (audioMedia is null)
        {
            var ids = body.Flatten().Where(static b => b.Type == "core/audio" && string.IsNullOrEmpty(b.GetString("src")))
                .Select(AudioPlaylistTransfer.MediaId).OfType<long>().Distinct().ToArray();
            audioMedia = _media is not null && ids.Length > 0 ? await _media.ForIdsAsync(ids, cancellationToken) : new Dictionary<long, MediaItem>();
        }
        var html = new StringBuilder();
        foreach (var block in body.Blocks)
        {
            rootOffsets?.Add(html.Length);
            if (WordPressFallback.IsPluginType(block.Type) && _registry?.Find(block.Type) is null)
            {
                var children = new string[block.Children.Count];
                for (var i = 0; i < children.Length; i++)
                    children[i] = await RenderAsync(new BlockTree { Blocks = [block.Children[i]] }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds);
                var fallback = WordPressFallback.Compose(WordPressFallback.Parts(block), children, _richText);
                var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } source ? JsonNode.Parse(source.GetRawText())?.AsObject() : null;
                attrs?.Remove(WordPressFallback.Attribute);
                html.Append("<!-- wp:").Append(block.Type);
                if (SavedAttributes(block, attrs is { Count: > 0 } ? attrs.ToJsonString() : null) is { Length: > 0 } savedAttributes)
                    html.Append(' ').Append(savedAttributes.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                if (string.IsNullOrWhiteSpace(fallback))
                    html.Append(" /-->\n\n");
                else
                    html.Append(" -->\n").Append(fallback).Append("\n<!-- /wp:").Append(block.Type).Append(" -->\n\n");
                continue;
            }
            if (block.Type == "core/shortcode")
            {
                html.Append("<!-- wp:shortcode");
                if (SavedAttributes(block, ShortcodeTransfer.Attributes(block)) is { } shortcodeAttributes)
                    html.Append(' ').Append(shortcodeAttributes.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                html.Append(" -->\n").Append(block.GetString("text")).Append("\n<!-- /wp:shortcode -->\n\n");
                continue;
            }
            if (block.Type == "core/file")
            {
                var shell = new Block { Type = block.Type, Attrs = block.Attrs, Id = block.Id, Version = block.Version };
                var fileRendered = (await _blocks.RenderBlockAsync(shell, SavedRenderOptions, cancellationToken)).Html.Value;
                var fileSaved = FileTransfer.Export(block, fileRendered);
                html.Append("<!-- wp:file");
                if (SavedAttributes(block, fileSaved.Attributes) is { } fileAttributes)
                    html.Append(' ').Append(fileAttributes.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                html.Append(" -->\n").Append(fileSaved.Html).Append("\n<!-- /wp:file -->\n\n");
                continue;
            }
            if (FiniteTransfer.Matches(block.Type))
            {
                var children = FiniteTransfer.HasChildren(block.Type) ? await RenderAsync(new BlockTree { Blocks = FiniteTransfer.ChildrenForExport(block) }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds) : "";
                // 保存内容按原始属性生成；运行时省略、绑定、当前项及随机关联 ID 不进入原生保存标记。
                var shell = new Block { Type = block.Type, Attrs = block.Attrs, Id = block.Id, Version = block.Version };
                var finiteMarkup = (await _blocks.RenderBlockAsync(shell, SavedRenderOptions, cancellationToken)).Html.Value;
                var finiteSaved = FiniteTransfer.Export(block, finiteMarkup, children);
                var name = block.Type[5..];
                html.Append("<!-- wp:").Append(name);
                if (SavedAttributes(block, finiteSaved.Attributes) is { } finiteAttributes)
                    html.Append(' ').Append(finiteAttributes.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                html.Append(" -->\n").Append(finiteSaved.Html).Append("\n<!-- /wp:").Append(name).Append(" -->\n\n");
                continue;
            }
            if (QueryTransfer.Matches(block.Type))
            {
                var container = QueryTransfer.Container(block.Type);
                var children = container ? await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds) : "";
                var querySaved = await QueryTransfer.ExportAsync(block, children, block.Type == "core/query" ? queryIds[block] : null, _terms, cancellationToken);
                var name = block.Type["core/".Length..];
                html.Append("<!-- wp:").Append(name);
                if (SavedAttributes(block, querySaved.Attributes) is { } queryAttributes)
                    html.Append(' ').Append(queryAttributes.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                if (container && querySaved.Html.Length > 0)
                    html.Append(" -->\n").Append(querySaved.Html).Append("\n<!-- /wp:").Append(name).Append(" -->\n\n");
                else
                    html.Append(" /-->\n\n");
                continue;
            }
            if (AudioPlaylistTransfer.Matches(block.Type))
            {
                var children = block.Type == "core/playlist" ? await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds) : "";
                var savedAudio = AudioPlaylistTransfer.Export(block, children, AudioPlaylistTransfer.MediaId(block) is { } id ? audioMedia.GetValueOrDefault(id)?.Url : null);
                var name = block.Type["core/".Length..];
                html.Append("<!-- wp:").Append(name);
                if (SavedAttributes(block, savedAudio.Attributes) is { } savedAttrs)
                    html.Append(' ').Append(savedAttrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                if (block.Type == "core/playlist-track")
                    html.Append(" /-->\n\n");
                else
                    html.Append(" -->\n").Append(savedAudio.Html).Append("\n<!-- /wp:").Append(name).Append(" -->\n\n");
                continue;
            }
            if (SocialLinksTransfer.Matches(block.Type))
            {
                var container = block.Type == "core/social-links";
                var children = container ? await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds) : "";
                var socialSaved = SocialLinksTransfer.Export(block, children);
                var name = block.Type["core/".Length..];
                html.Append("<!-- wp:").Append(name);
                if (SavedAttributes(block, socialSaved.Attributes) is { } socialAttributes)
                    html.Append(' ').Append(socialAttributes.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                if (container)
                    html.Append(" -->\n").Append(socialSaved.Html).Append("\n<!-- /wp:").Append(name).Append(" -->\n\n");
                else
                    html.Append(" /-->\n\n");
                continue;
            }
            if (CommentsBlockTransfer.Matches(block.Type))
            {
                var container = CommentsBlockTransfer.Container(block);
                var children = container ? await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds) : "";
                var commentSaved = CommentsBlockTransfer.Export(block, children);
                var name = block.Type["core/".Length..];
                html.Append("<!-- wp:").Append(name);
                if (SavedAttributes(block, commentSaved.Attributes) is { } commentAttributes)
                    html.Append(' ').Append(commentAttributes.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                if (container)
                    html.Append(" -->\n").Append(commentSaved.Html).Append("\n<!-- /wp:").Append(name).Append(" -->\n\n");
                else
                    html.Append(" /-->\n\n");
                continue;
            }
            if (block.Type is "core/terms-query" or "core/term-template" or "core/term-name" or "core/term-count" or "core/term-description")
            {
                var children = await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds);
                var termSaved = TermsQueryTransfer.Export(block, children);
                var name = block.Type["core/".Length..];
                html.Append("<!-- wp:").Append(name);
                if (SavedAttributes(block, termSaved.Attributes) is { } attrs)
                    html.Append(' ').Append(attrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                if (block.Type is "core/terms-query" or "core/term-template")
                    html.Append(" -->\n").Append(termSaved.Html).Append("\n<!-- /wp:").Append(name).Append(" -->\n\n");
                else
                    html.Append(" /-->\n\n");
                continue;
            }
            if (block.Type is "core/more" or "core/nextpage")
            {
                var name = block.Type["core/".Length..];
                html.Append("<!-- wp:").Append(name);
                if (SavedAttributes(block, block.Type == "core/more" ? HtmlBlockConverter.Attrs(("customText", block.GetString("customText") ?? ""), ("noTeaser", block.GetBoolean("noTeaser") == true))?.ToJsonString() : null) is { } boundaryAttrs)
                    html.Append(' ').Append(boundaryAttrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                html.Append(" -->\n<!--").Append(block.Type == "core/more" ? "more" : "nextpage");
                if (block.Type == "core/more" && block.GetString("customText") is { Length: > 0 } label)
                    html.Append(' ').Append(label.Replace("--", "- -", StringComparison.Ordinal));
                html.Append("-->");
                if (block.Type == "core/more" && block.GetBoolean("noTeaser") == true)
                    html.Append("\n<!--noteaser-->");
                html.Append("\n<!-- /wp:").Append(name).Append(" -->\n\n");
                continue;
            }
            if (block.Type == "core/navigation-overlay-close")
            {
                html.Append("<!-- wp:navigation-overlay-close");
                var closeAttrs = HtmlBlockConverter.Attrs(("displayMode", block.GetString("displayMode")), ("text", block.GetString("text")),
                    ("className", block.GetString("className")), ("anchor", block.GetString("anchor")));
                if (SavedAttributes(block, closeAttrs?.ToJsonString()) is { } attrs)
                    html.Append(' ').Append(attrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                html.Append(" /-->\n\n");
                continue;
            }
            if (block.Type is "core/navigation" or "core/navigation-link" or "core/navigation-submenu" or "core/home-link")
            {
                var name = block.Type["core/".Length..];
                html.Append("<!-- wp:").Append(name);
                if (SavedAttributes(block, NavigationTransfer.Export(block, !insideSubmenu)) is { } navAttrs)
                    html.Append(' ').Append(navAttrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                if (block.Type == "core/home-link" || block.Children.Count == 0)
                {
                    html.Append(" /-->\n\n");
                }
                else
                {
                    html.Append(" -->\n").Append(await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, block.Type == "core/navigation-submenu", audioMedia))
                        .Append("\n<!-- /wp:").Append(name).Append(" -->\n\n");
                }
                continue;
            }
            if (block.Type == "core/math")
            {
                var math = MathBlockTransfer.Export(block);
                html.Append("<!-- wp:math");
                if (SavedAttributes(block, math.Attributes) is { } mathAttrs)
                    html.Append(' ').Append(mathAttrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                if (math.Html.Length == 0)
                    html.Append(" /-->\n\n");
                else
                    html.Append(" -->\n").Append(math.Html).Append("\n<!-- /wp:math -->\n\n");
                continue;
            }
            if (block.Type == "core/page-list")
            {
                html.Append("<!-- wp:page-list");
                if (SavedAttributes(block, PageListTransfer.Export(block)) is { } pageListAttrs)
                    html.Append(' ').Append(pageListAttrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                html.Append(" /-->\n\n");
                continue;
            }
            if (block.Type is "core/read-more" or "core/categories" or "core/latest-posts" or "core/tag-cloud" or "core/post-terms" or "core/post-author-biography" or "core/post-time-to-read" or "core/post-comments-count" or "core/post-comments-link" or "core/post-comments-form" or "core/post-navigation-link" or "core/post-content" or "core/query-title" or "core/loginout" or "core/avatar" or "core/search" or "core/archives" or "core/calendar" or "core/breadcrumbs" or "core/icon" or "core/rss" or "core/post-featured-image" or "core/post-title" or "core/post-excerpt" or "core/post-author" or "core/post-author-name")
            {
                html.Append("<!-- wp:").Append(block.Type.AsSpan("core/".Length));
                var dynamicAttrs = block.Type switch
                {
                    "core/read-more" => ReadMoreTransfer.Export(block),
                    "core/categories" => CategoriesTransfer.Export(block),
                    "core/icon" => IconBlockTransfer.Export(block),
                    "core/tag-cloud" => TagCloudTransfer.Export(block),
                    "core/post-terms" => PostTermsTransfer.Export(block),
                    "core/post-author-biography" => PostAuthorBiographyTransfer.Export(block),
                    "core/avatar" => AvatarTransfer.Export(block),
                    "core/post-time-to-read" => PostTimeToReadTransfer.Export(block),
                    "core/post-featured-image" => FeaturedImageTransfer.Export(block),
                    "core/post-title" or "core/post-excerpt" or "core/post-author" or "core/post-author-name" => PostLeafTransfer.Export(block),
                    "core/post-navigation-link" or "core/post-content" or "core/query-title" or "core/loginout" or "core/search" or "core/archives" or "core/calendar" or "core/breadcrumbs" or "core/rss" => ContextualBlockTransfer.Export(block),
                    "core/post-comments-count" or "core/post-comments-link" or "core/post-comments-form" => PostCommentsTransfer.Export(block),
                    _ => LatestPostsTransfer.Export(block),
                };
                if (SavedAttributes(block, dynamicAttrs) is { } readMoreAttrs)
                    html.Append(' ').Append(readMoreAttrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                html.Append(" /-->\n\n");
                continue;
            }
            if (block.Type is "core/site-title" or "core/site-tagline" or "core/site-logo")
            {
                html.Append("<!-- wp:").Append(block.Type.AsSpan("core/".Length));
                if (SavedAttributes(block, SiteIdentityTransfer.Export(block)) is { } identityAttrs)
                    html.Append(' ').Append(identityAttrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                html.Append(" /-->\n\n");
                continue;
            }
            if (block.Type is "core/footnotes" or "core/post-date")
            {
                html.Append("<!-- wp:").Append(block.Type.AsSpan("core/".Length));
                var dateAttrs = block.Type == "core/post-date" ? PostDateTransfer.Export(block) : null;
                if (SavedAttributes(block, dateAttrs) is { } dynamicAttrs)
                    html.Append(' ').Append(dynamicAttrs.Replace("--", "\\u002d\\u002d", StringComparison.Ordinal));
                html.Append(" /-->\n\n");
                continue;
            }
            // 同步样板的引用：照 WordPress 写成自闭合的 wp:block 注释，不展开样板内容
            if (block.Type == PatternContent.RefBlock)
            {
                if (PatternReferenceTransfer.Export(block, value => _richText?.SanitizeBlockInline(value) ?? WebUtility.HtmlEncode(value)) is { } attrs)
                {
                    var referenceAttributes = SavedAttributes(block, attrs);
                    html.Append("<!-- wp:block ").Append(referenceAttributes).Append(" /-->\n\n");
                }

                continue;
            }

            // 文本与分隔符须输出 WordPress 的 save 结构，不能直接复用本站包装类与样式。
            string? renderedCode = null;
            if (block.Type == "core/code" && block.GetString("formattedText") is { Length: > 0 })
            {
                // 格式只信任现有渲染器的校验结果，缺少标准外壳或源码不匹配时回退到字面编码。
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(block, SavedRenderOptions, cancellationToken)).Html.Value);
                var pre = document.Body?.FirstElementChild;
                var code = pre?.FirstElementChild;
                if (document.Body?.ChildElementCount == 1 && pre?.LocalName == "pre" && pre.ChildNodes.Length == 1 &&
                    code?.LocalName == "code" && code.TextContent == (block.GetString("text") ?? ""))
                {
                    renderedCode = code.InnerHtml;
                }
            }
            var wpBlock = block.Type == "core/separator" ? SeparatorTransfer.Export(block) :
                block.Type is "core/paragraph" or "core/heading" or "core/code" ? TextBlockTransfer.Export(block, renderedCode) : ((string? Attributes, string Html)?)null;
            if (block.Type == "core/image")
            {
                // 解析可信渲染器给出的媒体地址与图注，保存时去掉本站运行时滤镜及灯箱按钮。
                // WP 的空图保存结构仍包含 img；不能采用访客页省略空图的输出。
                var options = string.IsNullOrEmpty(block.GetString("src")) && string.IsNullOrEmpty(block.GetString("url"))
                    ? new BlockRenderOptions { Preview = true, ProcessShortcodes = false } : SavedRenderOptions;
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(SavedLeaf(block), options, cancellationToken)).Html.Value);
                wpBlock = ImageTransfer.Export(block, document.Body?.FirstElementChild);
            }
            else if (block.Type == "core/embed")
            {
                var caption = block.GetString("caption");
                wpBlock = RootAuthoringTransfer.Export(block, "", string.IsNullOrEmpty(caption) ? null :
                    _richText?.SanitizeBlockInline(caption) ?? WebUtility.HtmlEncode(caption));
            }
            else if (block.Type == "core/video")
            {
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(block, SavedRenderOptions, cancellationToken)).Html.Value);
                var figure = document.Body?.FirstElementChild;
                figure?.QuerySelector("figcaption")?.ClassList.Add("wp-element-caption");
                wpBlock = RootAuthoringTransfer.Export(block, figure?.InnerHtml ?? "");
            }
            else if (block.Type == "core/gallery")
            {
                string? caption = null;
                if (block.GetString("caption") is { Length: > 0 } markup)
                {
                    if (_richText is not null)
                    {
                        caption = _richText.SanitizeBlockInline(markup);
                    }
                    else
                    {
                        using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(block, SavedRenderOptions, cancellationToken)).Html.Value);
                        caption = document.Body?.FirstElementChild?.Children.FirstOrDefault(static child => child.LocalName == "figcaption")?.InnerHtml ?? WebUtility.HtmlEncode(markup);
                    }
                }
                var children = block.Children.Where(static child => child.Type == "core/image").ToList();
                if (block.Children.Count == 0 && block.Attrs is { ValueKind: JsonValueKind.Object } gallery &&
                    gallery.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array && _media is not null)
                {
                    // 旧宿主只存附件 ID；逐项恢复真实图片区块，顺序与重复均有意义。
                    var ids = items.EnumerateArray().Select(static entry => entry.ValueKind == JsonValueKind.Number && entry.TryGetInt64(out var id) ? id : 0)
                        .Where(static id => id > 0).ToArray();
                    var attachments = await _media.ForIdsAsync(ids, cancellationToken);
                    foreach (var id in ids)
                    {
                        if (attachments.TryGetValue(id, out var attachment))
                        {
                            var destination = block.GetString("linkTo") is ("media" or "attachment") and var linkTo ? linkTo : "none";
                            var link = destination == "media" ? attachment.Url : destination == "attachment" && attachment.Slug.Length > 0 ? "/attachment/" + Uri.EscapeDataString(attachment.Slug) : null;
                            children.Add(HtmlBlockConverter.Make("core/image", HtmlBlockConverter.Attrs(("media", id), ("linkDestination", destination),
                                ("link", link), ("linkTarget", block.GetString("linkTarget")),
                                ("lightbox", block.GetString("linkTo") == "lightbox" ? new { enabled = true } : null),
                                ("size", block.GetString("sizeSlug") is ("thumbnail" or "medium" or "large" or "full") and var size ? size : null),
                                ("aspectRatio", ImageTransfer.Ratio(block.GetString("aspectRatio"))))));
                        }
                    }
                }
                wpBlock = GalleryTransfer.Export(block, await RenderAsync(new BlockTree { Blocks = children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds), caption);
            }
            else if (block.Type == "core/table")
            {
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(block, SavedRenderOptions, cancellationToken)).Html.Value);
                wpBlock = TableTransfer.Export(block, document.Body?.QuerySelector("table"));
            }
            else if (block.Type == "core/media-text")
            {
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(SavedShell(block), SavedRenderOptions, cancellationToken)).Html.Value);
                wpBlock = MediaTextTransfer.Export(block, document.Body?.FirstElementChild, await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds));
            }
            else if (block.Type == "core/cover")
            {
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(SavedShell(block), SavedRenderOptions, cancellationToken)).Html.Value);
                // 仅媒体 ID 的视差封面在前台使用 CSS 背景，直接从媒体库取地址，避免反向解析 CSS。
                string? mediaSource = null;
                if (block.GetString("backgroundType") != "embed-video" && string.IsNullOrEmpty(block.GetString("src")) && !block.GetBoolean("useFeaturedImage") &&
                    block.GetInt32("media") is > 0 and var coverMedia && _media is not null &&
                    await _media.GetAsync(coverMedia, cancellationToken) is { } item)
                {
                    var size = block.GetString("size");
                    mediaSource = !string.IsNullOrEmpty(size) && item.Variants.ContainsKey(size) ? _media.UrlFor(item, size) : item.Url;
                }
                wpBlock = CoverTransfer.Export(block, document.Body?.FirstElementChild, await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds), mediaSource);
            }
            else if (block.Type == "core/spacer")
            {
                wpBlock = SpacerTransfer.Export(block);
            }
            else if (block.Type == "core/group")
            {
                wpBlock = TextBlockTransfer.Export(block, groupContent: await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds));
            }
            else if (block.Type is "core/columns" or "core/column")
            {
                wpBlock = ColumnsTransfer.Export(block, await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds));
            }
            else if (block.Type == "core/buttons")
            {
                wpBlock = RootAuthoringTransfer.Export(block, await RenderAsync(new BlockTree { Blocks = block.Children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds));
            }
            else if (block.Type == "core/button")
            {
                // 链接与行内富文本沿用可信渲染器，仅换成 WordPress 的保存外壳。
                var options = string.IsNullOrEmpty(block.GetString("text")) ? new BlockRenderOptions { Preview = true, ProcessShortcodes = false } : SavedRenderOptions;
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(SavedLeaf(block), options, cancellationToken)).Html.Value);
                var link = document.Body?.QuerySelector("a,button");
                if (link is not null)
                {
                    wpBlock = TextBlockTransfer.Export(block, buttonLink: link);
                }
            }
            else if (block.Type is "core/preformatted" or "core/verse")
            {
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(block, SavedRenderOptions, cancellationToken)).Html.Value);
                wpBlock = PreformattedTransfer.Export(block, document.Body?.QuerySelector("pre")?.InnerHtml ?? "");
            }
            else if (block.Type == "core/pullquote")
            {
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(block, SavedRenderOptions, cancellationToken)).Html.Value);
                var quote = document.Body?.QuerySelector("figure > blockquote");
                wpBlock = TextBlockTransfer.Export(block, quoteContent: quote?.InnerHtml ?? "<p></p>");
            }
            else if (block.Type == "core/quote")
            {
                var children = new List<Block>();
                if (!string.IsNullOrEmpty(block.GetString("text")) || block.Children is not { Count: > 0 })
                    children.Add(HtmlBlockConverter.Make("core/paragraph", HtmlBlockConverter.Attrs(("text", block.GetString("text") ?? ""))));
                if (block.Children is { Count: > 0 })
                    children.AddRange(block.Children);
                string? renderedCitation = null;
                if (block.GetString("citationFormat") == "html" && !string.IsNullOrWhiteSpace(block.GetString("citation")))
                {
                    // 出处的清洗只交给可信渲染器，WXR 仅提取直接 cite 的保存内容。
                    var shell = new Block { Type = block.Type, Attrs = block.Attrs };
                    using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(shell, SavedRenderOptions, cancellationToken)).Html.Value);
                    var quote = document.Body?.FirstElementChild;
                    if (quote?.LocalName == "blockquote")
                        renderedCitation = quote.Children.FirstOrDefault(static child => child.LocalName == "cite")?.InnerHtml;
                }
                wpBlock = QuoteTransfer.Export(block, await RenderAsync(new BlockTree { Blocks = children }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds), renderedCitation);
            }
            else if (block.Type == "core/list")
            {
                var items = new List<Block>();
                if (block.Attrs is { ValueKind: JsonValueKind.Object } raw && raw.TryGetProperty("items", out var legacy) && legacy.ValueKind == JsonValueKind.Array)
                    items.AddRange(legacy.EnumerateArray().Where(static item => item.ValueKind == JsonValueKind.String).Select(static item => HtmlBlockConverter.Make("core/list-item", HtmlBlockConverter.Attrs(("text", item.GetString() ?? "")))));
                items.AddRange(block.Children);
                wpBlock = TextBlockTransfer.Export(block, listItems: await RenderAsync(new BlockTree { Blocks = items }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds));
            }
            else if (block.Type == "core/list-item")
            {
                // 列表项的行内内容仍由现有渲染器生成，子列表复用当前 WXR 序列化入口。
                var shell = new Block { Type = block.Type, Attrs = block.Attrs };
                using var document = new HtmlParser().ParseDocument((await _blocks.RenderBlockAsync(shell, SavedRenderOptions, cancellationToken)).Html.Value);
                var element = document.Body?.FirstElementChild;
                if (element?.LocalName == "li")
                {
                    var content = element.InnerHtml;
                    if (block.Children is { Count: > 0 } items)
                        content += await RenderAsync(new BlockTree { Blocks = items }, cancellationToken, audioMedia: audioMedia, queryIds: queryIds);
                    wpBlock = RootAuthoringTransfer.Export(block, content);
                }
            }
            var rendered = wpBlock?.Html ?? (await _blocks.RenderBlockAsync(block, SavedRenderOptions, cancellationToken)).Html.Value.Trim();
            if (wpBlock is null)
                rendered = WithoutScopeClasses(rendered);
            if (rendered.Length == 0)
            {
                continue;
            }

            var delimiter = wpBlock is { } saved ? (Name: block.Type[5..], Attributes: saved.Attributes) : BlockDelimiters.For(block);
            if (delimiter is null)
            {
                html.Append(rendered).Append("\n\n");
                continue;
            }

            html.Append("<!-- wp:").Append(delimiter.Value.Name);
            if (SavedAttributes(block, delimiter.Value.Attributes) is { Length: > 0 } attributes)
            {
                html.Append(' ').Append(attributes);
            }

            html.Append(" -->\n").Append(rendered).Append("\n<!-- /wp:").Append(delimiter.Value.Name).Append(" -->\n\n");
        }

        return html.ToString().TrimEnd();
    }

    /// <summary>公共保存 HTML 不携带仅在当前请求中生成的样式作用域；保留作者类名和正文。</summary>
    private static string WithoutScopeClasses(string html)
    {
        if (!html.Contains("np-custom-css-", StringComparison.Ordinal))
            return html;
        using var document = new HtmlParser().ParseDocument(html);
        foreach (var element in document.QuerySelectorAll("[class]"))
        {
            foreach (var name in element.ClassList.Where(BlockCss.IsScopeClass).ToArray())
                element.ClassList.Remove(name);
            if (element.ClassList.Length == 0)
                element.RemoveAttribute("class");
        }
        return document.Body?.InnerHtml ?? html;
    }

    private static string? SavedAttributes(Block block, string? attributes) =>
        EditorNoteTransfer.ExportMetadata(block, BindingTransfer.Export(block, ViewportStyleTransfer.Export(block, GridSpanTransfer.Export(block, attributes))));

    // WordPress 将绑定声明写入注释，保存 HTML 只由原始属性生成。
    private static Block SavedLeaf(Block block) => block.Bindings is not { Count: > 0 } ? block :
        new Block { Type = block.Type, Attrs = block.Attrs, Id = block.Id, Version = block.Version, Name = block.Name, Visibility = block.Visibility };

    // 媒体容器只借渲染器生成保存外壳；原子树另走递归出口，不预先执行其中的查询。
    private static Block SavedShell(Block block) =>
        new() { Type = block.Type, Attrs = block.Attrs, Id = block.Id, Version = block.Version, Name = block.Name, Visibility = block.Visibility };

    /// <summary>NetPress 的文章类型名。</summary>
    private const string PostTypeName = "post";

    private static string StatusToWordPress(string status) => status switch
    {
        ContentStatus.Published => "publish",
        ContentStatus.Scheduled => "future",
        ContentStatus.Trashed => "trash",
        _ => status,
    };

    private static string TypeToWordPress(string type) => type switch
    {
        MediaContentType.Name => "attachment",
        PatternContent.Type => TaxonomyNames.WordPressPattern,
        NavigationContent.Type => "wp_navigation",
        NavigationOverlayTemplate.Type => "wp_template_part",
        _ => type,
    };

    /// <summary>保留原版查询分页组；为本站的独立查询分配避开原版编号的 ID。</summary>
    private sealed class QuerySaveIds
    {
        private readonly Dictionary<Block, int?> _ids = new(ReferenceEqualityComparer.Instance);

        internal QuerySaveIds(BlockTree tree)
        {
            var queries = tree.Flatten().Where(static block => block.Type == "core/query").ToArray();
            var used = new HashSet<int>();
            foreach (var block in queries.Where(WordPressQueryPagination.UsesWordPressPagination))
            {
                var original = WordPressQueryPagination.SavedId(block);
                _ids.TryAdd(block, original);
                if (original is { } id)
                    used.Add(id);
            }
            foreach (var block in queries)
            {
                if (!_ids.ContainsKey(block) && WordPressQueryPagination.SavedId(block) is { } original && used.Add(original))
                    _ids.TryAdd(block, original);
            }
            var next = 0;
            foreach (var block in queries)
            {
                if (_ids.ContainsKey(block))
                    continue;
                while (used.Contains(next))
                    next++;
                _ids.Add(block, next);
                used.Add(next++);
            }
        }

        internal int? this[Block block] => _ids[block];
    }

    private static string DomainFor(string taxonomy) => TaxonomyNames.Export(taxonomy);

    private static string Local(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).ToString(WxrNamespaces.DateFormat, CultureInfo.InvariantCulture);

    private static string Utc(DateTimeOffset at) => at.ToUniversalTime().ToString(WxrNamespaces.DateFormat, CultureInfo.InvariantCulture);

    private static Task Wp(XmlWriter writer, string name, string value) => writer.WriteElementStringAsync("wp", name, null, value);

    private static async Task WpCData(XmlWriter writer, string name, string value)
    {
        await writer.WriteStartElementAsync("wp", name, null);
        await WriteCDataAsync(writer, value);
        await writer.WriteEndElementAsync();
    }

    private static async Task CData(XmlWriter writer, string prefix, string name, string value)
    {
        await writer.WriteStartElementAsync(prefix, name, null);
        await WriteCDataAsync(writer, value);
        await writer.WriteEndElementAsync();
    }

    private static async Task MetaAsync(XmlWriter writer, string key, string value)
    {
        await writer.WriteStartElementAsync("wp", "postmeta", null);
        await WpCData(writer, "meta_key", key);
        await WpCData(writer, "meta_value", value);
        await writer.WriteEndElementAsync();
    }

    /// <summary>CDATA 段里不能出现 <c>]]&gt;</c>：拆成两段（WordPress 的 wxr_cdata 同）；空串写空元素。</summary>
    private static async Task WriteCDataAsync(XmlWriter writer, string value)
    {
        if (value.Length == 0)
        {
            return;
        }

        var position = 0;
        while (true)
        {
            var index = value.IndexOf("]]>", position, StringComparison.Ordinal);
            if (index < 0)
            {
                await writer.WriteCDataAsync(value[position..]);
                return;
            }

            await writer.WriteCDataAsync(value[position..(index + 2)]);
            position = index + 2;
        }
    }
}

/// <summary>NetPress 核心分类法名（文章模块登记的）。</summary>
internal static class TaxonomyNames
{
    internal static string Import(string domain) => domain switch
    {
        "post_tag" => Tag,
        "post_format" => PostFormats.Taxonomy,
        WordPressPatternCategory => PatternContent.CategoryTaxonomy,
        _ => domain,
    };

    internal static string Export(string taxonomy) => taxonomy switch
    {
        Tag => "post_tag",
        PostFormats.Taxonomy => "post_format",
        PatternContent.CategoryTaxonomy => WordPressPatternCategory,
        _ => taxonomy,
    };

    public const string Category = "category";

    public const string Tag = "tag";

    /// <summary>WordPress 的样板内容类型（同步与不同步的用户样板）。</summary>
    public const string WordPressPattern = "wp_block";

    /// <summary>WordPress 的样板分类法。</summary>
    public const string WordPressPatternCategory = "wp_pattern_category";
}

/// <summary>站点时区。</summary>
internal static class TimeZones
{
    /// <summary>按 IANA 名找时区；认不出按 UTC。</summary>
    public static TimeZoneInfo Resolve(string? id) =>
        !string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;
}

/// <summary>导出时给叶子区块加的 Gutenberg 注释：区块名与 JSON 属性（只写 WordPress 认识的几项）。</summary>
internal static class BlockDelimiters
{
    /// <summary>某个区块的注释名与属性；没有 WordPress 对应物（容器、经典、插件区块）为 <see langword="null"/>。</summary>
    public static (string Name, string? Attributes)? For(Block block)
    {
        switch (block.Type)
        {
            case "core/list":
                return ("list", Attrs(("ordered", block.GetBoolean("ordered") ? true : null), ("start", block.GetInt32("start", 1) is var start && start != 1 ? start : null)));
            case "core/list-item":
                return ("list-item", null);
            case "core/quote":
                return ("quote", null);
            case "core/pullquote":
                return ("pullquote", null);
            case "core/preformatted":
                return ("preformatted", null);
            case "core/verse":
                return ("verse", null);
            case "core/code":
                return ("code", null);
            case "core/image":
                return ("image", ImageTransfer.Attributes(block) is { Count: > 0 } image ? image.ToJsonString() : null);
            case "core/video":
                return ("video", Attrs(("id", block.GetInt32("media") is var media && media > 0 ? media : null)));
            case "core/embed":
                return ("embed", Attrs(("url", block.GetString("url")), ("providerNameSlug", block.GetString("provider"))));
            case "core/table":
                return ("table", null);
            case "core/html":
                return ("html", null);
            default:
                return null;
        }
    }

    private static string? Attrs(params (string Key, object? Value)[] pairs)
    {
        var present = pairs.Where(static p => p.Value is not null).ToList();
        if (present.Count == 0)
        {
            return null;
        }

        var map = new System.Text.Json.Nodes.JsonObject();
        foreach (var (key, value) in present)
        {
            map[key] = value switch
            {
                string text => text,
                bool flag => flag,
                int number => number,
                _ => value!.ToString(),
            };
        }

        return map.ToJsonString();
    }
}
