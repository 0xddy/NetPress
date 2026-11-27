using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Documents;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Transfer.Wxr;

/// <summary><see cref="IWxrImporter"/> 的实现（照 WordPress 导入器 class-wp-import.php 的顺序：作者 → 术语 → 附件 → 内容 → 回填父子与特色图 → 评论）。</summary>
public sealed partial class WxrImporter : IWxrImporter
{
    private readonly IContentStore _contents;
    private readonly ITermStore _terms;
    private readonly IUserDirectory _users;
    private readonly IContentTypeRegistry _types;
    private readonly ITaxonomyRegistry _taxonomies;
    private readonly ISiteInfo _site;
    private readonly HtmlBlockConverter _converter;
    private readonly IAttachmentFetcher _fetcher;
    private readonly ILogger<WxrImporter> _logger;
    private readonly ICommentStore? _comments;
    private readonly IMediaLibrary? _media;
    private readonly IGeneralSettings? _general;
    private readonly IContentGroupCreator? _groups;
    private readonly IEditorNoteStore? _editorNotes;
    private const string PendingPluginId = "netpress.transfer";
    private const string PendingCollection = "wxr-pending";

    private readonly IBlockRegistry? _blockRegistry;
    private readonly IPermalinkRouter? _router;
    private readonly IHooks? _hooks;
    private readonly IDocumentStore<WxrPendingMarker>? _pendingStore;

    /// <summary>创建导入器。</summary>
    /// <param name="contents">内容存储。</param>
    /// <param name="terms">术语存储。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="taxonomies">分类法注册表。</param>
    /// <param name="site">站点信息（时区）。</param>
    /// <param name="converter">HTML → 区块树。</param>
    /// <param name="fetcher">附件下载。</param>
    /// <param name="logger">日志。</param>
    /// <param name="comments">评论存储；评论模块没启用时没有，评论跳过。</param>
    /// <param name="media">媒体库；没有时附件跳过。</param>
    /// <param name="general">「常规」设置（新建用户的默认角色）。</param>
    /// <param name="editorNotes">编辑器批注；不经过普通评论导入。</param>
    /// <param name="blockRegistry">富文本定义，用于只改写真实内容属性里的批注标记。</param>
    /// <param name="router">目标站固定链接，用于恢复一同导入的文章嵌入。</param>
    public WxrImporter(IContentStore contents, ITermStore terms, IUserDirectory users, IContentTypeRegistry types, ITaxonomyRegistry taxonomies, ISiteInfo site, HtmlBlockConverter converter, IAttachmentFetcher fetcher, ILogger<WxrImporter> logger, ICommentStore? comments = null, IMediaLibrary? media = null, IGeneralSettings? general = null, IEditorNoteStore? editorNotes = null, IBlockRegistry? blockRegistry = null, IPermalinkRouter? router = null)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(taxonomies);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(fetcher);
        ArgumentNullException.ThrowIfNull(logger);
        _contents = contents;
        _terms = terms;
        _users = users;
        _types = types;
        _taxonomies = taxonomies;
        _site = site;
        _converter = converter;
        _fetcher = fetcher;
        _logger = logger;
        _comments = comments;
        _media = media;
        _general = general;
        _editorNotes = editorNotes;
        _blockRegistry = blockRegistry;
        _router = router;
    }

    /// <summary>使用支持真实主键预留的目标站存储导入互相依赖的新内容。</summary>
    public WxrImporter(IContentGroupCreator groups, IContentStore contents, ITermStore terms, IUserDirectory users, IContentTypeRegistry types,
        ITaxonomyRegistry taxonomies, ISiteInfo site, HtmlBlockConverter converter, IAttachmentFetcher fetcher, ILogger<WxrImporter> logger,
        ICommentStore? comments = null, IMediaLibrary? media = null, IGeneralSettings? general = null, IEditorNoteStore? editorNotes = null, IBlockRegistry? blockRegistry = null, IPermalinkRouter? router = null)
        : this(contents, terms, users, types, taxonomies, site, converter, fetcher, logger, comments, media, general, editorNotes, blockRegistry, router)
    {
        _groups = groups;
    }

    /// <summary>使用站点钩子转换新内容的来源私有元数据，并在文档存储可用时记录未完成的后处理状态以支持中断重试。</summary>
    public WxrImporter(IHooks hooks, IContentGroupCreator groups, IContentStore contents, ITermStore terms, IUserDirectory users, IContentTypeRegistry types,
        ITaxonomyRegistry taxonomies, ISiteInfo site, HtmlBlockConverter converter, IAttachmentFetcher fetcher, ILogger<WxrImporter> logger,
        ICommentStore? comments = null, IMediaLibrary? media = null, IGeneralSettings? general = null, IEditorNoteStore? editorNotes = null, IBlockRegistry? blockRegistry = null, IPermalinkRouter? router = null, IDocumentStoreFactory? documents = null)
        : this(groups, contents, terms, users, types, taxonomies, site, converter, fetcher, logger, comments, media, general, editorNotes, blockRegistry, router)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        _hooks = hooks;
        _pendingStore = documents?.Create(PendingPluginId, WxrPendingJsonContext.Default.WxrPendingMarker, new DocumentIndexes<WxrPendingMarker>());
    }

    /// <summary>WordPress 自己的内部类型：不是内容，跳过不报。</summary>
    private static readonly HashSet<string> InternalTypes = new(StringComparer.Ordinal)
    {
        "revision", "nav_menu_item", "wp_template", "wp_template_part", "wp_global_styles", "wp_font_family", "wp_font_face", "customize_changeset", "custom_css", "oembed_cache", "user_request", "wp_pattern",
    };

    /// <inheritdoc />
    public async Task<WxrInspection> InspectAsync(Stream wxr, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wxr);
        var scan = await WxrSource.ScanStreamAsync(wxr, TimeZones.Resolve(_site.Current.TimeZone), cancellationToken);
        var authors = scan.Authors.Select(static a => new WxrAuthor(a.Login, a.Email, a.DisplayName)).ToList();
        foreach (var creator in scan.CreatorLogins)
        {
            if (!authors.Any(a => string.Equals(a.Login, creator, StringComparison.Ordinal)))
            {
                authors.Add(new WxrAuthor(creator, null, creator));
            }
        }

        return new WxrInspection
        {
            SiteTitle = scan.Title,
            SiteUrl = scan.BaseSiteUrl,
            Version = scan.Version,
            Authors = authors,
            Posts = scan.Posts,
            Pages = scan.Pages,
            Attachments = scan.Attachments,
            Others = scan.Others,
            Comments = scan.TotalComments,
            Terms = scan.Terms.Count,
        };
    }

    /// <inheritdoc />
    public async Task<WxrImportReport> ImportAsync(Stream wxr, WxrImportOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wxr);
        ArgumentNullException.ThrowIfNull(options);
        var zone = TimeZones.Resolve(_site.Current.TimeZone);
        await using var source = await WxrSource.OpenAsync(wxr, zone, cancellationToken);
        var scan = await source.ScanAsync(cancellationToken);
        var tracksReferences = _types.All.Any(static type => type.Fields.Any(static field => field.Type is FieldTypes.Relation or FieldTypes.Media));
        var state = new ImportState(options, scan, tracksReferences);

        await MapUsersAsync(scan, state, cancellationToken);
        await ImportTermsAsync(scan, state, cancellationToken);
        await ImportAttachmentsAsync(source, scan, state, cancellationToken);
        await ImportContentsAsync(source, scan, state, cancellationToken);
        await RestoreAttachmentDetailsAsync(source, state, cancellationToken);
        await BackfillAsync(state, cancellationToken);
        await RestoreEmbedTargetsAsync(scan, state, cancellationToken);
        await ImportCommentsAsync(source, scan, state, cancellationToken);

        var report = new WxrImportReport
        {
            Contents = state.Contents,
            Media = state.Media,
            Comments = state.Comments,
            Terms = state.Terms,
            Users = state.Users,
            Skipped = state.Skipped,
            Problems = state.Problems,
        };
        TransferLog.Imported(_logger, report.Contents, report.Media, report.Comments, report.Terms, report.Users, report.Skipped, report.Problems.Count);
        return report;
    }

    // ---------- 作者 ----------

    private async Task MapUsersAsync(WxrScanResult scan, ImportState state, CancellationToken cancellationToken)
    {
        var defaultRole = _general is null ? CoreRoles.Subscriber : (await _general.GetAsync(cancellationToken)).DefaultRole;
        var logins = scan.Authors.Select(static a => a.Login)
            .Concat(scan.CreatorLogins)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var login in logins)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = scan.Authors.FirstOrDefault(a => string.Equals(a.Login, login, StringComparison.Ordinal));
            long? userId = null;
            if (state.Options.Authors.TryGetValue(login!, out var assignment))
            {
                if (assignment.ExistingUserId is { } existingId && await _users.GetAsync(existingId, cancellationToken) is not null)
                {
                    userId = existingId;
                }
                else
                {
                    userId = await CreateUserAsync(assignment.CreateUserName is { Length: > 0 } wanted ? wanted : login!, record, defaultRole, state, cancellationToken);
                }
            }
            else
            {
                userId = (await _users.FindByNameAsync(login!, cancellationToken))?.Id ?? await CreateUserAsync(login!, record, defaultRole, state, cancellationToken);
            }

            if (userId is { } id)
            {
                state.UsersByLogin[login!] = id;
                if (record is { Id: > 0 })
                {
                    state.UsersByWordPressId[record.Id] = id;
                }
            }
        }
    }

    /// <summary>照 WordPress 导入器建用户：随机密码、「常规」设置的默认角色；同名已有就直接用。</summary>
    private async Task<long?> CreateUserAsync(string login, WxrAuthorRecord? record, string defaultRole, ImportState state, CancellationToken cancellationToken)
    {
        var userName = string.Concat(login.Where(static c => !char.IsWhiteSpace(c)));
        if (userName.Length == 0)
        {
            userName = "imported";
        }

        if (userName.Length > 100)
        {
            userName = userName[..100];
        }

        if (await _users.FindByNameAsync(userName, cancellationToken) is { } existing)
        {
            return existing.Id;
        }

        var email = record?.Email is { Length: > 0 } given && MailAddress.TryCreate(given, out _) ? given : $"{userName}@imported.invalid";
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)) + "Aa1!";
        try
        {
            var result = await _users.SaveAsync(new UserDraft { UserName = userName, Email = email, DisplayName = record?.DisplayName ?? login, Roles = [defaultRole] }, password, cancellationToken);
            if (result.Vetoed)
            {
                state.Problem($"没能创建用户「{login}」：{string.Join("；", result.Messages)}。该作者的内容归给了当前用户。");
                return state.Options.FallbackAuthorId;
            }

            state.Users++;
            return result.User!.Id;
        }
        catch (UserException ex)
        {
            state.Problem($"没能创建用户「{login}」：{ex.Message}。该作者的内容归给了当前用户。");
            return state.Options.FallbackAuthorId;
        }
    }

    // ---------- 术语 ----------

    private async Task ImportTermsAsync(WxrScanResult scan, ImportState state, CancellationToken cancellationToken)
    {
        // 父术语可能排在子术语后面（含任意深度层级及百分号编码的中文别名）：逐轮推进，直到一轮里没有新建成的
        var pending = scan.Terms.Where(static t => t.Taxonomy is not ("wp_theme" or "wp_template_part_area") && (t.Slug.Length > 0 || t.Name.Length > 0)).ToList();
        while (pending.Count > 0)
        {
            var pendingKeys = pending
                .Select(t => (TaxonomyFor(t.Taxonomy), NormalizeTermKey(t.Slug, t.Name)))
                .ToHashSet();
            var next = new List<WxrTermRecord>();
            var progressed = false;
            foreach (var term in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var taxonomy = TaxonomyFor(term.Taxonomy);
                if (_taxonomies.Find(taxonomy) is not { } definition)
                {
                    state.SkipTaxonomy(term.Taxonomy);
                    progressed = true;
                    continue;
                }

                long? parentId = null;
                if (definition.Hierarchical && term.ParentSlug is { Length: > 0 } rawParentSlug)
                {
                    var parentKey = NormalizeTermKey(rawParentSlug, rawParentSlug);
                    if (!state.TermIds.TryGetValue((taxonomy, parentKey), out var parent))
                    {
                        if (pendingKeys.Contains((taxonomy, parentKey)))
                        {
                            next.Add(term);
                            continue;
                        }

                        if (parentKey.Length > 0 && await _terms.FindAsync(taxonomy, parentKey, cancellationToken) is { } existingParent)
                        {
                            state.TermIds[(taxonomy, parentKey)] = existingParent.Id;
                            parentId = existingParent.Id;
                        }
                    }
                    else
                    {
                        parentId = parent;
                    }
                }

                var mapped = await EnsureTermAsync(taxonomy, term.Slug, term.Name, parentId, term.Description, state, cancellationToken);
                if (term.SourceId > 0 && mapped.HasValue)
                    state.NavigationTerms[(term.Taxonomy, term.SourceId)] = mapped.Value;
                progressed = true;
            }

            if (!progressed)
            {
                // 剩余术语构成循环依赖或父级无法解析：按无父级落库，避免死循环
                foreach (var term in next)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var taxonomy = TaxonomyFor(term.Taxonomy);
                    var mapped = await EnsureTermAsync(taxonomy, term.Slug, term.Name, null, term.Description, state, cancellationToken);
                    if (term.SourceId > 0 && mapped.HasValue)
                        state.NavigationTerms[(term.Taxonomy, term.SourceId)] = mapped.Value;
                }
                break;
            }

            pending = next;
        }

        // item 上挂着、频道里没列的术语（WordPress 导入器同样现场补建）
        foreach (var term in scan.InlineTerms)
        {
            if (term.Domain is "wp_theme" or "wp_template_part_area")
                continue;
            var taxonomy = TaxonomyFor(term.Domain);
            if (_taxonomies.Find(taxonomy) is null)
            {
                state.SkipTaxonomy(term.Domain);
                continue;
            }

            await EnsureTermAsync(taxonomy, term.Slug, term.Name, null, null, state, cancellationToken);
        }
    }

    private static string NormalizeTermKey(string slug, string fallbackName)
    {
        var decoded = Uri.UnescapeDataString(slug).Trim();
        return decoded.Length > 0 ? decoded : fallbackName.Trim();
    }

    private async Task<long?> EnsureTermAsync(string taxonomy, string slug, string name, long? parentId, string? description, ImportState state, CancellationToken cancellationToken)
    {
        var decoded = Uri.UnescapeDataString(slug).Trim();
        var key = (taxonomy, decoded.Length > 0 ? decoded : name);
        if (state.TermIds.TryGetValue(key, out var known))
        {
            return known;
        }

        if (decoded.Length > 0 && await _terms.FindAsync(taxonomy, decoded, cancellationToken) is { } existing)
        {
            state.TermIds[key] = existing.Id;
            return existing.Id;
        }

        var draft = new TermDraft(taxonomy) { Name = name.Length > 0 ? name : decoded, Slug = decoded.Length > 0 ? decoded : null, ParentId = parentId, Description = description };
        try
        {
            var result = await _terms.SaveAsync(draft, cancellationToken);
            if (result.Vetoed && draft.Slug is not null)
            {
                result = await _terms.SaveAsync(draft with { Slug = null }, cancellationToken);
            }

            if (result.Vetoed)
            {
                state.Problem($"没能创建{taxonomy}术语「{name}」：{string.Join("；", result.Messages)}");
                return null;
            }

            state.Terms++;
            state.TermIds[key] = result.Term!.Id;
            return result.Term.Id;
        }
        catch (ContentException ex)
        {
            if (draft.Slug is not null)
            {
                try
                {
                    var retried = await _terms.SaveAsync(draft with { Slug = null }, cancellationToken);
                    if (!retried.Vetoed)
                    {
                        state.Terms++;
                        state.TermIds[key] = retried.Term!.Id;
                        return retried.Term.Id;
                    }
                }
                catch (ContentException)
                {
                    // 下面统一报
                }
            }

            state.Problem($"没能创建{taxonomy}术语「{name}」：{ex.Message}");
            return null;
        }
    }

    /// <summary>WordPress 的分类法名 → NetPress 的：<c>post_tag</c> 是 <c>tag</c>，<c>wp_pattern_category</c> 是样板分类，其余同名。</summary>
    private static string TaxonomyFor(string domain) => TaxonomyNames.Import(domain);

    /// <summary>WordPress 的内容类型名 → NetPress 的：<c>wp_block</c>（样板）是 <see cref="PatternContent.Type"/>，其余同名。</summary>
    private static string TypeFor(string type) => type switch { TaxonomyNames.WordPressPattern => PatternContent.Type, "wp_navigation" => NavigationContent.Type, _ => type };

    // ---------- 附件 ----------

    private async Task ImportAttachmentsAsync(WxrSource source, WxrScanResult scan, ImportState state, CancellationToken cancellationToken)
    {
        if (scan.Attachments == 0)
        {
            return;
        }

        if (!state.Options.FetchAttachments)
        {
            state.Problem($"没有勾选「下载并导入文件附件」，跳过 {scan.Attachments} 个附件；正文里的图片仍指向原站。");
            return;
        }

        if (_media is null)
        {
            state.Problem($"站点没有媒体子系统，跳过 {scan.Attachments} 个附件。");
            return;
        }

        await foreach (var (itemIndex, item) in source.ReadItemsAsync(scan.AttachmentIndexes.Contains, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var urlText = item.AttachmentUrl ?? item.Guid;
            if (!Uri.TryCreate(urlText, UriKind.Absolute, out var url))
            {
                state.Problem($"附件「{item.Title}」没有可用的地址，跳过。");
                continue;
            }

            var importKey = state.ImportKey(item);
            if (await FindExistingAsync(importKey, MediaContentType.Name, SlugOf(item), item.Title, cancellationToken) is { } existing &&
                await _media.GetAsync(existing.Id, cancellationToken) is { } known)
            {
                state.Skipped++;
                state.MapContent(item.Id, known.Id, MediaContentType.Name);
                state.MediaIds[item.Id] = known.Id;
                state.MapUrl(url.ToString(), _site.Current.Absolute(known.Url));
                continue;
            }

            using var fetched = await _fetcher.FetchAsync(url, cancellationToken);
            if (fetched is null)
            {
                state.Problem($"附件「{item.Title}」下载失败：{url}");
                continue;
            }

            var upload = new MediaUpload
            {
                ImportKey = importKey,
                FileName = fetched.FileName,
                Content = fetched.Content,
                ContentType = fetched.ContentType,
                Title = item.Title,
                Alt = item.MetaValue(WxrNamespaces.AltMeta),
                Caption = item.Excerpt,
                Description = item.Content,
                // 全部图片落库后再补内嵌封面，附件顺序不再造成相同图片重复入库。
                ExtractEmbeddedArtwork = false,
                AllowUnfilteredHtml = state.Options.AllowUnfilteredHtml,
                AuthorId = state.AuthorOf(item.Creator),
            };
            MediaSaveResult result;
            try
            {
                result = await _media.UploadAsync(upload, cancellationToken);
            }
            catch (ContentException ex)
            {
                if (importKey is not null && await FindExistingAsync(importKey, MediaContentType.Name, null, null, cancellationToken) is { } concurrent &&
                    await _media.GetAsync(concurrent.Id, cancellationToken) is { } file)
                {
                    state.Skipped++;
                    state.MapContent(item.Id, file.Id, MediaContentType.Name);
                    state.MediaIds[item.Id] = file.Id;
                    state.MapUrl(url.ToString(), _site.Current.Absolute(file.Url));
                }
                else
                {
                    state.Problem($"附件「{item.Title}」没能存进媒体库：{ex.Message}");
                }
                continue;
            }
            if (result.Vetoed)
            {
                state.Problem($"附件「{item.Title}」没能存进媒体库：{string.Join("；", result.Messages)}");
                continue;
            }

            var media = result.Item!;
            state.Media++;
            state.CreatedAttachmentIndexes[itemIndex] = media.Id;
            if (item.Comments.Count > 0)
            {
                state.CommentTargets[itemIndex] = media.Id;
            }
            state.MapContent(item.Id, media.Id, MediaContentType.Name);
            state.MediaIds[item.Id] = media.Id;
            state.MapUrl(url.ToString(), _site.Current.Absolute(media.Url));
            TransferLog.Fetched(_logger, url, media.Id);
        }
    }

    private async Task RestoreAttachmentDetailsAsync(WxrSource source, ImportState state, CancellationToken cancellationToken)
    {
        if (_media is null || state.CreatedAttachmentIndexes.Count == 0 || _types.Find(MediaContentType.Name) is not { } type)
            return;
        await foreach (var (itemIndex, item) in source.ReadItemsAsync(state.CreatedAttachmentIndexes.ContainsKey, cancellationToken))
        {
            var id = state.CreatedAttachmentIndexes[itemIndex];
            if (await _contents.GetAsync(id, cancellationToken) is not { } content)
            {
                continue;
            }
            var imported = FieldsOf(item, type, out var references);
            var isAudio = (await _media.GetAsync(id, cancellationToken))?.MimeType.StartsWith("audio/", StringComparison.Ordinal) == true;
            if (isAudio)
                AudioAttachmentMetadata.Import(item, imported);
            foreach (var reference in references)
            {
                if (reference.Resolve(state.FieldTargets, out var missing) is { } value)
                    imported[reference.Field.Name] = value;
                if (missing > 0)
                    state.Problem($"附件「{item.Title}」的字段「{reference.Field.Name}」有 {missing} 个来源引用未能映射。");
            }
            var fields = content.Fields.ToDictionary(StringComparer.Ordinal);
            if (item.MetaValue(WxrNamespaces.FieldsMeta) is { } snapshot)
            {
                try
                {
                    using var parsed = JsonDocument.Parse(snapshot);
                    if (parsed.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var field in type.Fields)
                            fields.Remove(field.Name);
                    }
                }
                catch (JsonException)
                {
                    // 损坏的备份不抹去从附件读出的资料，仍可使用原生公开字段。
                }
            }
            foreach (var (name, value) in imported)
            {
                if (AudioAttachmentMetadata.IsField(name) && (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.String && value.GetString() == ""))
                    fields.Remove(name);
                else
                    fields[name] = value;
            }
            var featured = content.FeaturedMediaId;
            var thumbnail = item.MetaValue(WxrNamespaces.ThumbnailMeta);
            if (thumbnail is not null)
            {
                featured = null;
                if (long.TryParse(thumbnail, NumberStyles.None, CultureInfo.InvariantCulture, out var sourceId) && sourceId > 0)
                {
                    if (state.IsUnambiguousSource(sourceId) &&
                        state.MediaIds.TryGetValue(sourceId, out var mapped) &&
                        await _media.GetAsync(mapped, cancellationToken) is { IsImage: true })
                    {
                        featured = mapped;
                    }
                    else
                    {
                        state.Problem($"附件「{item.Title}」的封面 {sourceId} 未能映射为图片附件。");
                    }
                }
            }
            var draft = content.ToDraft() with
            {
                AllowUnfilteredHtml = state.Options.AllowUnfilteredHtml,
                Fields = fields,
                CustomFields = CustomFieldsOf(item, type, state),
                FeaturedMediaId = featured,
                SortOrder = item.MenuOrder,
                CommentsOpen = item.CommentsOpen ?? content.CommentsOpen,
            };
            // 草稿的值比较不含讨论开关。即使附件其他资料相同，也要保存来源站点的显式选择。
            if (draft.CommentsOpen != content.CommentsOpen || !draft.Equals(content.ToDraft()))
            {
                var saved = await _contents.SaveAsync(draft, cancellationToken);
                if (saved.Vetoed)
                {
                    state.Problem($"附件「{item.Title}」的资料没能恢复：{string.Join("；", saved.Messages)}");
                    continue;
                }
            }
            // 原生没有封面元数据时才自动补图；显式 0 表示作者已经移除封面。
            if (isAudio && thumbnail is null)
                await _media.EnsureAudioArtworkAsync(id, cancellationToken);
            if (item.Parent > 0)
                state.PendingAttachments.Add((id, item.Parent));
        }
    }

    // ---------- 内容 ----------

    private async Task ImportContentsAsync(WxrSource source, WxrScanResult scan, ImportState state, CancellationToken cancellationToken)
    {
        var convertOptions = new HtmlConvertOptions
        {
            RewriteUrl = state.RewriteUrl,
            MapMediaId = id => state.MediaIds.TryGetValue(id, out var mapped) ? mapped : null,
            MapContentId = id => state.ContentIds.TryGetValue(id, out var mapped) ? mapped : null,
            MapTermId = (taxonomy, id) => state.NavigationTerms.TryGetValue((taxonomy, id), out var mapped) ? mapped : null,
            MapAuthorId = id => state.UsersByWordPressId.TryGetValue(id, out var mapped) ? mapped : null,
            DeferQueryContentReferences = true,
        };

        // 样板先导：别的内容里的同步样板引用（wp:block 的 ref）要换成本站样板的 ID
        var waiting = new List<PendingCreation>();
        if (scan.PatternIndexes.Count > 0)
        {
            await foreach (var (itemIndex, item) in source.ReadItemsAsync(scan.PatternIndexes.Contains, cancellationToken))
            {
                await ProcessItemAsync(itemIndex, item);
            }
            await foreach (var (itemIndex, item) in source.ReadItemsAsync(i => !scan.AttachmentIndexes.Contains(i) && !scan.PatternIndexes.Contains(i), cancellationToken))
            {
                await ProcessItemAsync(itemIndex, item);
            }
        }
        else
        {
            await foreach (var (itemIndex, item) in source.ReadItemsAsync(i => !scan.AttachmentIndexes.Contains(i), cancellationToken))
            {
                await ProcessItemAsync(itemIndex, item);
            }
        }

        foreach (var component in WxrRequiredGroups.Order(waiting.Select(static item => item.Item.Id).ToArray(),
            waiting.Select(static item => item.RequiredTargets).ToArray()))
        {
            var first = waiting[component[0]];
            if (component.Count == 1 && !first.RequiredTargets.Contains(first.Item.Id))
            {
                if (first.Resolve(state, null, out var missing) is { } resolved)
                    await SaveOneAsync(first, resolved);
                else
                    state.Problem(missing!);
                continue;
            }
            await SaveGroupAsync(component.Select(index => waiting[index]).ToList());
        }
        state.FlushSkippedTypes();

        async Task ProcessItemAsync(int itemIndex, WxrItem item)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var overlay = OverlayIdentity(item);
            if (InternalTypes.Contains(item.Type) && overlay is null || item.Status == "auto-draft")
            {
                state.SkipType(item.Type, internalType: true);
                return;
            }

            if (_types.Find(overlay is null ? TypeFor(item.Type) : NavigationOverlayTemplate.Type) is not { } type)
            {
                state.SkipType(item.Type, internalType: item.Type == TaxonomyNames.WordPressPattern);   // 没启用样板类型时 wp_block 当内部类型跳过
                return;
            }

            var origin = $"{scan.BaseSiteUrl}|{item.Id.ToString(CultureInfo.InvariantCulture)}";
            var slug = overlay is { } key ? NavigationOverlayTemplate.StorageSlug(key.Theme, key.Slug) : SlugOf(item);
            var importKey = state.ImportKey(item);
            if (await FindExistingAsync(importKey, type.Name, slug, overlay.HasValue ? null : item.Title, cancellationToken) is { } existing)
            {
                await RegisterExistingAsync(itemIndex, item, importKey, origin, existing);
                return;
            }

            var status = StatusOf(item.Status);
            var body = BodyOf(item, convertOptions, state);
            var hasForwardLinks = RemapNavigation(body, state, origin);
            RemapQueryContents(body, state, origin);
            var fields = FieldsOf(item, type, out var references);
            var terms = TermsOf(item, type, state);
            var (featuredMediaId, featuredImageUrl, featuredImageAlt, consumedFifu) = ResolveFeaturedImage(item, type, state);
            var draft = new ContentDraft(type.Name)
            {
                ImportKey = importKey,
                Title = item.Title.Length > 0 ? item.Title : "（无标题）",
                Slug = slug,
                Status = status,
                Excerpt = item.Excerpt,
                Body = body,
                AllowUnfilteredHtml = state.Options.AllowUnfilteredHtml,
                AllowCustomCss = state.Options.AllowCustomCss,
                Terms = terms,
                FeaturedMediaId = featuredMediaId,
                FeaturedImageUrl = featuredImageUrl,
                FeaturedImageAlt = featuredImageAlt,
                AuthorId = state.AuthorOf(item.Creator),
                SortOrder = item.MenuOrder,
                Template = item.MetaValue(WxrNamespaces.TemplateMeta),
                PublishedAt = status is ContentStatus.Published or ContentStatus.Scheduled or ContentStatus.Private or ContentStatus.Trashed ? item.Date : null,
                Password = item.Password,
                Sticky = item.Sticky,
                CommentsOpen = item.CommentsOpen,
                Fields = await ImportContentFieldsAsync(item, type, terms, fields, state, cancellationToken),
                CustomFields = CustomFieldsOf(item, type, state, consumedFifu),
            };

            var creation = new PendingCreation(itemIndex, item, draft, references, origin, hasForwardLinks);
            if (creation.Resolve(state, null, out _) is { } resolved)
                await SaveOneAsync(creation, resolved);
            else
                waiting.Add(creation);
        }

        async Task RegisterExistingAsync(int itemIndex, WxrItem sourceItem, string? importKey, string origin, Content existing)
        {
            state.Skipped++;
            state.MapContent(sourceItem.Id, existing.Id, existing.Type);
            if (existing.Type == "page")
                state.PageIds[sourceItem.Id] = existing.Id;
            if (existing.Body.Flatten().Any(block => PendingNavigationId(block, origin).HasValue))
                state.PendingNavigation.Add((existing.Id, origin));
            if (existing.Body.Flatten().Any(block => HasPendingShortcode(block, origin) || block.Type == "core/query" && block.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
                attrs.TryGetProperty(PendingQueryAttribute, out var marker) && marker.ValueKind == JsonValueKind.Object &&
                marker.TryGetProperty("origin", out var savedOrigin) && savedOrigin.ValueKind == JsonValueKind.String && savedOrigin.GetString() == origin))
            {
                state.PendingQueries.Add((existing.Id, origin));
            }

            if (_pendingStore is not null && importKey is not null &&
                await _pendingStore.GetAsync(PendingCollection, importKey, cancellationToken) is { } pendingMarker)
            {
                if (pendingMarker.PendingParent && sourceItem.Parent > 0 && existing.ParentId is null)
                    state.PendingParents.Add((existing.Id, sourceItem.Parent));
                else
                    pendingMarker.PendingParent = false;

                var existingEmbeds = EmbedBlocks(existing.Body).Select(static block => block.Attrs!.Value.Clone()).ToArray();
                if (pendingMarker.PendingEmbeds && existingEmbeds.Length > 0)
                    state.EmbedHolders.Add((existing.Id, existingEmbeds));
                else
                    pendingMarker.PendingEmbeds = false;

                if (pendingMarker.PendingComments && sourceItem.Comments.Count > 0)
                    state.CommentTargets[itemIndex] = existing.Id;
                if (pendingMarker.PendingNotes)
                    state.NoteTargets[itemIndex] = existing.Id;

                if (pendingMarker.HasPending)
                    state.PendingMarkers[existing.Id] = (importKey, pendingMarker, Resumed: true);
                else
                    await _pendingStore.DeleteAsync(PendingCollection, importKey, cancellationToken);
            }
        }

        async Task<bool> AlreadyCreatedAsync(PendingCreation member)
        {
            if (member.Draft.ImportKey is not { } key || _contents is not IContentImportLookup lookup ||
                await lookup.FindImportedAsync(key, member.Draft.Type, null, null, cancellationToken) is not { } existing)
            {
                return false;
            }
            await RegisterExistingAsync(member.ItemIndex, member.Item, key, member.Origin, existing);
            return true;
        }

        async Task SaveGroupAsync(List<PendingCreation> members)
        {
            while (members.Count > 0)
            {
                var writtenMarkers = new List<(PendingCreation Member, string Key, WxrPendingMarker Marker)>();
                try
                {
                    if (_groups is null)
                        throw new ContentException("当前存储不支持互为必填的内容整组创建。");
                    if (_pendingStore is not null)
                    {
                        foreach (var member in members)
                        {
                            if (member.Draft.ImportKey is { } key && BuildPendingMarker(member.Item, member.Draft.Body) is { } marker)
                            {
                                await _pendingStore.SaveAsync(PendingCollection, key, marker, cancellationToken);
                                writtenMarkers.Add((member, key, marker));
                            }
                        }
                    }

                    var created = await _groups.CreateGroupAsync(members.Count, ids =>
                    {
                        var reserved = new Dictionary<long, ContentLink>();
                        for (var n = 0; n < members.Count; n++)
                        {
                            var member = members[n];
                            if (!state.CanMapFieldTarget(member.Item.Id))
                                throw new ContentException($"「{member.Item.Title}」的源 ID 缺失或重复。");
                            reserved.Add(member.Item.Id, new ContentLink { Id = ids[n], Type = member.Draft.Type });
                        }
                        return members.Select(member => member.Resolve(state, reserved, out var error) ?? throw new ContentException(error!)).ToArray();
                    }, cancellationToken);
                    var markerByMember = writtenMarkers.ToDictionary(static entry => entry.Member, static entry => (entry.Key, entry.Marker));
                    for (var n = 0; n < members.Count; n++)
                    {
                        members[n].Register(state, created[n]);
                        if (markerByMember.TryGetValue(members[n], out var entry))
                            state.PendingMarkers[created[n].Id] = (entry.Key, entry.Marker, Resumed: false);
                    }
                    return;
                }
                catch (ContentException ex)
                {
                    // 另一导入可能已经提交了一部分或全部目标。仅凭相同来源键接受它的结果。
                    var remaining = new List<PendingCreation>();
                    foreach (var member in members)
                    {
                        if (!await AlreadyCreatedAsync(member))
                            remaining.Add(member);
                    }
                    if (remaining.Count == members.Count)
                    {
                        if (_pendingStore is not null)
                        {
                            foreach (var (_, key, _) in writtenMarkers)
                                await _pendingStore.DeleteAsync(PendingCollection, key, CancellationToken.None);
                        }
                        state.Problem($"「{members[0].Item.Title}」等 {members.Count} 条内容没能整组保存：{ex.Message}");
                        return;
                    }
                    members = remaining;
                }
            }
        }

        async Task SaveOneAsync(PendingCreation member, ContentDraft draft)
        {
            var marker = _pendingStore is not null && draft.ImportKey is not null ? BuildPendingMarker(member.Item, draft.Body) : null;
            if (marker is not null)
                await _pendingStore!.SaveAsync(PendingCollection, draft.ImportKey!, marker, cancellationToken);
            try
            {
                var result = await _contents.SaveAsync(draft, cancellationToken);
                if (result.Content is { } created)
                {
                    member.Register(state, created);
                    if (marker is not null)
                        state.PendingMarkers[created.Id] = (draft.ImportKey!, marker, Resumed: false);
                }
                else
                {
                    if (marker is not null)
                        await _pendingStore!.DeleteAsync(PendingCollection, draft.ImportKey!, CancellationToken.None);
                    state.Problem($"「{member.Item.Title}」没能保存：{string.Join("；", result.Messages)}");
                }
            }
            catch (ContentException ex)
            {
                if (!await AlreadyCreatedAsync(member))
                {
                    if (marker is not null)
                        await _pendingStore!.DeleteAsync(PendingCollection, draft.ImportKey!, CancellationToken.None);
                    state.Problem($"「{member.Item.Title}」没能保存：{ex.Message}");
                }
            }
        }
    }

    private async Task<Content?> FindExistingAsync(string? key, string type, string? slug, string? title, CancellationToken cancellationToken)
    {
        if (key is not null && _contents is IContentImportLookup lookup)
            return await lookup.FindImportedAsync(key, type, slug, title, cancellationToken);
        var legacy = slug is null ? null : await _contents.FindAsync(type, slug, cancellationToken);
        return title is null || legacy?.Title == title ? legacy : null;
    }

    private sealed record PendingCreation(int ItemIndex, WxrItem Item, ContentDraft Draft, List<WxrReferenceField> References, string Origin, bool ForwardLinks)
    {
        private readonly List<WxrReferenceField> _pending = [];
        internal long[] RequiredTargets { get; } = References.Where(static r => r.Field.Required).SelectMany(static r => r.Targets)
            .Select(static target => target.Id).Where(static id => id > 0).Distinct().ToArray();

        internal ContentDraft? Resolve(ImportState state, IReadOnlyDictionary<long, ContentLink>? reserved, out string? error)
        {
            error = null;
            if (References.Count == 0)
                return Draft;
            var fields = new Dictionary<string, JsonElement>(Draft.Fields, StringComparer.Ordinal);
            _pending.Clear();
            foreach (var reference in References)
            {
                var mapped = reference.Resolve(state.FieldTargets, out var missing, reserved);
                if (missing > 0 && reference.Field.Required)
                {
                    error = $"「{Item.Title}」的必填字段 {reference.Field.Name} 有 {missing} 个关联目标缺失或类型不符，跳过此内容。";
                    return null;
                }
                if (mapped is { } value)
                    fields[reference.Field.Name] = value;
                if (missing > 0)
                    _pending.Add(reference);
            }
            return Draft with { Fields = fields };
        }

        internal void Register(ImportState state, Content created)
        {
            state.Contents++;
            state.CreatedContentIds.Add(created.Id);
            if (Item.Comments.Count > 0)
                state.CommentTargets[ItemIndex] = created.Id;
            if (Item.Comments.Any(static c => c.Type == "note") || HasNoteAnchor(created.Body))
                state.NoteTargets[ItemIndex] = created.Id;
            state.MapContent(Item.Id, created.Id, created.Type);
            if (_pending.Count > 0)
                state.PendingFields.Add((created.Id, created.Fields, _pending));
            if (created.Type == "page")
                state.PageIds[Item.Id] = created.Id;
            if (ForwardLinks)
                state.PendingNavigation.Add((created.Id, Origin));
            if (created.Body.Flatten().Any(static block => block.Type is "core/query" or "core/shortcode"))
                state.PendingQueries.Add((created.Id, Origin));
            var embeds = EmbedBlocks(created.Body).Select(static block => block.Attrs!.Value.Clone()).ToArray();
            if (embeds.Length > 0)
                state.EmbedHolders.Add((created.Id, embeds));
            if (Item.Parent > 0)
                state.PendingParents.Add((created.Id, Item.Parent));
        }
    }

    private static bool HasNoteAnchor(BlockTree body) => body.Flatten().Any(static block =>
        block.Attrs is { ValueKind: JsonValueKind.Object } raw &&
        ((raw.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty("noteId", out _))
            || raw.GetRawText().Contains("wp-note", StringComparison.Ordinal)));

    private BlockTree BodyOf(WxrItem item, HtmlConvertOptions convertOptions, ImportState state)
    {
        var json = item.MetaValue(WxrNamespaces.BlocksMeta);
        var projection = item.HasContent ? WxrBodyProjection.Read(item.MetaValue(WxrNamespaces.BodyProjectionMeta)) : null;
        var edited = projection is not null && !projection.MatchesHtml(item.Content);
        var snapshot = projection is null || json is not null && projection.MatchesSnapshot(json)
            ? ReadPrivateBody(json, convertOptions, state) : null;
        if (snapshot is not null && !edited)
            return snapshot;

        return ReadPublicBody(item, convertOptions, state, projection, snapshot, edited);
    }

    private static BlockTree? ReadPrivateBody(string? json, HtmlConvertOptions convertOptions, ImportState state)
    {
        if (json is { Length: > 0 })
        {
            try
            {
                var tree = BlockTree.Parse(state.RewriteUrlsIn(json));
                RemapMediaIds(tree, state);
                RemapPatternRefs(tree, convertOptions);
                foreach (var block in tree.Flatten())
                {
                    if (block.Type is not ("core/latest-posts" or "core/terms-query" or "core/avatar" or "core/query") || block.Attrs is not { ValueKind: JsonValueKind.Object } attrs)
                        continue;
                    var values = JsonNode.Parse(attrs.GetRawText())!.AsObject();
                    if (block.Type == "core/latest-posts")
                    {
                        LatestPostsTransfer.RemapFilters(values, convertOptions);
                    }
                    else if (block.Type == "core/avatar")
                    {
                        AvatarTransfer.RemapUser(values, convertOptions);
                    }
                    else if (block.Type == "core/query")
                    {
                        QueryTransfer.FillMissingNativeFields(values);
                        QueryTransfer.RemapFilters(values, convertOptions);
                    }
                    else
                    {
                        TermsQueryTransfer.RemapFilters(values, convertOptions);
                    }
                    block.Attrs = JsonSerializer.SerializeToElement(values);
                }
                return tree;
            }
            catch (JsonException)
            {
                // 不是区块树就按正文 HTML 转
            }
        }

        return null;
    }

    private BlockTree ReadPublicBody(WxrItem item, HtmlConvertOptions convertOptions, ImportState state, WxrBodyProjection? projection, BlockTree? snapshot, bool edited)
    {
        try
        {
            var rewritten = state.RewriteUrlsIn(item.Content);
            var tree = projection is not null && snapshot is not null
                ? projection.Merge(_converter, snapshot, item.Content, rewritten, convertOptions)
                : _converter.Convert(rewritten, convertOptions);
            if (item.MetaValue(WxrNamespaces.FootnotesMeta) is { } metadata)
            {
                try
                {
                    using var document = JsonDocument.Parse(metadata);
                    if (document.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        var notes = BlockFootnotes.Notes(document.RootElement, html => _converter.RewriteInline(html, convertOptions));
                        var lists = tree.Flatten().Where(static block => block.Type == "core/footnotes").ToArray();
                        if (lists.Length == 0 && !edited)
                            tree = new BlockTree { Blocks = [.. tree.Blocks, HtmlBlockConverter.Make("core/footnotes", new JsonObject { ["notes"] = notes })] };
                        foreach (var list in lists)
                        {
                            var attrs = list.Attrs is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
                            attrs["notes"] = notes.DeepClone();
                            list.Attrs = JsonSerializer.SerializeToElement(attrs);
                        }
                    }
                }
                catch (JsonException)
                {
                    // 损坏的脚注元数据不影响普通正文；清洗仍统一由保存管线处理。
                }
            }
            return tree;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TransferLog.ConvertFailed(_logger, ex, item.Title);
            return string.IsNullOrWhiteSpace(item.Content) ? BlockTree.Empty : new BlockTree { Blocks = [HtmlBlockConverter.Make("core/freeform", HtmlBlockConverter.Attrs(("html", item.Content)))] };
        }
    }

    // 未解析的引用保持为零（页面列表为 -1，避免扩大成根列表），不读取同号本地内容；来源供中断后重试。
    private const string PendingNavigationAttribute = "wpPendingNavigationTarget";

    private const string PendingQueryAttribute = "wpPendingQueryTargets";
    private const string PendingShortcodeAttribute = "wpPendingShortcodeTargets";
    private static readonly (string Key, bool Native, string Field)[] QuerySlots =
    [
        ("exclude", false, "exclude"), ("parents", false, "parents"),
        ("nativeExclude", true, "exclude"), ("nativeParents", true, "parents"),
    ];

    private static JsonNode? QuerySlot(JsonObject attrs, bool native, string field) => native ? (attrs["query"] as JsonObject)?[field] : attrs[field];

    private static void SetQuerySlot(JsonObject attrs, bool native, string field, JsonNode? value)
    {
        if (native && attrs["query"] is JsonObject query)
            query[field] = value;
        else if (!native)
            attrs[field] = value;
    }

    private static JsonArray MapQueryIds(JsonArray source, ImportState state, string? parentType)
    {
        var mapped = (JsonArray)source.DeepClone();
        for (var index = 0; index < mapped.Count; index++)
        {
            if (mapped[index] is JsonValue value && value.TryGetValue<long>(out var id) && id > 0)
                mapped[index] = state.QueryContentId(id, parentType) ?? -1;
        }
        return mapped;
    }

    private static string QueryPostType(JsonObject attrs)
    {
        var type = attrs.ContainsKey("postType") ? QuoteTransfer.Text(attrs, "postType") : QuoteTransfer.Text(attrs["query"] as JsonObject, "postType");
        return string.IsNullOrWhiteSpace(type) ? "post" : type.Trim();
    }

    private static void RemapQueryContents(BlockTree tree, ImportState state, string origin)
    {
        foreach (var block in tree.Flatten())
        {
            if (block.Type == "core/shortcode" && block.Attrs is { ValueKind: JsonValueKind.Object } shortcode)
            {
                var config = JsonNode.Parse(shortcode.GetRawText())!.AsObject();
                config.Remove(PendingShortcodeAttribute);
                var shortcodeSource = QuoteTransfer.Text(config, "text") ?? "";
                var mapped = ShortcodeTransfer.References(shortcodeSource,
                    id => state.IsUnambiguousSource(id) && state.MediaIds.TryGetValue(id, out var media) ? media : null,
                    id => state.IsUnambiguousSource(id) && state.ContentIds.TryGetValue(id, out var content) ? content : null, out var missing);
                config["text"] = mapped;
                if (missing)
                    config[PendingShortcodeAttribute] = new JsonObject { ["origin"] = origin, ["source"] = shortcodeSource, ["expected"] = mapped };
                block.Attrs = JsonSerializer.SerializeToElement(config);
                continue;
            }
            if (block.Type != "core/query" || block.Attrs is not { ValueKind: JsonValueKind.Object } source)
                continue;
            var attrs = JsonNode.Parse(source.GetRawText())!.AsObject();
            // 导出站标记不能成为本站回填授权；只按本轮实际源配置重新生成。
            attrs.Remove(PendingQueryAttribute);
            var original = new JsonObject();
            var expected = new JsonObject();
            var pending = false;
            var postType = QueryPostType(attrs);
            expected["postType"] = postType;
            foreach (var (key, native, field) in QuerySlots)
            {
                if (QuerySlot(attrs, native, field) is not JsonArray array)
                    continue;
                original[key] = array.DeepClone();
                var mapped = MapQueryIds(array, state, field == "parents" ? postType : null);
                pending |= mapped.OfType<JsonValue>().Any(static value => value.TryGetValue<long>(out var id) && id < 0);
                expected[key] = mapped.DeepClone();
                SetQuerySlot(attrs, native, field, mapped);
            }
            if (pending)
                attrs[PendingQueryAttribute] = new JsonObject { ["origin"] = origin, ["source"] = original, ["expected"] = expected };
            block.Attrs = JsonSerializer.SerializeToElement(attrs);
        }
    }

    private static bool HasPendingShortcode(Block block, string origin) => block.Type == "core/shortcode" &&
        block.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty(PendingShortcodeAttribute, out var marker) &&
        marker.ValueKind == JsonValueKind.Object && marker.TryGetProperty("origin", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() == origin;

    private static bool BackfillShortcode(Block block, ImportState state, string origin)
    {
        if (!HasPendingShortcode(block, origin))
            return false;
        var attrs = JsonNode.Parse(block.Attrs!.Value.GetRawText())!.AsObject();
        var marker = attrs[PendingShortcodeAttribute]!.AsObject();
        var source = QuoteTransfer.Text(marker, "source");
        if (source is not null && QuoteTransfer.Text(attrs, "text") == QuoteTransfer.Text(marker, "expected"))
        {
            var mapped = ShortcodeTransfer.References(source,
                id => state.IsUnambiguousSource(id) && state.MediaIds.TryGetValue(id, out var media) ? media : null,
                id => state.IsUnambiguousSource(id) && state.ContentIds.TryGetValue(id, out var content) ? content : null, out var pending);
            attrs["text"] = mapped;
            marker["expected"] = mapped;
            if (!pending)
                attrs.Remove(PendingShortcodeAttribute);
        }
        else
        {
            attrs.Remove(PendingShortcodeAttribute);
        }
        var result = JsonSerializer.SerializeToElement(attrs);
        if (JsonElement.DeepEquals(result, block.Attrs.Value))
            return false;
        block.Attrs = result;
        return true;
    }

    private static bool HasMissingQueryFilter(JsonObject attrs)
    {
        static bool Missing(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<long>(out var id) && id < 0 ||
            value is JsonArray array && array.OfType<JsonValue>().Any(static item => item.TryGetValue<long>(out var id) && id < 0);
        return Missing(attrs["author"]) || Missing(attrs["authors"]) || Missing(attrs["exclude"]) || Missing(attrs["parents"]) ||
            attrs["termFilters"] is JsonArray filters && filters.OfType<JsonObject>().Any(filter => Missing(filter["ids"]));
    }

    private static bool RemapNavigation(BlockTree tree, ImportState state, string origin)
    {
        var pending = false;
        foreach (var block in tree.Flatten())
        {
            if (NavigationIdAttribute(block) is not { } attribute || block.Attrs is not { ValueKind: JsonValueKind.Object } attrs)
                continue;
            var values = JsonNode.Parse(attrs.GetRawText())!.AsObject();
            // 私有备份中的旧标记属于导出站，不作为本次导入的授权映射。
            var changed = values.Remove(PendingNavigationAttribute);
            if (attrs.TryGetProperty(attribute, out var raw) && raw.ValueKind == JsonValueKind.Number && raw.TryGetInt64(out var oldId) && oldId > 0)
            {
                var mapped = MapNavigationId(block, oldId, state);
                values[attribute] = mapped > 0 ? mapped : block.Type == "core/page-list" ? -1 : 0;
                if (mapped == 0)
                {
                    values[PendingNavigationAttribute] = new JsonObject { ["origin"] = origin, ["id"] = oldId };
                    pending = true;
                }
                changed = true;
            }
            if (changed)
                block.Attrs = JsonSerializer.SerializeToElement(values);
        }
        return pending;
    }

    private static string? NavigationIdAttribute(Block block) => block.Type switch
    {
        "core/navigation" => "ref",
        "core/page-list" => "parentPageID",
        "core/navigation-link" or "core/navigation-submenu" => "targetId",
        _ => null,
    };

    private static long MapNavigationId(Block block, long sourceId, ImportState state) =>
        block.Type == "core/page-list" ? state.PageIds.GetValueOrDefault(sourceId) :
        block.GetString("kind") == "taxonomy" ? state.NavigationTerms.GetValueOrDefault((block.GetString("entityType") ?? "", sourceId))
            : state.ContentIds.GetValueOrDefault(sourceId);

    private static long? PendingNavigationId(Block block, string origin) =>
        NavigationIdAttribute(block) is { } attribute && block.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
        attrs.TryGetProperty(attribute, out var current) && current.ValueKind == JsonValueKind.Number && current.TryGetInt64(out var unresolved) && unresolved == (block.Type == "core/page-list" ? -1 : 0) &&
        attrs.TryGetProperty(PendingNavigationAttribute, out var marker) && marker.ValueKind == JsonValueKind.Object &&
        marker.TryGetProperty("origin", out var source) && source.ValueKind == JsonValueKind.String && source.GetString() == origin &&
        marker.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var value) && value > 0 ? value : null;

    /// <summary>NetPress 之间往返时只重映射样板引用的内容 ID 与覆盖中的媒体 ID。</summary>
    private static void RemapPatternRefs(BlockTree tree, HtmlConvertOptions options)
    {
        foreach (var block in tree.Flatten())
        {
            if (block.Type == PatternContent.RefBlock)
                PatternReferenceTransfer.RemapNative(block, options);
        }
    }

    /// <summary>NetPress 之间往返的区块树：图片 / 视频的 <c>media</c> 与图集的 <c>items</c> 里是原站的媒体 ID，换成本站的（换不出来的留着——附件没下载时就是原值）。</summary>
    private static void RemapMediaIds(BlockTree tree, ImportState state)
    {
        HtmlBlockConverter.RemapBackgroundImages(tree, id => state.MediaIds.TryGetValue(id, out var mapped) ? mapped : null, state.RewriteUrl);
        // 文件必须保留下载 URL，但未导入的原站媒体 ID 不能误指向本站同号附件。
        foreach (var file in tree.Flatten().Where(static block => block.Type == "core/file"))
        {
            if (AudioPlaylistTransfer.MediaId(file) is { } id && !state.MediaIds.ContainsKey(id))
            {
                var attrs = JsonNode.Parse(file.Attrs!.Value.GetRawText())!.AsObject();
                attrs.Remove("media");
                file.Attrs = JsonSerializer.SerializeToElement(attrs);
            }
        }
        if (state.MediaIds.Count == 0)
        {
            return;
        }

        foreach (var block in tree.Flatten())
        {
            if (block.Type == PatternContent.RefBlock || block.Attrs is not { ValueKind: JsonValueKind.Object } attrs)
            {
                continue;
            }

            if (JsonNode.Parse(attrs.GetRawText()) is not JsonObject node)
            {
                continue;
            }

            var changed = false;

            if (node["media"] is JsonValue media && media.TryGetValue<long>(out var mediaId) && state.MediaIds.TryGetValue(mediaId, out var mappedMedia))
            {
                node["media"] = mappedMedia;
                changed = true;
            }

            if (block.Type == "core/video" && node["tracks"] is JsonArray tracks)
            {
                foreach (var track in tracks.OfType<JsonObject>())
                {
                    if (track["id"] is JsonValue value && value.TryGetValue<long>(out var trackId) && state.MediaIds.TryGetValue(trackId, out var mappedTrack))
                    {
                        track["id"] = mappedTrack;
                        changed = true;
                    }
                }
            }

            if (node["items"] is JsonArray items)
            {
                var mapped = new JsonArray();
                foreach (var entry in items)
                {
                    mapped.Add(entry is JsonValue value && value.TryGetValue<long>(out var id) && state.MediaIds.TryGetValue(id, out var target) ? (JsonNode)target : entry?.DeepClone());
                    changed |= entry is JsonValue v2 && v2.TryGetValue<long>(out var id2) && state.MediaIds.ContainsKey(id2);
                }

                if (changed)
                {
                    node["items"] = mapped;
                }
            }

            if (changed)
            {
                using var document = JsonDocument.Parse(node.ToJsonString());
                block.Attrs = document.RootElement.Clone();
            }
        }
    }

    private Dictionary<string, IReadOnlyList<long>> TermsOf(WxrItem item, ContentTypeDefinition type, ImportState state)
    {
        var terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        foreach (var group in item.Terms.GroupBy(static t => TaxonomyFor(t.Domain), StringComparer.Ordinal))
        {
            if (_taxonomies.Find(group.Key) is not { } taxonomy || !taxonomy.ContentTypes.Contains(type.Name, StringComparer.Ordinal))
            {
                continue;
            }

            var ids = new List<long>();
            foreach (var term in group)
            {
                var decoded = Uri.UnescapeDataString(term.Slug).Trim();
                if (state.TermIds.TryGetValue((group.Key, decoded.Length > 0 ? decoded : term.Name), out var id) && !ids.Contains(id))
                {
                    ids.Add(id);
                }
            }

            if (ids.Count > 0)
            {
                terms[group.Key] = ids;
            }
        }

        return terms;
    }

    private async ValueTask<IReadOnlyDictionary<string, JsonElement>> ImportContentFieldsAsync(WxrItem item, ContentTypeDefinition type,
        Dictionary<string, IReadOnlyList<long>> terms, IReadOnlyDictionary<string, JsonElement> fields, ImportState state, CancellationToken cancellationToken)
    {
        if (_hooks is null || !_hooks.HasHandlers(WxrHooks.ContentFields))
            return fields;
        var metadata = item.Meta.Where(static field => field.Key.StartsWith('_'))
            .Select(static field => KeyValuePair.Create(field.Key, field.Value)).ToArray();
        if (metadata.Length == 0)
            return fields;

        long? MapAssigned(string taxonomy, long source)
        {
            var key = (taxonomy, source);
            return !state.AmbiguousTermIds.Contains(key) && state.NavigationTerms.TryGetValue(key, out var mapped)
                && terms.TryGetValue(TaxonomyFor(taxonomy), out var assigned) && assigned.Contains(mapped) ? mapped : null;
        }

        var context = new WxrContentFieldsContext(type, metadata, MapAssigned, message => state.Problem($"{item.Title}: {message}"));
        return await _hooks.ApplyAsync(WxrHooks.ContentFields, fields, context, cancellationToken);
    }

    private static (long? MediaId, string? ImageUrl, string? ImageAlt, bool ConsumedFifu) ResolveFeaturedImage(WxrItem item, ContentTypeDefinition type, ImportState state)
    {
        if (long.TryParse(item.MetaValue(WxrNamespaces.ThumbnailMeta), NumberStyles.None, CultureInfo.InvariantCulture, out var thumbnail)
            && state.MediaIds.TryGetValue(thumbnail, out var featured))
        {
            return (featured, null, null, false);
        }

        if (!type.Supports.HasFlag(ContentFeature.FeaturedImage) || type.Name == MediaContentType.Name)
        {
            return (null, null, null, false);
        }

        var rawUrl = item.MetaValue(WxrNamespaces.FeaturedImageUrlMeta);
        var rawAlt = item.MetaValue(WxrNamespaces.FeaturedImageAltMeta);
        var fromFifu = false;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            rawUrl = item.MetaValue(WxrNamespaces.FifuImageUrlMeta);
            rawAlt = item.MetaValue(WxrNamespaces.FifuImageAltMeta);
            fromFifu = !string.IsNullOrWhiteSpace(rawUrl);
        }

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return (null, null, null, false);
        }

        var url = rawUrl.Trim();
        if (!InlineImage.IsSafeSource(url))
        {
            state.Problem($"内容「{item.Title}」的外部特色图地址无效，已忽略该特色图。");
            return (null, null, null, fromFifu);
        }

        string? alt = null;
        if (!string.IsNullOrWhiteSpace(rawAlt))
        {
            var trimmedAlt = rawAlt.Trim();
            if (trimmedAlt.Length > FeaturedImageLimits.MaxAltLength)
            {
                alt = trimmedAlt[..FeaturedImageLimits.MaxAltLength];
                state.Problem($"内容「{item.Title}」的外部特色图替代文本超过 {FeaturedImageLimits.MaxAltLength} 字符，已截断。");
            }
            else
            {
                alt = trimmedAlt;
            }
        }

        return (null, url, alt, fromFifu);
    }

    private static Dictionary<string, IReadOnlyList<string>> CustomFieldsOf(WxrItem item, ContentTypeDefinition type, ImportState state, bool excludeFifu = false)
    {
        var fields = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var rows = 0;
        var characters = 0L;
        foreach (var group in item.Meta.Where(row => WxrPublicFields.IsPublic(row.Key) && !type.Fields.Any(field => field.Name == row.Key) &&
            (!excludeFifu || (row.Key != WxrNamespaces.FifuImageUrlMeta && row.Key != WxrNamespaces.FifuImageAltMeta))).GroupBy(static row => row.Key, StringComparer.Ordinal))
        {
            var key = group.Key.Trim();
            var values = group.Take(1025).Select(static row => WxrMetaValues.ReadString(row.Value)).ToArray();
            var size = key.Length + values.Sum(static value => (long)value.Length);
            if (key.Length is 0 or > 255 || key.StartsWith('_') || key.Any(char.IsControl) || fields.ContainsKey(key) ||
                type.Fields.Any(field => field.Name == key) || fields.Count >= 256 || rows + values.Length > 1024 ||
                values.Any(static value => value.Length > 65536) || characters + size > 1048576)
            {
                // 外来插件的非法或超限元数据只拒绝该组，不能因此丢掉整个正文。
                state.Problem($"内容「{item.Title}」的自定义字段「{key}」无效、重复或超过保存限额，未导入该字段。");
                continue;
            }
            fields.Add(key, values);
            rows += values.Length;
            characters += size;
        }
        return fields;
    }

    private static Dictionary<string, JsonElement> FieldsOf(WxrItem item, ContentTypeDefinition type, out List<WxrReferenceField> references)
    {
        references = [];
        var fields = NetPressFieldsOf(item, type);
        if (type.Fields.Count == 0)
            return fields;
        var publicMeta = item.Meta.ToLookup(static row => row.Key, static row => row.Value, StringComparer.Ordinal);
        foreach (var field in type.Fields)
        {
            if (WxrReferenceField.Read(field, fields, publicMeta) is { } reference)
                references.Add(reference);
            else if (!fields.ContainsKey(field.Name) && WxrPublicFields.Import(field, publicMeta[field.Name]) is { } value)
                fields[field.Name] = value;
        }

        // WordPress 的样板：同步状态在 wp_pattern_sync_status（只有不同步的写 unsynced）
        if (type.Name == PatternContent.Type && type.Field(PatternContent.SyncStatusField) is not null && !fields.ContainsKey(PatternContent.SyncStatusField))
        {
            var unsynced = item.MetaValue(WxrNamespaces.PatternSyncMeta) == PatternContent.Unsynced;
            fields[PatternContent.SyncStatusField] = JsonSerializer.SerializeToElement(unsynced ? PatternContent.Unsynced : PatternContent.Synced, BlockTreeJsonContext.Default.String);
        }

        if (OverlayIdentity(item) is { } overlay)
        {
            fields[NavigationOverlayTemplate.ThemeField] = JsonSerializer.SerializeToElement(overlay.Theme);
            fields[NavigationOverlayTemplate.SlugField] = JsonSerializer.SerializeToElement(overlay.Slug);
        }
        return fields;
    }

    private static Dictionary<string, JsonElement> NetPressFieldsOf(WxrItem item, ContentTypeDefinition type)
    {
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (type.Fields.Count == 0 || item.MetaValue(WxrNamespaces.FieldsMeta) is not { Length: > 0 } json)
        {
            return fields;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return fields;
            }

            var declared = type.Fields.Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (declared.Contains(property.Name))
                {
                    fields[property.Name] = property.Value.Clone();
                }
            }
        }
        catch (JsonException)
        {
            // 字段 JSON 坏了就不带字段
        }

        return fields;
    }

    private static (string Theme, string Slug)? OverlayIdentity(WxrItem item)
    {
        if (item.Type != "wp_template_part" || !item.Terms.Any(static t => t.Domain == "wp_template_part_area" && t.Slug == "navigation-overlay"))
            return null;
        var themes = item.Terms.Where(static t => t.Domain == "wp_theme").Select(static t => t.Slug).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return themes is [var theme] && NavigationOverlayTemplate.ResolveSlug(SlugOf(item), theme) is { } slug ? (theme, slug) : null;
    }

    private static string? SlugOf(WxrItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Slug))
        {
            return null;
        }

        var slug = Uri.UnescapeDataString(item.Slug).Trim();
        return slug.Length == 0 || slug.Any(static c => char.IsWhiteSpace(c) || c is '/' or '?' or '#') ? null : slug;
    }

    private static string StatusOf(string status) => status switch
    {
        "publish" or "inherit" => ContentStatus.Published,
        "future" => ContentStatus.Scheduled,
        "trash" => ContentStatus.Trashed,
        "private" => ContentStatus.Private,
        "pending" => ContentStatus.Pending,
        _ => ContentStatus.Draft,
    };

    // ---------- 回填 ----------

    private async Task BackfillAsync(ImportState state, CancellationToken cancellationToken)
    {
        foreach (var (createdId, initialFields, references) in state.PendingFields)
        {
            if (await _contents.GetAsync(createdId, cancellationToken) is not { } current)
                continue;
            var fields = new Dictionary<string, JsonElement>(current.Fields, StringComparer.Ordinal);
            var changed = false;
            foreach (var reference in references)
            {
                var name = reference.Field.Name;
                var mapped = reference.Resolve(state.FieldTargets, out var missing);
                if (missing > 0)
                    state.Problem($"「{current.Title}」的字段 {name} 跳过 {missing} 个缺失或类型不符的关联目标。");
                if (mapped is not { } value)
                    continue;
                var hasCurrent = current.Fields.TryGetValue(name, out var old);
                if (hasCurrent != initialFields.TryGetValue(name, out var initial) ||
                    (hasCurrent && (!JsonElement.DeepEquals(old, initial) || JsonElement.DeepEquals(old, value))))
                {
                    continue;
                }
                fields[name] = value;
                changed = true;
            }
            if (changed)
            {
                try
                {
                    var saved = await _contents.SaveAsync(current.ToDraft() with { Fields = fields, AllowUnfilteredHtml = state.Options.AllowUnfilteredHtml, AllowCustomCss = state.Options.AllowCustomCss }, cancellationToken);
                    if (saved.Vetoed)
                        state.Problem($"「{current.Title}」的关联字段回填失败：{string.Join("；", saved.Messages)}");
                }
                catch (ContentException ex)
                {
                    state.Problem($"「{current.Title}」的关联字段回填失败：{ex.Message}");
                }
            }
        }
        foreach (var (contentId, origin) in state.PendingNavigation)
        {
            if (await _contents.GetAsync(contentId, cancellationToken) is not { } content)
                continue;
            var changed = false;
            foreach (var block in content.Body.Flatten())
            {
                if (PendingNavigationId(block, origin) is not { } sourceId || MapNavigationId(block, sourceId, state) is not (> 0 and var mapped))
                    continue;
                var attrs = JsonNode.Parse(block.Attrs!.Value.GetRawText())!.AsObject();
                attrs[NavigationIdAttribute(block)!] = mapped;
                attrs.Remove(PendingNavigationAttribute);
                block.Attrs = JsonSerializer.SerializeToElement(attrs);
                changed = true;
            }
            if (changed)
            {
                var result = await _contents.SaveAsync(content.ToDraft() with { AllowUnfilteredHtml = state.Options.AllowUnfilteredHtml, AllowCustomCss = state.Options.AllowCustomCss }, cancellationToken);
                if (result.Vetoed)
                    state.Problem($"「{content.Title}」导航引用回填失败：{string.Join("；", result.Messages)}");
            }
        }
        foreach (var (contentId, origin) in state.PendingQueries.Distinct())
        {
            if (await _contents.GetAsync(contentId, cancellationToken) is not { } content)
                continue;
            var changed = false;
            foreach (var block in content.Body.Flatten())
            {
                if (block.Type == "core/shortcode")
                {
                    changed |= BackfillShortcode(block, state, origin);
                    continue;
                }
                if (block.Type != "core/query" || block.Attrs is not { ValueKind: JsonValueKind.Object } source)
                    continue;
                var attrs = JsonNode.Parse(source.GetRawText())!.AsObject();
                var before = attrs.ToJsonString();
                if (attrs[PendingQueryAttribute] is JsonObject marker && QuoteTransfer.Text(marker, "origin") == origin &&
                    marker["source"] is JsonObject originals && marker["expected"] is JsonObject expected)
                {
                    // 内容类型也决定父引用的解释，作者改类型后不能按旧来源继续回填。
                    var editable = (!expected.ContainsKey("postType") || QuoteTransfer.Text(expected, "postType") == QueryPostType(attrs)) &&
                        QuerySlots.All(slot => !expected.ContainsKey(slot.Key) || JsonNode.DeepEquals(QuerySlot(attrs, slot.Native, slot.Field), expected[slot.Key]));
                    if (editable)
                    {
                        var pending = false;
                        var postType = QueryPostType(attrs);
                        foreach (var (key, native, field) in QuerySlots)
                        {
                            if (originals[key] is not JsonArray ids)
                                continue;
                            var mapped = MapQueryIds(ids, state, field == "parents" ? postType : null);
                            pending |= mapped.OfType<JsonValue>().Any(static value => value.TryGetValue<long>(out var id) && id < 0);
                            expected[key] = mapped.DeepClone();
                            SetQuerySlot(attrs, native, field, mapped);
                        }
                        if (!pending)
                            attrs.Remove(PendingQueryAttribute);
                    }
                    else
                    {
                        // 保存后的条件被作者或插件改过，不复活旧源条件。
                        attrs.Remove(PendingQueryAttribute);
                    }
                }
                if (HasMissingQueryFilter(attrs))
                    state.Problem($"「{content.Title}」的查询筛选含缺失或歧义的原站引用，已保留未解析标记，未使用本站同号记录。");
                if (before != attrs.ToJsonString())
                {
                    block.Attrs = JsonSerializer.SerializeToElement(attrs);
                    changed = true;
                }
            }
            if (changed)
            {
                var result = await _contents.SaveAsync(content.ToDraft() with { AllowUnfilteredHtml = state.Options.AllowUnfilteredHtml, AllowCustomCss = state.Options.AllowCustomCss }, cancellationToken);
                if (result.Vetoed)
                    state.Problem($"「{content.Title}」查询引用回填失败：{string.Join("；", result.Messages)}");
            }
        }
        foreach (var (contentId, oldParent) in state.PendingParents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!state.ContentIds.TryGetValue(oldParent, out var parentId) || parentId == contentId || await _contents.GetAsync(contentId, cancellationToken) is not { } content)
            {
                await CompletePendingAsync(state, contentId, static m => m.PendingParent = false, cancellationToken);
                continue;
            }

            try
            {
                var result = await _contents.SaveAsync(content.ToDraft() with { ParentId = parentId, AllowUnfilteredHtml = state.Options.AllowUnfilteredHtml, AllowCustomCss = state.Options.AllowCustomCss }, cancellationToken);
                if (result.Vetoed)
                {
                    state.Problem($"「{content.Title}」的父内容没能设置：{string.Join("；", result.Messages)}");
                }
                else
                {
                    await CompletePendingAsync(state, contentId, static m => m.PendingParent = false, cancellationToken);
                }
            }
            catch (ContentException ex)
            {
                state.Problem($"「{content.Title}」的父内容没能设置：{ex.Message}");
            }
        }

        if (_media is null)
        {
            return;
        }

        foreach (var (mediaId, oldParent) in state.PendingAttachments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!state.ContentIds.TryGetValue(oldParent, out var parentId) || state.MediaIds.ContainsValue(parentId) && !state.ContentIds.Values.Except(state.MediaIds.Values).Contains(parentId))
            {
                continue;
            }

            try
            {
                _ = await _media.AttachAsync(mediaId, parentId, cancellationToken);
            }
            catch (ContentException)
            {
                // 父内容不是能挂附件的（比如也是媒体）：不挂就是了
            }
        }
    }

    private static IEnumerable<Block> EmbedBlocks(BlockTree body) => body.Flatten().Where(static block =>
        block.Type == "core/embed" && block.GetString("url") is { Length: > 0 } && block.Bindings?.ContainsKey("url") != true);

    private async Task RestoreEmbedTargetsAsync(WxrScanResult scan, ImportState state, CancellationToken cancellationToken)
    {
        if (_router is not { } router || state.EmbedHolders.Count == 0 ||
            !Uri.TryCreate((scan.Link ?? scan.BaseSiteUrl)?.TrimEnd('/') + "/", UriKind.Absolute, out var source) ||
            source.Scheme is not ("http" or "https"))
        {
            foreach (var (holderId, _) in state.EmbedHolders)
                await CompletePendingAsync(state, holderId, static m => m.PendingEmbeds = false, cancellationToken);
            return;
        }

        var sources = scan.ItemLinks.ToLookup(item => SourceUrl(item.Link), StringComparer.Ordinal);
        var mapped = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (importedId, before) in state.EmbedHolders)
        {
            if (await _contents.GetAsync(importedId, cancellationToken) is not { } current)
            {
                await CompletePendingAsync(state, importedId, static m => m.PendingEmbeds = false, cancellationToken);
                continue;
            }
            var embeds = EmbedBlocks(current.Body).ToArray();
            if (before.Length != embeds.Length || before.Zip(embeds).Any(pair =>
                !JsonElement.DeepEquals(pair.First, pair.Second.Attrs!.Value)))
            {
                await CompletePendingAsync(state, importedId, static m => m.PendingEmbeds = false, cancellationToken);
                continue;
            }

            var changed = false;
            foreach (var block in embeds)
            {
                var oldUrl = block.GetString("url")!;
                if (SourceUrl(oldUrl) is not { } key)
                    continue;
                if (!mapped.TryGetValue(key, out var destination))
                    mapped[key] = destination = await DestinationAsync(sources[key].Take(2).ToArray());
                if (destination is null || destination == oldUrl)
                    continue;

                var attrs = JsonNode.Parse(block.Attrs!.Value.GetRawText())!.AsObject();
                attrs["url"] = destination;
                attrs["provider"] = "wordpress";
                if (block.GetString("caption") is { Length: > 0 } caption && caption.Contains("<a", StringComparison.OrdinalIgnoreCase))
                {
                    using var html = new HtmlParser().ParseDocument(caption);
                    var links = html.QuerySelectorAll("a[href]").Where(link => SourceUrl(link.GetAttribute("href")) == key).ToArray();
                    foreach (var link in links)
                        link.SetAttribute("href", destination);
                    if (links.Length > 0)
                        attrs["caption"] = html.Body!.InnerHtml;
                }
                block.Attrs = JsonSerializer.SerializeToElement(attrs);
                changed = true;
            }

            if (!changed)
            {
                await CompletePendingAsync(state, importedId, static m => m.PendingEmbeds = false, cancellationToken);
                continue;
            }
            try
            {
                var saved = await _contents.SaveAsync(current.ToDraft() with { AllowUnfilteredHtml = state.Options.AllowUnfilteredHtml, AllowCustomCss = state.Options.AllowCustomCss }, cancellationToken);
                if (saved.Vetoed)
                    state.Problem($"「{current.Title}」嵌入链接回填失败：{string.Join("；", saved.Messages)}");
                else
                    await CompletePendingAsync(state, importedId, static m => m.PendingEmbeds = false, cancellationToken);
            }
            catch (ContentException ex)
            {
                state.Problem($"「{current.Title}」嵌入链接回填失败：{ex.Message}");
            }
        }

        string? SourceUrl(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Contains('\\', StringComparison.Ordinal) &&
            Uri.TryCreate(source, value, out var uri) && uri.UserInfo.Length == 0 && source.IsBaseOf(uri) ? uri.AbsoluteUri : null;

        async Task<string?> DestinationAsync(WxrItemLinkRef[] candidates)
        {
            if (candidates is not [var item] || state.QueryContentId(item.Id, null) is not { } id)
                return null;
            var target = state.CreatedContentIds.Contains(id)
                ? await _contents.GetAsync(id, cancellationToken)
                : _contents is IContentImportLookup lookup && state.ImportKey(item.Type, item.Id) is { } key
                    ? await lookup.FindImportedAsync(key, TypeFor(item.Type), null, null, cancellationToken)
                    : null;
            return target is { Status: ContentStatus.Published } && router.PermalinkFor(target) is { } path ? _site.Current.Absolute(path) : null;
        }
    }

    // ---------- 评论 ----------

    private async Task ImportCommentsAsync(WxrSource source, WxrScanResult scan, ImportState state, CancellationToken cancellationToken)
    {
        if (scan.TotalComments > 0 && _comments is null && _editorNotes is null)
        {
            state.Problem($"评论模块没有启用，跳过 {scan.TotalComments} 条评论。");
        }

        if (state.CommentTargets.Count == 0 && state.NoteTargets.Count == 0)
        {
            return;
        }

        var pingbacks = 0;
        // 直接按本次新建（及上次中断未完结）的条目序号流式读取评论与批注，避免重复或缺失的 wp:post_id 串挂评论，也不驻留整份文档。
        await foreach (var (itemIndex, item) in source.ReadItemsAsync(state.NeedsCommentPass, cancellationToken))
        {
            if (state.CommentTargets.TryGetValue(itemIndex, out var commentContentId))
            {
                var ids = new Dictionary<long, long>();
                var resumed = state.PendingMarkers.TryGetValue(commentContentId, out var pendingEntry) && pendingEntry.Resumed;
                var existingComments = resumed && _comments is not null
                    ? await LoadExistingCommentsAsync(commentContentId, cancellationToken)
                    : null;
                foreach (var comment in ParentsFirst(item.Comments))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (comment.Type == "note")
                    {
                        continue;
                    }
                    if (comment.Type is "pingback" or "trackback")
                    {
                        pingbacks++;
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(comment.Content))
                    {
                        continue;
                    }
                    if (_comments is null)
                    {
                        state.Problem($"「{item.Title}」的普通评论没有可用的评论存储，已跳过。");
                        continue;
                    }

                    var authorName = comment.Author.Length > 0 ? comment.Author : "匿名";
                    if (existingComments is not null &&
                        existingComments.FirstOrDefault(c => c.CreatedAt == comment.Date && c.AuthorName == authorName && c.Body == comment.Content) is { } already)
                    {
                        ids[comment.Id] = already.Id;
                        continue;
                    }

                    var draft = new CommentDraft(commentContentId)
                    {
                        Imported = true,
                        Status = comment.Approved switch { "1" => CommentStatus.Approved, "spam" => CommentStatus.Spam, "trash" => CommentStatus.Trashed, _ => CommentStatus.Pending },
                        CreatedAt = comment.Date,
                        AuthorName = authorName,
                        AuthorEmail = comment.Email is { Length: > 0 } email && MailAddress.TryCreate(email, out _) ? email : null,
                        AuthorUrl = comment.Url is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? url : null,
                        Body = comment.Content,
                        UserId = comment.UserId > 0 && state.UsersByWordPressId.TryGetValue(comment.UserId, out var userId) ? userId : null,
                        ParentId = comment.Parent > 0 && ids.TryGetValue(comment.Parent, out var parent) ? parent : null,
                        IpAddress = comment.Ip,
                    };

                    try
                    {
                        var result = await _comments.SaveAsync(draft, cancellationToken);
                        if (result.Vetoed)
                        {
                            state.Problem($"「{item.Title}」下 {comment.Author} 的评论没能保存：{string.Join("；", result.Messages)}");
                            continue;
                        }

                        ids[comment.Id] = result.Comment!.Id;
                        state.Comments++;
                    }
                    catch (ContentException ex)
                    {
                        state.Problem($"「{item.Title}」下 {comment.Author} 的评论没能保存：{ex.Message}");
                    }
                }

                await CompletePendingAsync(state, commentContentId, static m => m.PendingComments = false, cancellationToken);
            }

            // 批注的锚点属于新正文（或上次中断未完结的导入）；重复导入不得把原文件的旧锚点写回已被作者编辑的文章。
            if (state.NoteTargets.TryGetValue(itemIndex, out var noteContentId))
            {
                if (await _contents.GetAsync(noteContentId, cancellationToken) is not { } content)
                {
                    await CompletePendingAsync(state, noteContentId, static m => m.PendingNotes = false, cancellationToken);
                    continue;
                }

                var resumed = state.PendingMarkers.TryGetValue(noteContentId, out var pendingEntry) && pendingEntry.Resumed;
                var mapped = await ImportNotesAsync(item, noteContentId, state, resumed, cancellationToken);
                var body = BlockTree.Parse(content.Body.ToJson());
                if (EditorNoteTransfer.Remap(body, mapped, _blockRegistry))
                {
                    try
                    {
                        var saved = await _contents.SaveAsync(content.ToDraft() with
                        {
                            Body = body,
                            AllowCustomCss = state.Options.AllowCustomCss,
                            AllowUnfilteredHtml = state.Options.AllowUnfilteredHtml,
                        }, cancellationToken);
                        if (saved.Vetoed)
                        {
                            state.Problem($"「{item.Title}」的批注引用回填失败：{string.Join("；", saved.Messages)}");
                        }
                    }
                    catch (ContentConflictException)
                    {
                        state.Problem($"「{item.Title}」在导入批注期间已被编辑，未覆盖其正文；批注引用需要重新核对。");
                    }
                }

                await CompletePendingAsync(state, noteContentId, static m => m.PendingNotes = false, cancellationToken);
            }
        }

        if (pingbacks > 0)
        {
            state.Problem($"跳过 {pingbacks} 条 pingback / trackback（NetPress 没有这两种）。");
        }
    }

    // 改挂过的评论可能比父评论更早创建。沿父链依次保存，使回复关系与来源 ID 的大小无关。
    private static IEnumerable<WxrComment> ParentsFirst(IReadOnlyList<WxrComment> comments)
    {
        var byId = comments.ToLookup(static comment => comment.Id);
        var visited = new HashSet<WxrComment>(ReferenceEqualityComparer.Instance);
        var chain = new Stack<WxrComment>();
        foreach (var comment in comments.OrderBy(static comment => comment.Id))
        {
            var current = comment;
            while (visited.Add(current))
            {
                chain.Push(current);
                if (current.Parent <= 0 || byId[current.Parent].FirstOrDefault() is not { } parent)
                    break;
                current = parent;
            }
            while (chain.TryPop(out var ancestor))
                yield return ancestor;
        }
    }

    private async Task<Dictionary<long, long>> ImportNotesAsync(WxrItem item, long contentId, ImportState state, bool resumed, CancellationToken cancellationToken)
    {
        var roots = new Dictionary<long, long>();
        var all = new Dictionary<long, long>();
        var notes = item.Comments.Where(static comment => comment.Type == "note").ToArray();
        if (_editorNotes is null)
        {
            if (notes.Length > 0)
            {
                state.Problem($"「{item.Title}」没有可用的私有批注存储，批注已跳过且不会转成公开评论。");
            }
            return roots;
        }

        var existingNotes = resumed ? await LoadExistingNotesAsync(contentId, cancellationToken) : null;
        var ambiguous = notes.GroupBy(static note => note.Id).Where(static group => group.Key <= 0 || group.Skip(1).Any())
            .Select(static group => group.Key).ToHashSet();
        var pending = notes.Where(note => !ambiguous.Contains(note.Id)).OrderBy(static note => note.Id).ToList();
        if (ambiguous.Count > 0)
        {
            state.Problem($"「{item.Title}」的批注有重复或无效来源 ID，已跳过歧义记录。");
        }

        while (pending.Count > 0)
        {
            var ready = pending.Where(note => note.Parent == 0 || all.ContainsKey(note.Parent)).ToArray();
            if (ready.Length == 0)
            {
                state.Problem($"「{item.Title}」有 {pending.Count} 条批注的根引用缺失或成环，已跳过。");
                break;
            }

            foreach (var note in ready)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pending.Remove(note);
                var bodyText = EditorNoteTransfer.RemapMentions(note.Content, state.UsersByWordPressId);
                var authorName = string.IsNullOrWhiteSpace(note.Author) ? "匿名" : note.Author;
                if (existingNotes is not null &&
                    existingNotes.FirstOrDefault(n => n.CreatedAt == note.Date && n.AuthorName == authorName && n.Body == bodyText) is { } already)
                {
                    all[note.Id] = already.Id;
                    if (note.Parent == 0)
                    {
                        roots[note.Id] = already.Id;
                    }
                    continue;
                }

                var action = note.Meta.FirstOrDefault(static meta => meta.Key == "_wp_note_status")?.Value;
                var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                if (action is "resolved" or "reopen")
                {
                    fields["_wp_note_status"] = JsonSerializer.SerializeToElement(action, BlockTreeJsonContext.Default.String);
                }

                try
                {
                    var saved = await _editorNotes.SaveAsync(new CommentDraft(contentId)
                    {
                        Imported = true,
                        CreatedAt = note.Date,
                        Body = bodyText,
                        ParentId = note.Parent > 0 ? all.GetValueOrDefault(note.Parent) : null,
                        UserId = note.UserId > 0 && state.UsersByWordPressId.TryGetValue(note.UserId, out var author) ? author : null,
                        AuthorName = authorName,
                        Status = note.Approved == "1" ? CommentStatus.Approved : CommentStatus.Pending,
                        Fields = fields,
                    }, cancellationToken);
                    all[note.Id] = saved.Id;
                    if (note.Parent == 0)
                    {
                        roots[note.Id] = saved.Id;
                    }
                    state.Comments++;
                }
                catch (ContentException ex)
                {
                    state.Problem($"「{item.Title}」的批注没能保存：{ex.Message}");
                }
            }
        }

        return roots;
    }

    private static WxrPendingMarker? BuildPendingMarker(WxrItem item, BlockTree body)
    {
        var pendingParent = item.Parent > 0;
        var pendingEmbeds = EmbedBlocks(body).Any();
        var pendingComments = item.Comments.Any(static c => c.Type != "note" && c.Type is not ("pingback" or "trackback") && !string.IsNullOrWhiteSpace(c.Content));
        var pendingNotes = item.Comments.Any(static c => c.Type == "note");
        return pendingParent || pendingEmbeds || pendingComments || pendingNotes
            ? new WxrPendingMarker
            {
                PendingParent = pendingParent,
                PendingEmbeds = pendingEmbeds,
                PendingComments = pendingComments,
                PendingNotes = pendingNotes,
            }
            : null;
    }

    private async Task CompletePendingAsync(ImportState state, long contentId, Action<WxrPendingMarker> clear, CancellationToken cancellationToken)
    {
        if (_pendingStore is null || !state.PendingMarkers.TryGetValue(contentId, out var entry))
        {
            return;
        }

        clear(entry.Marker);
        if (entry.Marker.HasPending)
        {
            await _pendingStore.SaveAsync(PendingCollection, entry.Key, entry.Marker, cancellationToken);
        }
        else
        {
            await _pendingStore.DeleteAsync(PendingCollection, entry.Key, cancellationToken);
            state.PendingMarkers.Remove(contentId);
        }
    }

    private async Task<List<Comment>> LoadExistingCommentsAsync(long contentId, CancellationToken cancellationToken)
    {
        var result = new List<Comment>();
        if (_comments is null)
        {
            return result;
        }

        for (var page = 1; ; page++)
        {
            var batch = await _comments.QueryAsync(new CommentQuery { ContentId = contentId, Page = page, PageSize = CommentQuery.MaxPageSize, Order = CommentOrder.OldestFirst }, cancellationToken);
            result.AddRange(batch.Items);
            if (batch.Items.Count < CommentQuery.MaxPageSize)
            {
                break;
            }
        }

        return result;
    }

    private async Task<List<Comment>> LoadExistingNotesAsync(long contentId, CancellationToken cancellationToken)
    {
        var result = new List<Comment>();
        if (_editorNotes is null)
        {
            return result;
        }

        for (var page = 1; ; page++)
        {
            var batch = await _editorNotes.QueryAsync(contentId, page, CommentQuery.MaxPageSize, cancellationToken);
            result.AddRange(batch.Items);
            if (batch.Items.Count < batch.PageSize)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>一次导入过程中的映射与计数。</summary>
    private sealed class ImportState(WxrImportOptions options, WxrScanResult scan, bool tracksReferences)
    {
        private readonly Dictionary<string, int> _skippedInternal = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _skippedUnknown = new(StringComparer.Ordinal);
        private readonly HashSet<string> _skippedTaxonomies = new(StringComparer.Ordinal);
        private readonly List<string> _problems = [];
        private readonly IReadOnlySet<long> _ambiguousIds = scan.AmbiguousIds;
        private readonly string? _sourceSite = Uri.TryCreate(scan.BaseSiteUrl, UriKind.Absolute, out var siteUri) && siteUri.Scheme is "http" or "https"
            ? siteUri.GetLeftPart(UriPartial.Path).TrimEnd('/') : null;
        private readonly Dictionary<string, string> _urls = new(StringComparer.Ordinal);
        private HashSet<(string Taxonomy, long SourceId)>? _ambiguousTermIds;

        public WxrImportOptions Options { get; } = options;

        public Dictionary<string, long> UsersByLogin { get; } = new(StringComparer.Ordinal);

        public Dictionary<long, long> UsersByWordPressId { get; } = [];

        public Dictionary<(string Taxonomy, string Slug), long> TermIds { get; } = [];

        public Dictionary<(string Taxonomy, long SourceId), long> NavigationTerms { get; } = [];
        public HashSet<(string Taxonomy, long SourceId)> AmbiguousTermIds => _ambiguousTermIds ??= scan.Terms.Where(static term => term.SourceId > 0)
            .GroupBy(static term => (term.Taxonomy, term.SourceId))
            .Where(static group => group.Select(static term => (Uri.UnescapeDataString(term.Slug).Trim(), Name: term.Slug.Length == 0 ? term.Name : ""))
                .Distinct().Skip(1).Any()).Select(static group => group.Key).ToHashSet();
        public List<(long ContentId, string Origin)> PendingNavigation { get; } = [];
        public List<(long ContentId, string Origin)> PendingQueries { get; } = [];
        public List<(long ContentId, JsonElement[] EmbedAttrs)> EmbedHolders { get; } = [];

        public Dictionary<long, long> ContentIds { get; } = [];
        private Dictionary<long, string> ContentTypes { get; } = [];

        public long? QueryContentId(long sourceId, string? parentType) => sourceId > 0 && !_ambiguousIds.Contains(sourceId) &&
            ContentIds.TryGetValue(sourceId, out var mapped) && (parentType is null || ContentTypes.GetValueOrDefault(sourceId) == parentType) ? mapped : null;
        public Dictionary<long, ContentLink> FieldTargets { get; } = [];
        public List<(long ContentId, IReadOnlyDictionary<string, JsonElement> InitialFields, List<WxrReferenceField> References)> PendingFields { get; } = [];

        public bool IsUnambiguousSource(long id) => id > 0 && !_ambiguousIds.Contains(id);

        public bool CanMapFieldTarget(long id) => tracksReferences && IsUnambiguousSource(id);

        public string? ImportKey(WxrItem item) => ImportKey(item.Type, item.Id);

        public string? ImportKey(string type, long id) => _sourceSite is not null && id > 0 && !_ambiguousIds.Contains(id)
            ? Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                FormattableString.Invariant($"NetPress.WXR/1\n{_sourceSite}\n{type}\n{id}")))) : null;

        public void MapContent(long sourceId, long id, string type)
        {
            ContentIds[sourceId] = id;
            ContentTypes[sourceId] = type;
            if (CanMapFieldTarget(sourceId))
                FieldTargets[sourceId] = new ContentLink { Id = id, Type = type };
        }

        public Dictionary<long, long> PageIds { get; } = [];

        public Dictionary<long, long> MediaIds { get; } = [];
        public Dictionary<int, long> CreatedAttachmentIndexes { get; } = [];
        public Dictionary<int, long> CommentTargets { get; } = [];
        public Dictionary<int, long> NoteTargets { get; } = [];
        public bool NeedsCommentPass(int itemIndex) => CommentTargets.ContainsKey(itemIndex) || NoteTargets.ContainsKey(itemIndex);
        public Dictionary<long, (string Key, WxrPendingMarker Marker, bool Resumed)> PendingMarkers { get; } = [];
        public HashSet<long> CreatedContentIds { get; } = [];

        public List<(long ContentId, long OldParent)> PendingParents { get; } = [];

        public List<(long MediaId, long OldParent)> PendingAttachments { get; } = [];

        public int Contents { get; set; }

        public int Media { get; set; }

        public int Comments { get; set; }

        public int Terms { get; set; }

        public int Users { get; set; }

        public int Skipped { get; set; }

        public IReadOnlyList<string> Problems => _problems;

        public long? AuthorOf(string? login) => login is { Length: > 0 } && UsersByLogin.TryGetValue(login, out var id) ? id : Options.FallbackAuthorId;

        public void Problem(string message) => _problems.Add(message);

        public void SkipTaxonomy(string taxonomy)
        {
            if (_skippedTaxonomies.Add(taxonomy))
            {
                _problems.Add($"本站没有分类法「{taxonomy}」，它的术语没有导入。");
            }
        }

        public void SkipType(string type, bool internalType)
        {
            var counts = internalType ? _skippedInternal : _skippedUnknown;
            counts[type] = counts.GetValueOrDefault(type) + 1;
        }

        public void FlushSkippedTypes()
        {
            foreach (var (type, count) in _skippedUnknown)
            {
                _problems.Add($"跳过 {count} 条「{type}」类型的内容：本站没有登记这个内容类型。");
            }

            if (_skippedInternal.TryGetValue("nav_menu_item", out var menuItems))
            {
                _problems.Add($"跳过 {menuItems} 个导航菜单项（菜单不随 WXR 导入，请在「外观 → 菜单」里重建）。");
            }
        }

        /// <summary>记一条附件地址的对应；带尺寸后缀（<c>-300x200</c>）的变体在改写时按主干对上。</summary>
        public void MapUrl(string oldUrl, string newUrl)
        {
            _urls[oldUrl] = newUrl;
            if (oldUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                _urls["http://" + oldUrl["https://".Length..]] = newUrl;
            }
            else if (oldUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                _urls["https://" + oldUrl["http://".Length..]] = newUrl;
            }
        }

        /// <summary>一个地址：原样对得上就换；是某个附件的尺寸变体（<c>name-300x200.jpg</c>）就换成原件；对不上原样返回。</summary>
        public string RewriteUrl(string url)
        {
            if (_urls.Count == 0)
            {
                return url;
            }

            if (_urls.TryGetValue(url, out var mapped))
            {
                return mapped;
            }

            var variant = SizedVariantPattern().Match(url);
            return variant.Success && _urls.TryGetValue(variant.Groups["stem"].Value + variant.Groups["ext"].Value, out var original) ? original : url;
        }

        /// <summary>整段文本（区块树 JSON 或 HTML）里的旧地址一并换掉。</summary>
        public string RewriteUrlsIn(string text)
        {
            if (_urls.Count == 0 || string.IsNullOrEmpty(text))
            {
                return text;
            }

            var ordered = _urls.OrderByDescending(static u => u.Key.Length).ToArray();
            var trimmed = text.AsSpan().TrimStart();
            if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            {
                try
                {
                    if (JsonNode.Parse(text) is { } root)
                    {
                        RewriteJsonNode(root, ordered);
                        return root.ToJsonString();
                    }
                }
                catch (JsonException)
                {
                    // 非法 JSON 回退为纯文本替换。
                }
            }

            return ReplaceAll(text, ordered);
        }

        private static string ReplaceAll(string value, KeyValuePair<string, string>[] ordered)
        {
            foreach (var (oldUrl, newUrl) in ordered)
            {
                value = value.Replace(oldUrl, newUrl, StringComparison.Ordinal);
            }

            return value;
        }

        private static void RewriteJsonNode(JsonNode node, KeyValuePair<string, string>[] ordered)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var prop in obj.ToList())
                    {
                        if (prop.Value is JsonValue scalar && scalar.TryGetValue<string>(out var s))
                        {
                            var replaced = ReplaceAll(s, ordered);
                            if (!string.Equals(replaced, s, StringComparison.Ordinal))
                            {
                                obj[prop.Key] = replaced;
                            }
                        }
                        else if (prop.Value is not null)
                        {
                            RewriteJsonNode(prop.Value, ordered);
                        }
                    }

                    break;
                case JsonArray arr:
                    for (var i = 0; i < arr.Count; i++)
                    {
                        if (arr[i] is JsonValue scalar && scalar.TryGetValue<string>(out var s))
                        {
                            var replaced = ReplaceAll(s, ordered);
                            if (!string.Equals(replaced, s, StringComparison.Ordinal))
                            {
                                arr[i] = replaced;
                            }
                        }
                        else if (arr[i] is not null)
                        {
                            RewriteJsonNode(arr[i]!, ordered);
                        }
                    }

                    break;
            }
        }
    }

    [GeneratedRegex(@"^(?<stem>.+?)-\d{1,5}x\d{1,5}(?<ext>\.[A-Za-z0-9]{2,5})$", RegexOptions.CultureInvariant)]
    private static partial Regex SizedVariantPattern();
}

/// <summary>记录已创建内容尚未完成的 WXR 后处理阶段，用于中断后重跑时接续补完而不重复写已完成项。</summary>
internal sealed class WxrPendingMarker
{
    public bool PendingParent { get; set; }

    public bool PendingEmbeds { get; set; }

    public bool PendingComments { get; set; }

    public bool PendingNotes { get; set; }

    [JsonIgnore]
    public bool HasPending => PendingParent || PendingEmbeds || PendingComments || PendingNotes;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WxrPendingMarker))]
internal sealed partial class WxrPendingJsonContext : JsonSerializerContext;
