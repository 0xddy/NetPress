using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Kernel.Search;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Search;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Contents;

/// <summary>
/// <see cref="IContentStore"/> 的 EF 实现，请求作用域。写入路径：校验类型与状态 → 生成 slug → <c>Content.Normalize</c> →
/// 字段与术语校验、区块树清洗 → 保证 slug 唯一 → <c>Content.Saving</c>（可否决）→ 并发检查并写库（内容行、字段索引行、术语关联、
/// 旧 slug、修订同一事务）→ <c>Content.Saved</c> / <c>StatusChanged</c> / <c>Published</c> / <c>RevisionCreated</c>。
/// 字段或术语校验不通过按「被拒绝」返回，原因列在 <see cref="ContentSaveResult.Messages"/>。
/// 查询：意图过滤 → <c>Query.Expression</c> 钩子（<see cref="IQueryable{T}"/> 的 <see cref="IContentRow"/>）→ 计数、排序、分页；
/// 结果按「查询规格 + 当前用户」缓存在 <see cref="IObjectCache"/>，标签为 <c>contents</c>、涉及的类型与术语，保存 / 删除内容时按标签失效。
/// </summary>
public sealed partial class ContentStore : IContentOutlineStore, IContentDateStore, IContentAncestryStore, IVersionedContentDeletion, IContentImportLookup
{
    private List<(string Type, Func<CancellationToken, Task> Notify)>? _groupNotifications;

    private const string FallbackSlug = "untitled";
    private const string DefaultLocale = "zh-CN";
    private const string ChangedRevision = "要恢复的修订已变更，请重新读取后再恢复。";
    private static readonly TimeSpan QueryCacheTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TermResolveTtl = TimeSpan.FromMinutes(10);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<long>> EmptyTerms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);

    private readonly NetPressDbContext _db;
    private readonly IContentTypeRegistry _types;
    private readonly IContentStatusRegistry _statuses;
    private readonly ITaxonomyRegistry _taxonomies;
    private readonly FieldValidator _fields;
    private readonly IBlockSanitizer _blockSanitizer;
    private readonly ISlugGenerator _slugs;
    private readonly IHooks _hooks;
    private readonly TimeProvider _time;
    private readonly ISiteOptions? _siteOptions;
    private readonly IGeneralSettings? _general;
    private readonly ISiteInfo? _site;
    private readonly SiteSnapshotProvider? _siteSnapshots;
    private readonly IObjectCache _cache;
    private readonly PublicReadCache? _publicReads;
    internal ReplicaQuery? Replica { get; set; }
    internal ISearchProvider? SearchProvider { get; set; }
    internal SearchIndexRuntimeState? SearchRuntimeState { get; set; }
    internal SearchFallbackState? SearchFallbackState { get; set; }
    internal IServiceProvider? SearchServices { get; set; }
    private readonly ICurrentUser? _currentUser;
    private readonly ICapabilityChecker? _capabilities;
    private readonly IContentPasswordGate? _passwords;
    private readonly ITermStore? _terms;
    private readonly ILogger<ContentStore> _logger;
    private readonly IContentCommitParticipant[] _commitParticipants;
    private readonly IDatabaseProvider? _provider;
    private string? _siteLocale;

    /// <summary>创建存储。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="statuses">内容状态注册表。</param>
    /// <param name="taxonomies">分类法注册表。</param>
    /// <param name="fields">字段校验器。</param>
    /// <param name="blockSanitizer">区块树清洗。</param>
    /// <param name="slugs">slug 生成器。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="cache">对象缓存（查询结果、术语解析）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="currentUser">当前用户（表达式钩子的参数与缓存键）；没有身份子系统时按系统身份。</param>
    /// <param name="terms">术语存储（保存时一个术语都没选的分类法挂上它的默认术语）；没有时不补。</param>
    /// <param name="siteOptions">站点选项（新内容「允许评论」的缺省来自「讨论」设置）；没有就当允许。</param>
    /// <param name="site">站点信息（按年月日查询时把站点时区的日子换成 UTC 区间）；没有按 UTC。</param>
    /// <param name="siteSnapshots">删除媒体后刷新站点标识。</param>
    /// <param name="general">常规设置，周查询读取一周起始日；缺省按周一。</param>
    /// <param name="capabilities">前台列表使用当前登录者的读取能力。</param>
    /// <param name="passwords">前台搜索使用当前请求的内容密码授权。</param>
    /// <param name="commitParticipants">与内容共用事务的写入参与者。</param>
    /// <param name="publicReads">供匿名只读查询使用的可选共享缓存。</param>
    /// <param name="provider">数据库提供者（可选，用于检测唯一约束冲突并重试 slug）。</param>
    public ContentStore(
        NetPressDbContext db,
        IContentTypeRegistry types,
        IContentStatusRegistry statuses,
        ITaxonomyRegistry taxonomies,
        FieldValidator fields,
        IBlockSanitizer blockSanitizer,
        ISlugGenerator slugs,
        IHooks hooks,
        TimeProvider timeProvider,
        IObjectCache cache,
        ILogger<ContentStore> logger,
        ICurrentUser? currentUser = null,
        ITermStore? terms = null,
        ISiteOptions? siteOptions = null,
        ISiteInfo? site = null,
        SiteSnapshotProvider? siteSnapshots = null,
        IGeneralSettings? general = null,
        ICapabilityChecker? capabilities = null,
        IContentPasswordGate? passwords = null,
        IEnumerable<IContentCommitParticipant>? commitParticipants = null,
        PublicReadCache? publicReads = null,
        IDatabaseProvider? provider = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(statuses);
        ArgumentNullException.ThrowIfNull(taxonomies);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(blockSanitizer);
        ArgumentNullException.ThrowIfNull(slugs);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _types = types;
        _statuses = statuses;
        _taxonomies = taxonomies;
        _fields = fields;
        _blockSanitizer = blockSanitizer;
        _slugs = slugs;
        _hooks = hooks;
        _time = timeProvider;
        _siteOptions = siteOptions;
        _general = general;
        _site = site;
        _siteSnapshots = siteSnapshots;
        _cache = cache;
        _currentUser = currentUser;
        _capabilities = capabilities;
        _passwords = passwords;
        _commitParticipants = commitParticipants?.ToArray() ?? [];
        _publicReads = publicReads;
        _provider = provider;
        _terms = terms;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<ContentSaveResult> SaveAsync(ContentDraft draft, CancellationToken cancellationToken = default) =>
        SaveCoreAsync(draft, null, cancellationToken);

    private async Task<ContentSaveResult> SaveCoreAsync(ContentDraft draft, long? reservedId, CancellationToken cancellationToken,
        (long Id, DateTime CreatedAt)? restoreSnapshot = null, bool slugRetried = false)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var importKey = draft.Id is null ? draft.ImportKey : null;
        if (importKey is { } key && (key.Length > 64 || string.IsNullOrWhiteSpace(key)))
            throw new ContentException("新内容的导入来源键必须为 1 至 64 个字符。");
        var type = _types.Find(draft.Type) ?? throw new ContentException($"内容类型 {draft.Type} 没有注册");
        if (_statuses.Find(draft.Status) is null)
        {
            throw new ContentException($"状态「{draft.Status}」没有注册");
        }

        ContentRecord? row = null;
        Content? before = null;
        if (draft.Id is { } id)
        {
            row = await _db.Contents.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new ContentNotFoundException(id);
            if (row.Type != draft.Type)
            {
                throw new ContentException($"内容 {id} 的类型是 {row.Type}，不能改成 {draft.Type}");
            }

            if (row.Version != draft.Version)
            {
                throw new ContentConflictException(id, draft.Version);
            }

            // 改前的样子连术语一起取：被去掉的术语要重算计数，钩子拿到的 Before 也要有术语
            before = Map(row, (await LoadTermsAsync([row.Id], cancellationToken)).GetValueOrDefault(row.Id) ?? EmptyTerms);
        }

        if (before is not null && draft.BodyUpdate == ContentBodyUpdate.KeepExisting)
        {
            draft = draft with { Body = before.Body };
        }
        if (draft.BodyUpdate == ContentBodyUpdate.ReplaceWithRevision && (before is null || !type.Has(ContentFeature.Revisions)))
        {
            throw new ContentException("转换正文需要已有内容和修订支持。");
        }

        var title = draft.Title.Trim();
        var slug = draft.Slug?.Trim();
        if (string.IsNullOrEmpty(slug))
        {
            slug = before?.Slug ?? _slugs.Generate(title);
            if (slug.Length == 0)
            {
                slug = FallbackSlug;
            }
        }

        var reference = new ContentRef(draft.Id ?? 0, type.Name);
        draft = draft with
        {
            Title = title,
            Slug = slug,
            Locale = string.IsNullOrWhiteSpace(draft.Locale) ? before?.Locale ?? await SiteLocaleAsync(cancellationToken) : draft.Locale,
        };
        draft = await _hooks.ApplyAsync(ContentHooks.Normalize.For(type.Name), draft, reference, cancellationToken);

        if (!DefaultSlugGenerator.IsValid(draft.Slug))
        {
            throw new ContentException($"slug「{draft.Slug}」不合法：不能为空，不能含空白、斜杠、?、#、%");
        }

        var validation = _fields.Validate(type, draft.Fields, before?.Fields);
        var (customFields, customFieldErrors) = NormalizeCustomFields(type, draft.CustomFields);
        var (terms, termErrors) = await NormalizeTermsAsync(type, draft.Terms, draft.Format, cancellationToken);
        var featuredUrl = string.IsNullOrWhiteSpace(draft.FeaturedImageUrl) ? null : draft.FeaturedImageUrl.Trim();
        var featuredAlt = featuredUrl is null || string.IsNullOrWhiteSpace(draft.FeaturedImageAlt) ? null : draft.FeaturedImageAlt.Trim();
        var featuredErrors = new List<string>();
        if (draft.FeaturedMediaId is not null && featuredUrl is not null)
        {
            featuredErrors.Add("特色图不能同时指定媒体和外部图片地址");
        }

        if (draft.FeaturedMediaId is { } mediaId)
        {
            if (!type.Supports.HasFlag(ContentFeature.FeaturedImage))
            {
                featuredErrors.Add($"内容类型 {type.Name} 不支持特色图");
            }
            else if (!await _db.Contents.AsNoTracking().AnyAsync(c => c.Id == mediaId && c.Type == MediaContentType.Name, cancellationToken))
            {
                featuredErrors.Add($"特色图 {mediaId} 不是一条媒体");
            }
        }

        if (featuredUrl is not null)
        {
            if (!type.Supports.HasFlag(ContentFeature.FeaturedImage))
            {
                featuredErrors.Add($"内容类型 {type.Name} 不支持特色图");
            }
            else if (type.Name == MediaContentType.Name)
            {
                featuredErrors.Add("媒体类型不支持外部特色图地址");
            }
            else if (!InlineImage.IsSafeSource(featuredUrl))
            {
                featuredErrors.Add("外部特色图地址不合法，仅允许站内路径或 http(s) 图片地址");
            }
            else if (featuredAlt is { Length: > FeaturedImageLimits.MaxAltLength })
            {
                featuredErrors.Add($"特色图替代文本不能超过 {FeaturedImageLimits.MaxAltLength} 个字符");
            }
        }

        if (validation.Errors.Count > 0 || customFieldErrors.Count > 0 || termErrors.Count > 0 || featuredErrors.Count > 0)
        {
            ContentLog.FieldsRejected(_logger, type.Name, validation.Errors.Count + customFieldErrors.Count + termErrors.Count + featuredErrors.Count);
            return ContentSaveResult.Rejected([.. validation.Errors, .. customFieldErrors, .. termErrors, .. featuredErrors]);
        }

        terms = await WithDefaultTermsAsync(type, terms, cancellationToken);
        var uniqueSlug = await EnsureUniqueSlugAsync(type.Name, draft.Slug!, draft.Id, cancellationToken);
        draft = draft with
        {
            Fields = validation.Fields,
            CustomFields = customFields,
            Terms = terms,
            Body = draft.BodyUpdate == ContentBodyUpdate.KeepExisting && before is not null && before.Body.Equals(draft.Body)
                ? before.Body
                : _blockSanitizer.Sanitize(draft.Body, new SanitizeContext(draft.AllowUnfilteredHtml) { AllowCustomCss = draft.AllowCustomCss, DropUnsafeUrls = true }),
            Slug = uniqueSlug,
            FeaturedImageUrl = featuredUrl,
            FeaturedImageAlt = featuredAlt,
        };

        var saving = new ContentSaving(draft, before);
        await _hooks.DoAsync(ContentHooks.Saving.For(type.Name), saving, cancellationToken);
        if (saving.IsVetoed)
        {
            return ContentSaveResult.Rejected(saving.VetoReasons);
        }

        draft = saving.Draft;
        if (!string.Equals(draft.Slug, uniqueSlug, StringComparison.Ordinal))
        {
            if (!DefaultSlugGenerator.IsValid(draft.Slug))
                throw new ContentException($"slug「{draft.Slug}」不合法：不能为空，不能含空白、斜杠、?、#、%");
            draft = draft with { Slug = await EnsureUniqueSlugAsync(type.Name, draft.Slug!, draft.Id, cancellationToken) };
        }
        var now = _time.GetUtcNow();
        var publishedAt = draft.PublishedAt ?? (draft.Status == ContentStatus.Published ? before?.PublishedAt ?? now : null);
        if (draft.Status == ContentStatus.Scheduled && publishedAt is null)
        {
            return ContentSaveResult.Rejected(["定时发布必须指定发布时间"]);
        }

        if (row is null)
        {
            row = new ContentRecord
            {
                Id = reservedId ?? 0,
                ImportKey = importKey,
                Uid = Guid.CreateVersion7(),
                Type = type.Name,
                Status = draft.Status,
                Slug = draft.Slug!,
                Title = draft.Title,
                Body = draft.Body.ToJson(),
                Fields = SerializeFields(draft.Fields),
                Locale = draft.Locale!,
            };
            _db.Contents.Add(row);
        }
        else
        {
            row.Status = draft.Status;
            row.Slug = draft.Slug!;
            row.Title = draft.Title;
            row.Body = draft.Body.ToJson();
            row.Fields = SerializeFields(draft.Fields);
            row.Locale = draft.Locale!;
        }

        row.CustomFields = SerializeCustomFields(draft.CustomFields);
        row.Excerpt = string.IsNullOrWhiteSpace(draft.Excerpt) ? null : draft.Excerpt.Trim();
        row.FeaturedMediaId = draft.FeaturedMediaId;
        row.FeaturedImageUrl = draft.FeaturedImageUrl;
        row.FeaturedImageAlt = draft.FeaturedImageAlt;
        row.AuthorId = draft.AuthorId;
        row.ParentId = draft.ParentId;
        row.SortOrder = draft.SortOrder;
        row.Template = draft.Template;
        row.PublishedAt = publishedAt?.UtcDateTime;
        row.Password = string.IsNullOrWhiteSpace(draft.Password) ? null : draft.Password.Trim();
        row.Sticky = draft.Sticky && type.Has(ContentFeature.Sticky);
        // 页面默认关闭讨论。其他新内容沿用站点讨论设置，已有内容只接受显式更新。
        row.CommentsOpen = draft.CommentsOpen ?? before?.CommentsOpen ??
            (type.Name != "page" && (_siteOptions is null || (await _siteOptions.DiscussionAsync(cancellationToken)).AllowComments));

        var indexRows = _fields.IndexValues(type, draft.Fields).ToList();
        var changeTerms = before is null || !SameTerms(before.Terms, draft.Terms);
        var changeSlug = before is null || before.Slug != row.Slug;

        ContentRevisionRecord? revisionRow = null;
        ContentSaved change;
        try
        {
            // 内容行、索引行、术语关联、旧 slug、修订同一事务：先存内容拿到 ID，再整体替换从属行
            await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
            if (restoreSnapshot is { } snapshot &&
                (!await _db.LockContentForAutosaveAsync(row.Id, type.Name, cancellationToken) ||
                 !await _db.ContentRevisions.AsNoTracking().AnyAsync(revision => revision.ContentId == row.Id &&
                     revision.Id == snapshot.Id && revision.CreatedAt == snapshot.CreatedAt, cancellationToken)))
            {
                _db.Entry(row).State = EntityState.Detached;
                throw new ContentConflictException(ChangedRevision);
            }
            if (before is not null && changeTerms)
            {
                // 术语关系也出现在内容响应中。即使正文没变，保存时也要更新文章的时间和版本。
                _db.Entry(row).Property(static content => content.UpdatedAt).IsModified = true;
            }
            var wasPublished = before?.IsPublished == true;
            var isPublished = row.Status == ContentStatus.Published;
            var nonPublicOnly = !wasPublished && !isPublished;
            var suppressSideRowsPublic = nonPublicOnly && !(before is not null && changeSlug);

            await _db.SaveChangesAsync(cancellationToken);
            var contentId = row.Id;
            // 文案更新不覆盖未发生变化的关联行。真实索引变化仍可独立于原字段 JSON 被发现。
            if (before is null || !await IndexMatchesAsync(contentId, type.Name, indexRows, cancellationToken))
            {
                if (before is not null)
                {
                    using (nonPublicOnly ? DatabaseRevisionTrackingExtensions.SuppressPublicOutputRevision() : null)
                    {
                        await _db.ContentFieldIndex.Where(i => i.ContentId == contentId).ExecuteDeleteAsync(cancellationToken);
                    }
                }
                foreach (var (field, value) in indexRows)
                {
                    _db.ContentFieldIndex.Add(new ContentFieldIndexRecord
                    {
                        ContentId = contentId,
                        Type = type.Name,
                        Field = field,
                        ValueText = value.Text,
                        ValueNumber = value.Number,
                        ValueTime = value.Time?.UtcDateTime,
                        ValueRef = value.Reference,
                    });
                }
            }

            if (changeTerms)
            {
                if (before is not null)
                {
                    using (nonPublicOnly ? DatabaseRevisionTrackingExtensions.SuppressPublicOutputRevision() : null)
                    {
                        await _db.ContentTerms.Where(l => l.ContentId == contentId).ExecuteDeleteAsync(cancellationToken);
                    }
                }
                foreach (var (_, ids) in draft.Terms)
                {
                    for (var i = 0; i < ids.Count; i++)
                        _db.ContentTerms.Add(new ContentTermRecord { ContentId = contentId, TermId = ids[i], SortOrder = i });
                }
            }

            // 旧 slug：改了 slug 就记下旧的；新内容或新 slug 占用了别人的旧 slug，那条历史作废
            var currentSlug = row.Slug;
            var typeName = type.Name;
            if (changeSlug)
                await _db.ContentSlugHistory.Where(h => h.Type == typeName && h.Slug == currentSlug).ExecuteDeleteAsync(cancellationToken);
            if (before is not null && changeSlug)
            {
                _db.ContentSlugHistory.Add(new ContentSlugHistoryRecord { ContentId = contentId, Type = typeName, Slug = before.Slug, ChangedAt = now.UtcDateTime });
                ContentLog.SlugChanged(_logger, contentId, before.Slug, row.Slug);
            }

            // 修订：支持修订的类型，内容有变化或这次是发布时记一条；同一作者的自动保存作废；超出保留数的最旧的删掉
            if (type.Supports.HasFlag(ContentFeature.Revisions))
            {
                // 作者属文章；修订和自动保存属实际执笔人。无请求身份的导入与后台任务沿用草稿作者。
                var revisionAuthorId = _currentUser?.Id ?? draft.AuthorId;
                var publishing = row.Status == ContentStatus.Published && (before is null || !before.IsPublished);
                var changed = before is null || before.Title != row.Title || before.Excerpt != row.Excerpt || !before.Body.Equals(draft.Body) || !ContentFields.Equal(before.Fields, draft.Fields) || SerializeCustomFields(before.CustomFields) != row.CustomFields;
                if (before is not null && draft.BodyUpdate == ContentBodyUpdate.ReplaceWithRevision && !before.Body.Equals(draft.Body))
                {
                    await EnsurePreviousRevisionAsync(before, cancellationToken);
                }
                if (changed || publishing)
                {
                    revisionRow = new ContentRevisionRecord
                    {
                        ContentId = contentId,
                        Kind = RevisionKindName(publishing ? RevisionKind.Publish : RevisionKind.Manual),
                        AuthorId = revisionAuthorId,
                        Title = row.Title,
                        Excerpt = row.Excerpt,
                        Body = row.Body,
                        Fields = row.Fields,
                        CustomFields = row.CustomFields,
                        CreatedAt = now.UtcDateTime,
                    };
                    _db.ContentRevisions.Add(revisionRow);
                }

                if (before is not null)
                {
                    var autosave = RevisionKindName(RevisionKind.Autosave);
                    await _db.ContentRevisions.Where(r => r.ContentId == contentId && r.Kind == autosave && r.AuthorId == revisionAuthorId).ExecuteDeleteAsync(cancellationToken);
                }
            }

            using (suppressSideRowsPublic ? DatabaseRevisionTrackingExtensions.SuppressPublicOutputRevision() : null)
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            DetachSideRows();

            if (before is not null && revisionRow is not null && type.RevisionsToKeep > 0)
            {
                var keep = draft.BodyUpdate == ContentBodyUpdate.ReplaceWithRevision ? Math.Max(2, type.RevisionsToKeep) : type.RevisionsToKeep;
                var autosave = RevisionKindName(RevisionKind.Autosave);
                var stale = await _db.ContentRevisions.Where(r => r.ContentId == contentId && r.Kind != autosave)
                    .OrderByDescending(static r => r.CreatedAt).ThenByDescending(static r => r.Id).Skip(keep).Select(static r => r.Id).ToListAsync(cancellationToken);
                if (stale.Count > 0)
                {
                    await _db.ContentRevisions.Where(r => stale.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
                }
            }

            if (wasPublished || isPublished)
            {
                var beforeTerms = wasPublished
                    ? before!.Terms.Values.SelectMany(static ids => ids).ToHashSet()
                    : [];
                var afterTerms = isPublished
                    ? draft.Terms.Values.SelectMany(static ids => ids).ToHashSet()
                    : [];
                var added = afterTerms.Where(id => !beforeTerms.Contains(id)).ToList();
                var removed = beforeTerms.Where(id => !afterTerms.Contains(id)).ToList();
                if (added.Count > 0 || removed.Count > 0)
                {
                    await AdjustTermCountsAsync(added, removed, cancellationToken);
                }
            }
            change = new ContentSaved(Map(row, draft.Terms), before, before is null);
            foreach (var participant in _commitParticipants)
                await participant.PrepareSaveAsync(change, cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _db.ChangeTracker.Clear();
            throw new ContentConflictException($"内容 {row.Id} 已被别人修改，请重新读取后再改", ex);
        }
        catch (DbUpdateException ex) when (!slugRetried && before is null && reservedId is null && _db.Database.CurrentTransaction is null && _provider?.IsUniqueViolation(ex) == true)
        {
            var collidedSlug = row.Slug;
            _db.ChangeTracker.Clear();
            if (!await _db.Contents.AsNoTracking().AnyAsync(c => c.Type == type.Name && c.Slug == collidedSlug, cancellationToken))
            {
                throw new ContentException($"保存内容失败：{ex.GetBaseException().Message}", ex);
            }

            // 并发插入撞到唯一 slug：重算不重复 slug 后重试一次。
            return await SaveCoreAsync(draft with { Slug = await EnsureUniqueSlugAsync(type.Name, collidedSlug, null, cancellationToken) }, null, cancellationToken, restoreSnapshot, slugRetried: true);
        }
        catch (DbUpdateException ex)
        {
            _db.ChangeTracker.Clear();
            throw new ContentException($"保存内容失败：{ex.GetBaseException().Message}", ex);
        }
        catch
        {
            // SaveChanges 已接受过的实体快照不能留给同一导入作用域的下一次写入。
            _db.ChangeTracker.Clear();
            throw;
        }

        var content = change.Content;
        async Task NotifyAsync(CancellationToken token)
        {
            ContentLog.Saved(_logger, content.Id, content.Type, content.Slug, content.Status);
            await _hooks.DoAsync(ContentHooks.Saved.For(type.Name), change, token);
            if (before is null || before.Status != content.Status)
            {
                await _hooks.DoAsync(ContentHooks.StatusChanged.For(type.Name), new ContentStatusChanged(content, before?.Status, content.Status), token);
                if (content.IsPublished)
                    await _hooks.DoAsync(ContentHooks.Published.For(type.Name), new ContentPublished(content), token);
            }
            if (revisionRow is not null)
                await _hooks.DoAsync(ContentHooks.RevisionCreated.For(type.Name), new ContentRevisionCreated(MapRevision(revisionRow), content.Ref), token);
        }

        if (_groupNotifications is { } deferred)
        {
            deferred.Add((content.Type, NotifyAsync));
        }
        else
        {
            await _db.AfterSaveAsync(token =>
            {
                InvalidateQueries(content.Type);
                return NotifyAsync(token);
            }, cancellationToken);
        }
        return ContentSaveResult.Saved(content);
    }

    /// <summary>在独立作用域内准备真实目标 ID，整组提交后才对外发布保存通知。</summary>
    internal async Task<IReadOnlyList<Content>> CreateGroupAsync(IContentIdReservation allocator, int count,
        Func<IReadOnlyList<long>, IReadOnlyList<ContentDraft>> prepareDrafts, CancellationToken cancellationToken)
    {
        var created = new List<Content>(count);
        var notifications = new List<(string Type, Func<CancellationToken, Task> Notify)>();
        await using (var transaction = await _db.Database.BeginTransactionAsync(cancellationToken))
        {
            var ids = await allocator.ReserveContentIdsAsync(_db, count, cancellationToken);
            var drafts = prepareDrafts(Array.AsReadOnly(ids));
            if (drafts is null || drafts.Count != count || drafts.Any(static draft => draft is null || draft.Id.HasValue))
                throw new ContentException("成组创建必须为每个保留的 ID 提供一条新草稿。");
            _groupNotifications = notifications;
            try
            {
                for (var index = 0; index < count; index++)
                {
                    var result = await SaveCoreAsync(drafts[index], ids[index], cancellationToken);
                    if (result.Content is not { } content)
                        throw new ContentException(string.Join("；", result.Messages));
                    created.Add(content);
                }
                await transaction.CommitAsync(cancellationToken);
            }
            finally
            {
                _groupNotifications = null;
            }
        }
        foreach (var type in notifications.Select(static n => n.Type).Distinct(StringComparer.Ordinal))
            InvalidateQueries(type);
        foreach (var notice in notifications)
            await notice.Notify(CancellationToken.None);
        return created;
    }

    /// <inheritdoc />
    public async Task<Content?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Contents.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        return row is null ? null : await MapWithTermsAsync(row, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Content?> FindImportedAsync(string key, string type, string? slug, string? title, CancellationToken cancellationToken = default)
    {
        var rows = _db.Contents.AsNoTracking().Where(row => row.Type == type);
        var row = await rows.SingleOrDefaultAsync(row => row.ImportKey == key, cancellationToken);
        if (row is null && slug is not null)
            row = await rows.SingleOrDefaultAsync(row => row.ImportKey == null && row.Slug == slug && (title == null || row.Title == title), cancellationToken);
        return row is null ? null : Map(row, (await LoadTermsAsync([row.Id], cancellationToken)).GetValueOrDefault(row.Id) ?? EmptyTerms);
    }

    /// <inheritdoc />
    public async Task<Content?> FindAsync(string type, string slug, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        var row = await _db.Contents.AsNoTracking().SingleOrDefaultAsync(c => c.Type == type && c.Slug == slug, cancellationToken);
        return row is null ? null : await MapWithTermsAsync(row, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ContentPage> QueryAsync(ContentQuery query, CancellationToken cancellationToken = default) =>
        CachedQueryAsync(query, "", ExecuteQueryAsync, PublicQueryJson.Default.ContentPage, cancellationToken);

    /// <inheritdoc />
    public Task<ContentOutlinePage> QueryOutlineAsync(ContentQuery query, CancellationToken cancellationToken = default) =>
        CachedQueryAsync(query, "outline:", ExecuteOutlineAsync, PublicQueryJson.Default.ContentOutlinePage, cancellationToken);

    private bool HasDocumentSearchSanitizer => _hooks.HasHandlers(SearchHooks.Document);

    private sealed class UncacheableFullTextResultException(ContentPage page) : Exception
    {
        public ContentPage Page { get; } = page;
    }

    private async Task<T> CachedQueryAsync<T>(ContentQuery query, string keyPrefix,
        Func<NetPressDbContext, ContentQuery, ClaimsPrincipal, VisitorScope?, IReadOnlyList<IReadOnlyList<long>>, CancellationToken, Task<T>> execute,
        JsonTypeInfo<T> serializer, CancellationToken cancellationToken) where T : class
    {
        ArgumentNullException.ThrowIfNull(query);
        query = await ResolveWeekAsync(query, cancellationToken);
        var user = _currentUser?.Principal ?? NetPressClaims.SystemPrincipal;
        var visitor = await ReadVisitorScopeAsync(query, user, cancellationToken);
        var dynamicFullTextSearch = query.SearchBody && !string.IsNullOrWhiteSpace(query.Search)
            && (SearchProvider is { Capabilities.SupportsTransactionalIndexing: false } || _hooks.HasHandlers(SearchHooks.Querying));
        var authenticatedSearchWithHooks = HasDocumentSearchSanitizer && !string.IsNullOrWhiteSpace(query.Search)
            && (user.IsSystem() || user.Identities.Any(static identity => identity.IsAuthenticated));
        var bypass = query.NoCache || query.DocumentFilters.Count > 0 || query.OrderByNumber is not null || visitor is not null || _db.RequiresPrimaryRead || dynamicFullTextSearch || authenticatedSearchWithHooks;
        var publicQuery = query.Statuses is [ContentStatus.Published] && query.Types.Count > 0
            && query.Types.All(type => _types.Find(type)?.IsPublic == true);
        var replica = publicQuery ? Replica : null;
        bypass |= replica is { AllowsRequest: false };
        var dateScope = query.Year is not null ? $"zone:{SiteTimeZone()}:{SiteTime.Version}:" : "";
        var key = bypass ? null : keyPrefix + dateScope + QueryCacheKey(query, user);
        PublicReadCache.Entry? shared = null;
        if (!bypass && publicQuery && _publicReads is not null)
        {
            var selection = await _publicReads.SelectAsync(PublicReadAreas.Query, key!, null, cancellationToken);
            shared = selection.Entry;
            bypass = selection.Managed && shared is null;
            if (shared is not null && await shared.ReadAsync(cancellationToken) is { } bytes)
            {
                try
                {
                    if (JsonSerializer.Deserialize(bytes, serializer) is { } cached)
                        return cached;
                }
                catch (JsonException)
                {
                    // 使用当前查询和序列化契约重新生成条目。
                }
            }
        }
        if (bypass)
            replica = null;
        if (bypass || shared is not null || replica is not null)
        {
            try
            {
                var result = replica is null ? await ReadAsync(_db, cancellationToken) : await replica.ReadAsync(ReadAsync, cancellationToken);
                if (shared is not null && (result is not ContentPage page || !page.Items.Any(static item => item.IsProtected)))
                    await shared.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(result, serializer), cancellationToken);
                return result;
            }
            catch (UncacheableFullTextResultException ex)
            {
                return (T)(object)ex.Page;
            }
        }

        var termIds = await ReadTermIdsAsync(_db, bypassCache: false, cancellationToken);
        var tags = new List<string>(4 + termIds.Count) { CacheTags.Contents };
        if (query.Types.Count == 0)
        {
            tags.Add(CacheTags.AnyType);
        }
        else
        {
            tags.AddRange(query.Types.Select(CacheTags.Type));
        }

        if (query.AuthorId is { } authorId)
        {
            tags.Add(CacheTags.Author(authorId));
        }

        tags.AddRange(query.AuthorIds.Distinct().Select(CacheTags.Author));

        tags.AddRange(termIds.SelectMany(static ids => ids).Distinct().Select(CacheTags.Term));
        try
        {
            return await _cache.GetOrCreateAsync(key!, ct => new ValueTask<T>(execute(_db, query, user, null, termIds, ct)), tags, QueryCacheTtl, cancellationToken);
        }
        catch (UncacheableFullTextResultException ex)
        {
            return (T)(object)ex.Page;
        }

        async Task<T> ReadAsync(NetPressDbContext database, CancellationToken ct) =>
            await execute(database, query, user, visitor, await ReadTermIdsAsync(database, bypassCache: true, ct), ct);

        async Task<IReadOnlyList<IReadOnlyList<long>>> ReadTermIdsAsync(NetPressDbContext database, bool bypassCache, CancellationToken ct)
        {
            var resolved = new List<IReadOnlyList<long>>(query.TermFilters.Count);
            foreach (var filter in query.TermFilters)
                resolved.Add(await ResolveTermIdsAsync(filter, ct, bypassCache, database));
            return resolved;
        }
    }

    // 密码凭据只留在本次数据库查询中；带角色的结果不进入共享对象缓存。
    private sealed class VisitorScope(long userId, string[] publicTypes, string[] privateTypes, string? password)
    {
        internal long UserId { get; } = userId;
        internal string[] PublicTypes { get; } = publicTypes;
        internal string[] PrivateTypes { get; } = privateTypes;
        internal string? Password { get; } = password;
    }

    private async ValueTask<VisitorScope?> ReadVisitorScopeAsync(ContentQuery query, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (!query.VisitorVisibility || query.Statuses is not [ContentStatus.Published] || user.GetUserId() is not { } userId || userId <= 0 ||
            !user.Identities.Any(static identity => identity.IsAuthenticated))
        {
            return null;
        }

        var types = _types.All.Where(type => type.IsPublic && (query.Types.Count == 0 || query.Types.Contains(type.Name, StringComparer.Ordinal))).ToArray();
        var owned = _capabilities is null ? null : await _capabilities.CapabilitiesAsync(user, cancellationToken);
        var privateTypes = types.Where(type => owned?.Contains(Capabilities.Content(type.EffectiveCapabilityType, Capabilities.ReadPrivate)) == true)
            .Select(static type => type.Name).ToArray();
        return new VisitorScope(userId, [.. types.Select(static type => type.Name)], privateTypes,
            query.SearchBody && !string.IsNullOrWhiteSpace(query.Search) && !HasDocumentSearchSanitizer ? _passwords?.RememberedPassword() : null);
    }

    private async ValueTask<bool> CanSearchRawExcerptAsync(ContentQuery query, ClaimsPrincipal user, VisitorScope? visitor, CancellationToken cancellationToken)
    {
        if (!HasDocumentSearchSanitizer)
        {
            return true;
        }

        if (query.VisitorVisibility || visitor is not null)
        {
            return false;
        }

        if (user.IsSystem())
        {
            return true;
        }

        if (_capabilities is null || !user.Identities.Any(static identity => identity.IsAuthenticated))
        {
            return false;
        }

        var typeNames = query.Types.Count > 0 ? query.Types : [.. _types.All.Select(static t => t.Name)];
        if (typeNames.Count == 0)
        {
            return false;
        }

        var owned = await _capabilities.CapabilitiesAsync(user, cancellationToken);
        var userId = user.GetUserId();
        var ownAuthorOnly = userId is > 0 && query.AuthorId == userId && (query.AuthorIds.Count == 0 || query.AuthorIds.All(id => id == userId));
        foreach (var typeName in typeNames)
        {
            var definition = _types.Find(typeName);
            if (definition is null)
            {
                return false;
            }

            var capabilityType = definition.EffectiveCapabilityType;
            if (owned.Contains(Capabilities.Content(capabilityType, Capabilities.EditOthers)))
            {
                continue;
            }

            if (ownAuthorOnly && owned.Contains(Capabilities.Content(capabilityType, Capabilities.Edit)))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    /// <summary>按意图组合过滤条件（类型、状态、slug、ID、父级、作者、搜索、时间、字段、术语）→ 表达式钩子 → 占位翻译；分页与排序由调用方加。</summary>
    private IQueryable<IContentRow> BuildRows(ContentQuery query, ClaimsPrincipal user, IReadOnlyList<IReadOnlyList<long>> termIds, bool applyStatuses, VisitorScope? visitor = null, bool allowRawExcerptSearch = false) =>
        BuildRows(_db, query, user, termIds, applyStatuses, ParseBodySearch(query), visitor, allowRawExcerptSearch);

    private IQueryable<IContentRow> BuildRows(NetPressDbContext database, ContentQuery query, ClaimsPrincipal user, IReadOnlyList<IReadOnlyList<long>> termIds, bool applyStatuses, SearchTerms? search, VisitorScope? visitor, bool allowRawExcerptSearch = false)
    {
        // 单个类型 / 状态用等号而不是 IN：SQLite 上 EF 把集合参数翻译成 json_each 子查询，等号才能让 (type, status, published_at) 索引既过滤又排序
        IQueryable<IContentRow> rows = database.Contents.AsNoTracking();
        if (query.Types.Count == 1)
        {
            var type = query.Types[0];
            rows = rows.Where(c => c.Type == type);
        }
        else if (query.Types.Count > 0)
        {
            var types = query.Types;
            rows = rows.Where(c => types.Contains(c.Type));
        }

        if (!applyStatuses)
        {
        }
        else if (visitor is not null)
        {
            var publicTypes = visitor.PublicTypes;
            var privateTypes = visitor.PrivateTypes;
            var viewerId = visitor.UserId;
            rows = rows.Where(c => c.Status == ContentStatus.Published || c.Status == ContentStatus.Private &&
                (privateTypes.Contains(c.Type) || (c.AuthorId == viewerId && publicTypes.Contains(c.Type))));
        }
        else if (query.Statuses.Count == 1)
        {
            var status = query.Statuses[0];
            rows = rows.Where(c => c.Status == status);
        }
        else if (query.Statuses.Count > 0)
        {
            var statuses = query.Statuses;
            rows = rows.Where(c => statuses.Contains(c.Status));
        }

        if (query.PrivateAuthorId is { } privateAuthor)
        {
            rows = rows.Where(c => c.Status != ContentStatus.Private || c.AuthorId == privateAuthor);
        }

        if (query.ExcludeProtected)
        {
            rows = rows.Where(static c => EF.Property<string?>(c, nameof(ContentRecord.Password)) == null);
        }

        if (query.Slug is { } slug)
        {
            rows = rows.Where(c => c.Slug == slug);
        }
        if (query.Template is { } template)
        {
            rows = rows.Where(c => EF.Property<string?>(c, nameof(ContentRecord.Template)) == template);
        }

        if (query.Ids.Count > 0)
        {
            var ids = query.Ids;
            rows = rows.Where(c => ids.Contains(c.Id));
        }

        if (query.ExcludeIds.Count > 0)
        {
            var excluded = query.ExcludeIds;
            rows = rows.Where(c => !excluded.Contains(c.Id));
        }

        if (query.ParentId is { } parentId)
        {
            rows = rows.Where(c => c.ParentId == parentId);
        }

        if (query.ParentIds.Count > 0)
        {
            var parents = query.ParentIds;
            var unparented = parents.Contains(0);
            rows = rows.Where(c => c.ParentId.HasValue ? parents.Contains(c.ParentId.Value) : unparented);
        }

        if (query.AuthorId is { } authorId)
        {
            rows = rows.Where(c => c.AuthorId == authorId);
        }

        if (query.AuthorIds.Count > 0)
        {
            var authors = query.AuthorIds;
            rows = rows.Where(c => c.AuthorId.HasValue && authors.Contains(c.AuthorId.Value));
        }

        if (query.ExcludeAuthorIds.Count > 0)
        {
            var excluded = query.ExcludeAuthorIds;
            rows = rows.Where(c => !c.AuthorId.HasValue || !excluded.Contains(c.AuthorId.Value));
        }

        if (query.Sticky is { } sticky)
        {
            rows = rows.Where(c => c.Sticky == sticky);
        }

        if (search is not null)
        {
            rows = HasDocumentSearchSanitizer
                ? rows.Where(static _ => false)
                : ApplyBodySearch(database, rows, search, visitor);
        }
        else if (!query.SearchBody && !string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.Search.Trim().ToLowerInvariant()) + "%";
            rows = allowRawExcerptSearch
                ? rows.Where(c => EF.Functions.Like(ContentSearchFunctions.Fold(c.Title)!, pattern, DatabaseDialect.LikeEscape)
                    || (EF.Property<string?>(c, nameof(ContentRecord.Password)) == null && c.Excerpt != null && EF.Functions.Like(ContentSearchFunctions.Fold(c.Excerpt)!, pattern, DatabaseDialect.LikeEscape)))
                : rows.Where(c => EF.Functions.Like(ContentSearchFunctions.Fold(c.Title)!, pattern, DatabaseDialect.LikeEscape));
        }

        if (query.PublishedBefore is { } publishedBefore)
        {
            var cutoff = publishedBefore.UtcDateTime;
            rows = rows.Where(c => c.PublishedAt != null && c.PublishedAt <= cutoff);
        }

        if (query.PublicationFrom is { } fromDate)
        {
            var from = fromDate.UtcDateTime;
            rows = rows.Where(c => (c.PublishedAt ?? c.CreatedAt) >= from);
        }

        if (query.PublicationUntil is { } untilDate)
        {
            var until = untilDate.UtcDateTime;
            rows = rows.Where(c => (c.PublishedAt ?? c.CreatedAt) < until);
        }

        // 已发布/定时内容直接比较非空发布时间，保留既有索引路径；其他状态按排序规则回退创建时间。
        var publishedOnly = visitor is null && applyStatuses && query.Statuses.Count > 0 && query.Statuses.All(static status => status is ContentStatus.Published or ContentStatus.Scheduled);
        if (query.PublishedBeforeCursor is { } before)
        {
            var date = before.PublishedAt.UtcDateTime;
            var id = before.Id;
            rows = publishedOnly
                ? rows.Where(c => c.PublishedAt < date || (c.PublishedAt == date && c.Id < id))
                : rows.Where(c => (c.PublishedAt ?? c.CreatedAt) < date || ((c.PublishedAt ?? c.CreatedAt) == date && c.Id < id));
        }
        if (query.PublishedAfterCursor is { } after)
        {
            var date = after.PublishedAt.UtcDateTime;
            var id = after.Id;
            rows = publishedOnly
                ? rows.Where(c => c.PublishedAt > date || (c.PublishedAt == date && c.Id > id))
                : rows.Where(c => (c.PublishedAt ?? c.CreatedAt) > date || ((c.PublishedAt ?? c.CreatedAt) == date && c.Id > id));
        }

        if (query.UpdatedBefore is { } updatedBefore)
        {
            var cutoff = updatedBefore.UtcDateTime;
            rows = rows.Where(c => c.UpdatedAt < cutoff);
        }

        if (query.Year is { } year)
        {
            // 日期归档：站点时区里的那一年 / 月 / 日换成 UTC 的半开区间（SQLite 的 EF 不能比 DateTimeOffset，列存的是 UTC DateTime）
            if (!DateArchive.IsValid(year, query.Month, query.Day))
            {
                rows = rows.Where(static c => false);
            }
            else
            {
                var range = new DateArchive(year, query.Month, query.Day);
                var zone = SiteTimeZone();
                var from = range.Start == DateOnly.MinValue ? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc) : ToUtc(range.Start, zone);
                var lastDate = year == 9999 && (query.Month is null || query.Month == 12 && (query.Day is null || query.Day == 31));
                if (lastDate)
                {
                    rows = rows.Where(c => c.PublishedAt >= from || c.PublishedAt == null && c.CreatedAt >= from);
                }
                else
                {
                    var until = ToUtc(range.End, zone);
                    rows = rows.Where(c => c.PublishedAt >= from && c.PublishedAt < until ||
                        c.PublishedAt == null && c.CreatedAt >= from && c.CreatedAt < until);
                }
            }
        }

        if (query.Week is { } week)
        {
            if (query.Year is not { } weekYear || weekYear is < 1 or > 9999 || week is < 0 or > 53 || query.WeekStart is { } weekStart && (uint)weekStart > 6U)
                rows = rows.Where(static c => false);
            else
                rows = rows.Where(WeekPredicate(weekYear, week, query.WeekStart ?? DayOfWeek.Monday, SiteTimeZone()));
        }

        foreach (var filter in query.FieldFilters)
        {
            rows = rows.Where(FieldPredicate(database, query.Types, filter));
        }

        for (var i = 0; i < termIds.Count; i++)
        {
            rows = ApplyTermFilter(database, rows, termIds[i], query.TermFilters[i]);
        }

        rows = _hooks.Apply(ContentQueryHooks.Expression, rows, new QueryExpressionArgs(query, user)) ?? throw new ContentException("Query.Expression 钩子返回了 null");
        rows = RewriteFieldMatches(database, rows, query.Types);
        foreach (var filter in query.DocumentFilters)
            rows = FilterDocument(database, rows, filter);
        return rows;
    }

    private static IQueryable<IContentRow> FilterDocument(NetPressDbContext database, IQueryable<IContentRow> rows, ContentDocumentFilter filter)
    {
        if (filter.Slot is < 1 or > 3 || string.IsNullOrWhiteSpace(filter.Token) || filter.Token.Contains(':'))
            throw new ArgumentException("必须指定有效的文档索引槽位与标记。", nameof(filter));

        var slot = filter.Slot;
        var marker = ":" + filter.Token + ":";
        var documents = database.Documents.Where(d => d.PluginId == filter.PluginId && d.Collection == filter.Collection)
            .Select(d => new { d.Key, Value = slot == 1 ? d.Index1 : slot == 2 ? d.Index2 : d.Index3 });
#pragma warning disable CA1305 // 数字由数据库转换为固定的十进制文本；带区域参数的重载不能翻译为 SQL。
        return rows.Where(row => documents.Any(d => d.Key == row.Id.ToString() && d.Value != null
            && d.Value.StartsWith(EF.Property<int>(row, nameof(ContentRecord.Version)).ToString() + ":") && d.Value.Contains(marker)) != filter.Exclude);
#pragma warning restore CA1305
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, int>> CountByStatusAsync(ContentQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        query = await ResolveWeekAsync(query, cancellationToken);
        var user = _currentUser?.Principal ?? NetPressClaims.SystemPrincipal;
        var termIds = new List<IReadOnlyList<long>>(query.TermFilters.Count);
        foreach (var filter in query.TermFilters)
        {
            termIds.Add(await ResolveTermIdsAsync(filter, cancellationToken));
        }

        var allowRawExcerptSearch = !query.SearchBody && !string.IsNullOrWhiteSpace(query.Search) && await CanSearchRawExcerptAsync(query, user, null, cancellationToken);
        var rows = BuildRows(query, user, termIds, applyStatuses: false, allowRawExcerptSearch: allowRawExcerptSearch);
        var counts = await rows.GroupBy(static c => c.Status).Select(static g => new { Status = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        return counts.ToDictionary(static c => c.Status, static c => c.Count, StringComparer.Ordinal);
    }

    /// <summary>真正执行查询：意图过滤 → 表达式钩子 → 占位翻译 → 计数、排序、分页。查询在 <see cref="IContentRow"/> 上组合，EF 仍按 <see cref="ContentRecord"/> 翻译与物化。</summary>
    private async Task<ContentPage> ExecuteQueryAsync(NetPressDbContext database, ContentQuery query, ClaimsPrincipal user, VisitorScope? visitor, IReadOnlyList<IReadOnlyList<long>> termIds, CancellationToken cancellationToken)
    {
        var outcome = await TryExecuteFullTextSearchAsync(database, query, user, visitor, termIds, cancellationToken);
        if (outcome.Page is { } fullTextPage)
        {
            if (!outcome.Cacheable)
                throw new UncacheableFullTextResultException(fullTextPage);
            return fullTextPage;
        }
        var window = await ReadQueryWindowAsync(database, query, user, visitor, termIds, cancellationToken);
        if (window.Rows is null)
            return new ContentPage([], window.Page, window.Size, window.Total);
        var records = (await window.Rows.ToListAsync(cancellationToken)).Cast<ContentRecord>().ToList();
        var terms = await LoadTermsAsync([.. records.Select(static r => r.Id)], cancellationToken, database);
        return new ContentPage([.. records.Select(r => Map(r, terms.GetValueOrDefault(r.Id) ?? EmptyTerms))], window.Page, window.Size, window.Total);
    }

    private async Task<ContentOutlinePage> ExecuteOutlineAsync(NetPressDbContext database, ContentQuery query, ClaimsPrincipal user, VisitorScope? visitor, IReadOnlyList<IReadOnlyList<long>> termIds, CancellationToken cancellationToken)
    {
        var window = await ReadQueryWindowAsync(database, query, user, visitor, termIds, cancellationToken);
        if (window.Rows is null)
            return new ContentOutlinePage([], window.Page, window.Size, window.Total);
        var items = await window.Rows.Select(row => new ContentOutline(row.Id, row.ParentId, row.Type, row.Slug, row.Title)).ToListAsync(cancellationToken);
        return new ContentOutlinePage(items, window.Page, window.Size, window.Total);
    }

    private async Task<(IQueryable<IContentRow>? Rows, int Page, int Size, int Total)> ReadQueryWindowAsync(NetPressDbContext database, ContentQuery query, ClaimsPrincipal user, VisitorScope? visitor,
        IReadOnlyList<IReadOnlyList<long>> termIds, CancellationToken cancellationToken)
    {
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, ContentQuery.MaxPageSize);
        var search = ParseBodySearch(query);
        var allowRawExcerptSearch = !query.SearchBody && !string.IsNullOrWhiteSpace(query.Search) && await CanSearchRawExcerptAsync(query, user, visitor, cancellationToken);
        var rows = BuildRows(database, query, user, termIds, applyStatuses: true, search, visitor, allowRawExcerptSearch);

        var rawTotal = await rows.CountAsync(cancellationToken);
        var offset = Math.Max(query.Offset, 0);
        var total = Math.Max(rawTotal - offset, 0);
        var skip = (long)(page - 1) * size + offset;
        if (skip >= rawTotal)
        {
            return (null, page, size, total);
        }

        if (query.OrderByNumber is { } numberOrder)
            return (OrderByNumber(database, rows, numberOrder).Skip((int)skip).Take(size), page, size, total);

        IOrderedQueryable<IContentRow> ordered;
        if (query.OrderByField is { } fieldOrder)
        {
            ordered = OrderByField(database, rows, query.Types, fieldOrder);
        }
        else
        {
            // 只查已发布 / 定时的内容时发布时间一定有值，直接按它排，索引能用上；否则没发布的按创建时间
            var publishedOnly = visitor is null && query.Statuses.Count > 0 && query.Statuses.All(static s => s is ContentStatus.Published or ContentStatus.Scheduled);
            // 置顶排最前（首页）：先按 Sticky 排，再接原来的次序
            if (query.Order == ContentOrder.SearchRelevance && search is not null && !HasDocumentSearchSanitizer)
            {
                var rank = SearchRank(database, search, visitor);
                var ranked = query.StickyFirst
                    ? rows.OrderByDescending(c => c.Sticky).ThenBy(rank)
                    : rows.OrderBy(rank);
                ordered = Then(ranked, ContentOrder.PublishedDescending, publishedOnly);
            }
            else
            {
                ordered = query.StickyFirst
                    ? Then(rows.OrderByDescending(c => c.Sticky), query.Order, publishedOnly)
                    : Order(rows, query.Order, publishedOnly);
            }
        }

        static IOrderedQueryable<IContentRow> Order(IQueryable<IContentRow> rows, ContentOrder order, bool publishedOnly) => order switch
        {
            ContentOrder.PublishedAscending when publishedOnly => rows.OrderBy(c => c.PublishedAt).ThenBy(c => c.Id),
            ContentOrder.PublishedAscending => rows.OrderBy(c => c.PublishedAt ?? c.CreatedAt).ThenBy(c => c.Id),
            ContentOrder.UpdatedDescending => rows.OrderByDescending(c => c.UpdatedAt).ThenByDescending(c => c.Id),
            ContentOrder.UpdatedAscending => rows.OrderBy(c => c.UpdatedAt).ThenBy(c => c.Id),
            ContentOrder.SlugAscending => rows.OrderBy(c => c.Slug).ThenBy(c => c.Id),
            ContentOrder.SlugDescending => rows.OrderByDescending(c => c.Slug).ThenByDescending(c => c.Id),
            ContentOrder.AuthorAscending => rows.OrderBy(c => c.AuthorId ?? 0).ThenBy(c => c.Id),
            ContentOrder.AuthorDescending => rows.OrderByDescending(c => c.AuthorId ?? 0).ThenByDescending(c => c.Id),
            ContentOrder.ParentAscending => rows.OrderBy(c => c.ParentId ?? 0).ThenBy(c => c.Id),
            ContentOrder.ParentDescending => rows.OrderByDescending(c => c.ParentId ?? 0).ThenByDescending(c => c.Id),
            ContentOrder.DiscussionAscending => rows.OrderBy(c => EF.Property<bool>(c, nameof(ContentRecord.CommentsOpen))).ThenBy(c => c.Id),
            ContentOrder.DiscussionDescending => rows.OrderByDescending(c => EF.Property<bool>(c, nameof(ContentRecord.CommentsOpen))).ThenByDescending(c => c.Id),
            ContentOrder.TitleAscending => rows.OrderBy(c => c.Title).ThenBy(c => c.Id),
            ContentOrder.TitleDescending => rows.OrderByDescending(c => c.Title).ThenByDescending(c => c.Id),
            ContentOrder.SortOrder => rows.OrderBy(c => c.SortOrder).ThenBy(c => c.Title).ThenBy(c => c.Id),
            ContentOrder.SortOrderDescending => rows.OrderByDescending(c => c.SortOrder).ThenByDescending(c => c.Title).ThenByDescending(c => c.Id),
            ContentOrder.PublishedDescending when publishedOnly => rows.OrderByDescending(c => c.PublishedAt).ThenByDescending(c => c.Id),
            _ => rows.OrderByDescending(c => c.PublishedAt ?? c.CreatedAt).ThenByDescending(c => c.Id),
        };

        static IOrderedQueryable<IContentRow> Then(IOrderedQueryable<IContentRow> rows, ContentOrder order, bool publishedOnly) => order switch
        {
            ContentOrder.PublishedAscending when publishedOnly => rows.ThenBy(c => c.PublishedAt).ThenBy(c => c.Id),
            ContentOrder.PublishedAscending => rows.ThenBy(c => c.PublishedAt ?? c.CreatedAt).ThenBy(c => c.Id),
            ContentOrder.UpdatedDescending => rows.ThenByDescending(c => c.UpdatedAt).ThenByDescending(c => c.Id),
            ContentOrder.UpdatedAscending => rows.ThenBy(c => c.UpdatedAt).ThenBy(c => c.Id),
            ContentOrder.SlugAscending => rows.ThenBy(c => c.Slug).ThenBy(c => c.Id),
            ContentOrder.SlugDescending => rows.ThenByDescending(c => c.Slug).ThenByDescending(c => c.Id),
            ContentOrder.AuthorAscending => rows.ThenBy(c => c.AuthorId ?? 0).ThenBy(c => c.Id),
            ContentOrder.AuthorDescending => rows.ThenByDescending(c => c.AuthorId ?? 0).ThenByDescending(c => c.Id),
            ContentOrder.ParentAscending => rows.ThenBy(c => c.ParentId ?? 0).ThenBy(c => c.Id),
            ContentOrder.ParentDescending => rows.ThenByDescending(c => c.ParentId ?? 0).ThenByDescending(c => c.Id),
            ContentOrder.DiscussionAscending => rows.ThenBy(c => EF.Property<bool>(c, nameof(ContentRecord.CommentsOpen))).ThenBy(c => c.Id),
            ContentOrder.DiscussionDescending => rows.ThenByDescending(c => EF.Property<bool>(c, nameof(ContentRecord.CommentsOpen))).ThenByDescending(c => c.Id),
            ContentOrder.TitleAscending => rows.ThenBy(c => c.Title).ThenBy(c => c.Id),
            ContentOrder.TitleDescending => rows.ThenByDescending(c => c.Title).ThenByDescending(c => c.Id),
            ContentOrder.SortOrder => rows.ThenBy(c => c.SortOrder).ThenBy(c => c.Title).ThenBy(c => c.Id),
            ContentOrder.SortOrderDescending => rows.ThenByDescending(c => c.SortOrder).ThenByDescending(c => c.Title).ThenByDescending(c => c.Id),
            ContentOrder.PublishedDescending when publishedOnly => rows.ThenByDescending(c => c.PublishedAt).ThenByDescending(c => c.Id),
            _ => rows.ThenByDescending(c => c.PublishedAt ?? c.CreatedAt).ThenByDescending(c => c.Id),
        };
        return (ordered.Skip((int)skip).Take(size), page, size, total);
    }

    /// <summary>缓存键：查询规格加完整身份（认证方式、角色、令牌范围和插件声明）。声明变化后的请求不复用旧权限下的结果。</summary>
    private static string QueryCacheKey(ContentQuery query, ClaimsPrincipal user)
    {
        var text = new StringBuilder(256);
        // 所有可变文本带长度前缀，值中的逗号、分号和竖线不能改变查询结构。
        StringBuilder AppendValue(string? value) => text.Append((value?.Length ?? -1).ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        using var identity = new MemoryStream();
        using (var writer = new BinaryWriter(identity, Encoding.UTF8, leaveOpen: true))
        {
            user.WriteTo(writer);
        }

        text.Append(Convert.ToHexStringLower(SHA256.HashData(identity.GetBuffer().AsSpan(0, (int)identity.Length)))).Append('|');
        foreach (var type in query.Types)
            AppendValue(type);
        text.Append('|');
        foreach (var status in query.Statuses)
            AppendValue(status);
        text.Append('|');
        AppendValue(query.Slug).Append('|');
        AppendValue(query.Template).Append('|');
        text.AppendJoin(',', query.Ids.Select(static id => id.ToString(CultureInfo.InvariantCulture))).Append('|');
        text.AppendJoin(',', query.ExcludeIds.Select(static id => id.ToString(CultureInfo.InvariantCulture))).Append('|');
        text.Append(query.ParentId?.ToString(CultureInfo.InvariantCulture)).Append('|');
        text.Append(query.AuthorId?.ToString(CultureInfo.InvariantCulture)).Append('|');
        text.AppendJoin(',', query.ParentIds.Distinct().Order().Select(static id => id.ToString(CultureInfo.InvariantCulture))).Append('|');
        text.AppendJoin(',', query.AuthorIds.Distinct().Order().Select(static id => id.ToString(CultureInfo.InvariantCulture))).Append('|');
        text.AppendJoin(',', query.ExcludeAuthorIds.Distinct().Order().Select(static id => id.ToString(CultureInfo.InvariantCulture))).Append('|');
        AppendValue(query.Search).Append('|');
        text.Append(query.SearchBody ? 'b' : '-').Append(query.VisitorVisibility ? 'v' : '-').Append(query.ExcludeProtected ? 'p' : '-').Append('|');
        text.Append(query.Page.ToString(CultureInfo.InvariantCulture)).Append('|');
        text.Append(query.PageSize.ToString(CultureInfo.InvariantCulture)).Append('|');
        text.Append(query.Offset.ToString(CultureInfo.InvariantCulture)).Append('|');
        text.Append(query.Order.ToString()).Append('|');
        text.Append(query.Sticky switch { true => "s1", false => "s0", null => "" }).Append('|');
        text.Append(query.StickyFirst ? "f" : "").Append('|');
        foreach (var filter in query.FieldFilters)
        {
            AppendValue(filter.Field).Append(':').Append(filter.Op.ToString()).Append(':');
            AppendValue(filter.Value).Append(';');
        }

        text.Append('|');
        if (query.OrderByField is { } order)
        {
            AppendValue(order.Field).Append(order.Descending ? " desc" : " asc");
        }

        text.Append('|');
        foreach (var filter in query.TermFilters)
        {
            AppendValue(filter.Taxonomy).Append(':');
            foreach (var slug in filter.Slugs)
                AppendValue(slug);
            text.Append(':').AppendJoin(',', filter.Ids.Select(static id => id.ToString(CultureInfo.InvariantCulture))).Append(':').Append(filter.IncludeChildren ? '1' : '0').Append(':').Append(filter.Exclude ? '1' : '0').Append(':').Append(filter.MatchUnassigned ? '1' : '0').Append(';');
        }

        text.Append('|').Append(query.PublishedBefore?.UtcTicks.ToString(CultureInfo.InvariantCulture));
        text.Append('|').Append(query.PublicationFrom?.UtcTicks.ToString(CultureInfo.InvariantCulture));
        text.Append('|').Append(query.PublicationUntil?.UtcTicks.ToString(CultureInfo.InvariantCulture));
        text.Append('|').Append(query.PublishedBeforeCursor?.PublishedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)).Append(':').Append(query.PublishedBeforeCursor?.Id.ToString(CultureInfo.InvariantCulture));
        text.Append('|').Append(query.PublishedAfterCursor?.PublishedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)).Append(':').Append(query.PublishedAfterCursor?.Id.ToString(CultureInfo.InvariantCulture));
        text.Append('|').Append(query.PrivateAuthorId?.ToString(CultureInfo.InvariantCulture));
        text.Append('|').Append(query.UpdatedBefore?.UtcTicks.ToString(CultureInfo.InvariantCulture));
        text.Append('|').Append(query.Year?.ToString(CultureInfo.InvariantCulture)).Append('-').Append(query.Month?.ToString(CultureInfo.InvariantCulture)).Append('-').Append(query.Day?.ToString(CultureInfo.InvariantCulture));
        text.Append('|').Append(query.Week?.ToString(CultureInfo.InvariantCulture)).Append(':').Append(query.WeekStart is { } weekStart ? ((int)weekStart).ToString(CultureInfo.InvariantCulture) : "");
        return "contents:query:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>站点时区；没有站点信息或认不出的时区按 UTC。</summary>
    private string SiteTimeZone() => SiteTime.ZoneId(_site?.Current.TimeZone);

    /// <summary>站点本地日期的首个有效 UTC 时刻，由跨平台 IANA 规则统一计算。</summary>
    private static DateTime ToUtc(DateOnly day, string zone) => SiteTime.StartUtc(day, zone);

    /// <summary>保存 / 删除某类型的内容后：该类型的查询、不限类型的查询全部失效。</summary>
    private void InvalidateQueries(string type)
    {
        _cache.RemoveByTag(CacheTags.Type(type));
        _cache.RemoveByTag(CacheTags.AnyType);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) =>
        DeleteAsync(id, null, cancellationToken);

    /// <inheritdoc />
    public Task<bool> DeleteVersionAsync(long id, int expectedVersion, CancellationToken cancellationToken = default) =>
        DeleteAsync(id, expectedVersion, cancellationToken);

    private async Task<bool> DeleteAsync(long id, int? expectedVersion, CancellationToken cancellationToken)
    {
        try
        {
            return await _db.SaveBatchAsync(async ct =>
            {
                var row = await _db.Contents.SingleOrDefaultAsync(c => c.Id == id, ct);
                if (row is null)
                {
                    return (false, false);
                }

                if (expectedVersion is { } version && row.Version != version)
                {
                    throw new ContentConflictException(id, version);
                }

                var wasPublished = row.Status == ContentStatus.Published;
                var termIds = wasPublished
                    ? await _db.ContentTerms.AsNoTracking().Where(l => l.ContentId == id).Select(static l => l.TermId).ToListAsync(ct)
                    : [];
                var deletedRef = new ContentRef(row.Id, row.Type);

                // 先通知提交参与者（例如媒体清理需在级联删除 media_files 前读取物理文件路径并清理特色图引用）。
                foreach (var participant in _commitParticipants)
                {
                    await participant.PrepareDeleteAsync(deletedRef, ct);
                }

                _db.Contents.Remove(row);
                await _db.SaveChangesAsync(ct);
                if (termIds.Count > 0)
                {
                    await AdjustTermCountsAsync([], termIds, ct);
                }

                await _db.AfterSaveAsync(async token =>
                {
                    if (deletedRef.Type == "media")
                    {
                        _siteSnapshots?.Refresh();
                    }

                    InvalidateQueries(deletedRef.Type);
                    await _hooks.DoAsync(ContentHooks.Deleted.For(deletedRef.Type), deletedRef, token);
                }, ct);
                return (true, true);
            }, cancellationToken);
        }
        catch (DbUpdateConcurrencyException) when (expectedVersion.HasValue)
        {
            _db.ChangeTracker.Clear();
            throw new ContentConflictException(id, expectedVersion.Value);
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <inheritdoc />
    public Task<int> CountRevisionsAsync(long contentId, CancellationToken cancellationToken = default)
    {
        var autosave = RevisionKindName(RevisionKind.Autosave);
        return _db.ContentRevisions.CountAsync(row => row.ContentId == contentId && row.Kind != autosave, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RevisionHeader>> RevisionHeadersAsync(long contentId, bool includeAutosaves = false, CancellationToken cancellationToken = default)
    {
        var rows = await OrderedRevisions(contentId, includeAutosaves)
            .Select(static r => new { r.Id, r.Kind, r.AuthorId, r.Title, r.CreatedAt }).ToListAsync(cancellationToken);
        return [.. rows.Select(static r => new RevisionHeader(r.Id, ParseRevisionKind(r.Kind), r.AuthorId, r.Title, new DateTimeOffset(DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc))))];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Revision>> RevisionsAsync(long contentId, bool includeAutosaves = false, CancellationToken cancellationToken = default)
    {
        var rows = await OrderedRevisions(contentId, includeAutosaves).ToListAsync(cancellationToken);
        return [.. rows.Select(MapRevision)];
    }

    // 已有站点或导入数据可能缺少当前版本的正式修订。与转换一起提交，冲突或否决时一并撤销。
    private async Task EnsurePreviousRevisionAsync(Content before, CancellationToken cancellationToken)
    {
        var latest = await OrderedRevisions(before.Id, includeAutosaves: false).FirstOrDefaultAsync(cancellationToken);
        var body = before.Body.ToJson();
        var fields = SerializeFields(before.Fields);
        var customFields = SerializeCustomFields(before.CustomFields);
        if (latest is not null && latest.Body == body && latest.Title == before.Title && latest.Excerpt == before.Excerpt &&
            latest.Fields == fields && latest.CustomFields == customFields)
        {
            return;
        }

        _db.ContentRevisions.Add(new ContentRevisionRecord
        {
            ContentId = before.Id,
            Kind = RevisionKindName(RevisionKind.Manual),
            AuthorId = before.AuthorId,
            Title = before.Title,
            Excerpt = before.Excerpt,
            Body = body,
            Fields = fields,
            CustomFields = customFields,
            CreatedAt = before.UpdatedAt.UtcDateTime,
        });
        await _db.SaveChangesAsync(cancellationToken);
    }

    private IQueryable<ContentRevisionRecord> OrderedRevisions(long contentId, bool includeAutosaves)
    {
        var source = _db.ContentRevisions.AsNoTracking().Where(r => r.ContentId == contentId);
        if (!includeAutosaves)
        {
            var autosave = RevisionKindName(RevisionKind.Autosave);
            source = source.Where(r => r.Kind != autosave);
        }

        return source.OrderByDescending(static r => r.CreatedAt).ThenByDescending(static r => r.Id);
    }

    /// <inheritdoc />
    public async Task<Revision?> GetAutosaveAsync(long contentId, long authorId, CancellationToken cancellationToken = default)
    {
        var autosave = RevisionKindName(RevisionKind.Autosave);
        var row = await _db.ContentRevisions.AsNoTracking().Where(r => r.ContentId == contentId && r.AuthorId == authorId && r.Kind == autosave)
            .OrderByDescending(static r => r.CreatedAt).ThenByDescending(static r => r.Id).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : MapRevision(row);
    }

    /// <inheritdoc />
    public async Task<Revision?> GetRevisionAsync(long revisionId, CancellationToken cancellationToken = default)
    {
        var row = await _db.ContentRevisions.AsNoTracking().SingleOrDefaultAsync(r => r.Id == revisionId, cancellationToken);
        return row is null ? null : MapRevision(row);
    }

    /// <inheritdoc />
    public Task<ContentSaveResult> RestoreAsync(long contentId, long revisionId, int version, CancellationToken cancellationToken = default) =>
        RestoreCoreAsync(contentId, revisionId, version, null, cancellationToken);

    /// <inheritdoc />
    public Task<ContentSaveResult> RestoreSnapshotAsync(long contentId, long revisionId, int version, DateTimeOffset revisionAt, CancellationToken cancellationToken = default) =>
        RestoreCoreAsync(contentId, revisionId, version, revisionAt, cancellationToken);

    private async Task<ContentSaveResult> RestoreCoreAsync(long contentId, long revisionId, int version, DateTimeOffset? revisionAt, CancellationToken cancellationToken)
    {
        var content = await GetAsync(contentId, cancellationToken) ?? throw new ContentNotFoundException(contentId);
        var revision = await GetRevisionAsync(revisionId, cancellationToken);
        if (revision is null || revision.ContentId != contentId)
        {
            throw new ContentNotFoundException($"修订 {revisionId} 不存在或不属于内容 {contentId}");
        }
        if (revisionAt is { } expected && revision.CreatedAt != expected)
        {
            throw new ContentConflictException(ChangedRevision);
        }

        var allowUnfiltered = _capabilities is not null && _currentUser is not null
            && await _capabilities.HasAsync(_currentUser.Principal, Capabilities.HtmlUnfiltered, cancellationToken);
        var draft = content.ToDraft() with
        {
            Version = version,
            Title = revision.Title,
            Excerpt = revision.Excerpt,
            Body = revision.Body,
            BodyUpdate = revision.Body.Equals(content.Body) ? ContentBodyUpdate.KeepExisting : ContentBodyUpdate.ReplaceWithRevision,
            AllowUnfilteredHtml = allowUnfiltered,
            Fields = revision.Fields,
            CustomFields = revision.CustomFields,
        };
        var result = await SaveCoreAsync(draft, null, cancellationToken, revisionAt is { } seen ? (revisionId, seen.UtcDateTime) : null);
        if (result.Content is { } restored)
        {
            await _hooks.DoAsync(ContentHooks.Restored.For(restored.Type), new ContentRestored(restored, revision), cancellationToken);
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<Revision> AutosaveAsync(ContentDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var id = draft.Id ?? throw new ContentException("自动保存只对已有内容：草稿必须带 ID");
        var type = _types.Find(draft.Type) ?? throw new ContentException($"内容类型 {draft.Type} 没有注册");
        if (!type.Supports.HasFlag(ContentFeature.Revisions))
        {
            throw new ContentException($"内容类型 {type.Name} 不支持修订，不能自动保存");
        }

        var validation = _fields.Validate(type, draft.Fields);
        if (validation.Errors.Count > 0)
            throw new ContentException(string.Join("；", validation.Errors));

        var (customFields, errors) = NormalizeCustomFields(type, draft.CustomFields);
        if (errors.Count > 0)
            throw new ContentException(string.Join("；", errors));

        await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (!await _db.LockContentForAutosaveAsync(id, type.Name, cancellationToken))
        {
            throw new ContentNotFoundException(id);
        }

        if (draft.BodyUpdate != ContentBodyUpdate.Replace || draft.Version >= 0)
        {
            var stored = await _db.Contents.AsNoTracking().Where(c => c.Id == id).Select(c => new { c.Version, c.Body }).SingleAsync(cancellationToken);
            if (stored.Version != draft.Version)
            {
                throw new ContentConflictException(id, draft.Version);
            }
            if (draft.BodyUpdate == ContentBodyUpdate.KeepExisting)
            {
                draft = draft with { Body = BlockTree.Parse(stored.Body) };
            }
        }

        var sanitizedBody = draft.BodyUpdate == ContentBodyUpdate.KeepExisting
            ? draft.Body
            : _blockSanitizer.Sanitize(draft.Body, new SanitizeContext(draft.AllowUnfilteredHtml) { AllowCustomCss = draft.AllowCustomCss, DropUnsafeUrls = true });

        var autosave = RevisionKindName(RevisionKind.Autosave);
        var authorId = _currentUser?.Id ?? draft.AuthorId;
        // 历史版本可能已产生多条。更新最近的一条，让旧快照的链接仍可读取。
        var row = await _db.ContentRevisions.Where(r => r.ContentId == id && r.Kind == autosave && r.AuthorId == authorId)
            .OrderByDescending(static r => r.CreatedAt).ThenByDescending(static r => r.Id).FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            row = new ContentRevisionRecord { ContentId = id, Kind = autosave, AuthorId = authorId, Title = "", Body = "{}", Fields = "{}" };
            _db.ContentRevisions.Add(row);
        }

        row.Title = draft.Title.Trim();
        row.Excerpt = string.IsNullOrWhiteSpace(draft.Excerpt) ? null : draft.Excerpt.Trim();
        row.Body = sanitizedBody.ToJson();
        row.Fields = SerializeFields(validation.Fields);
        row.CustomFields = SerializeCustomFields(customFields);
        var now = _time.GetUtcNow().UtcDateTime;
        // 同一条自动保存会被覆盖，数据库截断时间精度后仍需有可区分的快照。
        var next = row.CreatedAt.AddMilliseconds(1);
        row.CreatedAt = now >= next ? now : next;
        await _db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        DetachSideRows();
        return MapRevision(row);
    }

    /// <inheritdoc />
    public async Task<Content?> FindBySlugHistoryAsync(IReadOnlyList<string> types, string slug, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        if (types.Count == 0)
        {
            return null;
        }

        var row = await _db.ContentSlugHistory.AsNoTracking()
            .Where(h => types.Contains(h.Type) && h.Slug == slug)
            .Join(_db.Contents.AsNoTracking(), static h => h.ContentId, static c => c.Id, static (h, c) => c)
            .OrderBy(static c => c.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : await MapWithTermsAsync(row, cancellationToken);
    }

    /// <summary>把持久化行转成内容。</summary>
    /// <param name="row">行。</param>
    /// <returns>内容。</returns>
    public static Content Map(ContentRecord row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new Content
        {
            Id = row.Id,
            Uid = row.Uid,
            Type = row.Type,
            Status = row.Status,
            Slug = row.Slug,
            Title = row.Title,
            Excerpt = row.Excerpt,
            Body = BlockTree.Parse(row.Body),
            Fields = DeserializeFields(row.Fields),
            CustomFields = DeserializeCustomFields(row.CustomFields),
            FeaturedMediaId = row.FeaturedMediaId,
            FeaturedImageUrl = row.FeaturedImageUrl,
            FeaturedImageAlt = row.FeaturedImageAlt,
            AuthorId = row.AuthorId,
            ParentId = row.ParentId,
            SortOrder = row.SortOrder,
            Template = row.Template,
            Locale = row.Locale,
            Password = row.Password,
            Sticky = row.Sticky,
            CommentsOpen = row.CommentsOpen,
            PublishedAt = row.PublishedAt is { } published ? new DateTimeOffset(DateTime.SpecifyKind(published, DateTimeKind.Utc)) : null,
            CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)),
            UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)),
            Version = row.Version,
        };
    }

    /// <summary>把持久化行与术语关联转成内容。</summary>
    /// <param name="row">行。</param>
    /// <param name="terms">分类法 → 术语 ID。</param>
    /// <returns>内容。</returns>
    public static Content Map(ContentRecord row, IReadOnlyDictionary<string, IReadOnlyList<long>> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return Map(row) with { Terms = terms };
    }

    /// <summary>把修订行转成修订。</summary>
    /// <param name="row">行。</param>
    /// <returns>修订。</returns>
    public static Revision MapRevision(ContentRevisionRecord row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new Revision
        {
            Id = row.Id,
            ContentId = row.ContentId,
            Kind = ParseRevisionKind(row.Kind),
            AuthorId = row.AuthorId,
            Title = row.Title,
            Excerpt = row.Excerpt,
            Body = BlockTree.Parse(row.Body),
            Fields = DeserializeFields(row.Fields),
            CustomFields = DeserializeCustomFields(row.CustomFields),
            CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)),
        };
    }

    private static RevisionKind ParseRevisionKind(string kind) => kind switch
    {
        "publish" => RevisionKind.Publish,
        "autosave" => RevisionKind.Autosave,
        _ => RevisionKind.Manual,
    };

    private static string RevisionKindName(RevisionKind kind) => kind switch
    {
        RevisionKind.Publish => "publish",
        RevisionKind.Autosave => "autosave",
        _ => "manual",
    };

    private async Task<Content> MapWithTermsAsync(ContentRecord row, CancellationToken cancellationToken)
    {
        var terms = await LoadTermsAsync([row.Id], cancellationToken);
        return Map(row, terms.GetValueOrDefault(row.Id) ?? EmptyTerms);
    }

    private static bool SameTerms(IReadOnlyDictionary<string, IReadOnlyList<long>> before, IReadOnlyDictionary<string, IReadOnlyList<long>> after) =>
        before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var ids) && pair.Value.SequenceEqual(ids));

    private sealed record IndexedValue(string Type, string Field, string? Text, decimal? Number, DateTime? Time, long? Reference);

    private async Task<bool> IndexMatchesAsync(long id, string type, List<(string Field, FieldIndexValue Value)> expected, CancellationToken cancellationToken)
    {
        var actual = await _db.ContentFieldIndex.AsNoTracking().Where(row => row.ContentId == id)
            .Select(row => new IndexedValue(row.Type, row.Field, row.ValueText, row.ValueNumber, row.ValueTime, row.ValueRef))
            .ToListAsync(cancellationToken);
        if (actual.Count != expected.Count)
            return false;
        var counts = actual.ToLookup(static row => row);
        return expected.Select(item => new IndexedValue(type, item.Field, item.Value.Text, item.Value.Number, item.Value.Time?.UtcDateTime, item.Value.Reference))
            .GroupBy(static row => row).All(group => counts[group.Key].Count() == group.Count());
    }

    /// <summary>一批内容的术语关联：内容 ID → 分类法 → 术语 ID（按关联顺序）。</summary>
    private async Task<Dictionary<long, IReadOnlyDictionary<string, IReadOnlyList<long>>>> LoadTermsAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken, NetPressDbContext? database = null)
    {
        var source = database ?? _db;
        var result = new Dictionary<long, IReadOnlyDictionary<string, IReadOnlyList<long>>>();
        if (contentIds.Count == 0)
        {
            return result;
        }

        var rows = await source.ContentTerms.AsNoTracking()
            .Where(l => contentIds.Contains(l.ContentId))
            .Join(source.Terms.AsNoTracking(), static l => l.TermId, static t => t.Id, static (l, t) => new { l.ContentId, l.SortOrder, t.Taxonomy, TermId = t.Id })
            .OrderBy(static x => x.ContentId).ThenBy(static x => x.Taxonomy).ThenBy(static x => x.SortOrder)
            .ToListAsync(cancellationToken);
        foreach (var group in rows.GroupBy(static x => x.ContentId))
        {
            var byTaxonomy = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
            foreach (var taxonomy in group.GroupBy(static x => x.Taxonomy))
            {
                byTaxonomy[taxonomy.Key] = [.. taxonomy.Select(static x => x.TermId)];
            }

            result[group.Key] = byTaxonomy;
        }

        return result;
    }

    /// <summary>校验术语关联：分类法要挂在该类型上，术语要存在且属于该分类法；去重；空列表当没有。</summary>
    private async Task<(IReadOnlyDictionary<string, IReadOnlyList<long>> Terms, IReadOnlyList<string> Errors)> NormalizeTermsAsync(ContentTypeDefinition type, IReadOnlyDictionary<string, IReadOnlyList<long>> submitted, string? format, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var normalized = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        if (format is not null)
        {
            if (type.Name != "post" || _taxonomies.Find(PostFormats.Taxonomy) is null || _terms is null
                || (format != PostFormats.Standard && !PostFormats.All.Contains(format, StringComparer.Ordinal)))
            {
                return (normalized, ["此内容不支持所选的文章形式。"]);
            }

            var assigned = new Dictionary<string, IReadOnlyList<long>>(submitted, StringComparer.Ordinal);
            if (format == PostFormats.Standard)
            {
                assigned.Remove(PostFormats.Taxonomy);
            }
            else
            {
                var slug = "post-format-" + format;
                var term = await _terms.FindAsync(PostFormats.Taxonomy, slug, cancellationToken);
                if (term is null)
                {
                    var saved = await _terms.SaveAsync(new TermDraft(PostFormats.Taxonomy) { Name = slug, Slug = slug }, cancellationToken);
                    if (saved.Term is null)
                        return (normalized, saved.Messages);
                    term = saved.Term;
                }
                assigned[PostFormats.Taxonomy] = [term.Id];
            }
            submitted = assigned;
        }
        if (submitted.Count == 0)
        {
            return (normalized, errors);
        }

        var allIds = submitted.Values.SelectMany(static ids => ids).Distinct().ToList();
        var known = allIds.Count == 0
            ? new Dictionary<long, string>()
            : await _db.Terms.AsNoTracking().Where(t => allIds.Contains(t.Id)).Select(static t => new { t.Id, t.Taxonomy }).ToDictionaryAsync(static t => t.Id, static t => t.Taxonomy, cancellationToken);
        foreach (var (taxonomyName, ids) in submitted)
        {
            if (ids.Count == 0)
            {
                continue;
            }

            var taxonomy = _taxonomies.Find(taxonomyName);
            if (taxonomy is null)
            {
                errors.Add($"分类法 {taxonomyName} 没有注册");
                continue;
            }

            if (!taxonomy.AppliesTo(type))
            {
                errors.Add($"分类法 {taxonomyName} 没有挂在内容类型 {type.Name} 上");
                continue;
            }

            var distinct = new List<long>(ids.Count);
            foreach (var id in ids)
            {
                if (distinct.Contains(id))
                {
                    continue;
                }

                if (!known.TryGetValue(id, out var owner) || owner != taxonomyName)
                {
                    errors.Add($"术语 {id} 不存在或不属于分类法 {taxonomyName}");
                    continue;
                }

                distinct.Add(id);
            }

            if (distinct.Count > 0)
            {
                if (taxonomyName == PostFormats.Taxonomy && distinct.Count > 1)
                    errors.Add("文章只能选择一种形式。");
                normalized[taxonomyName] = distinct;
            }
        }

        return (normalized, errors);
    }

    /// <summary>
    /// 有默认术语的分类法（<see cref="TaxonomyDefinition.DefaultTerm"/>）一个术语都没选时挂上默认术语
    /// （同 WordPress wp_insert_post：文章没选分类就进「默认文章分类」）。
    /// </summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<long>>> WithDefaultTermsAsync(ContentTypeDefinition type, IReadOnlyDictionary<string, IReadOnlyList<long>> terms, CancellationToken cancellationToken)
    {
        if (_terms is null)
        {
            return terms;
        }

        Dictionary<string, IReadOnlyList<long>>? result = null;
        foreach (var taxonomy in _taxonomies.ForContentType(type))
        {
            if (taxonomy.DefaultTerm is null || (terms.TryGetValue(taxonomy.Name, out var ids) && ids.Count > 0))
            {
                continue;
            }

            if (await _terms.DefaultAsync(taxonomy.Name, cancellationToken) is { } fallback)
            {
                result ??= new Dictionary<string, IReadOnlyList<long>>(terms, StringComparer.Ordinal);
                result[taxonomy.Name] = [fallback.Id];
            }
        }

        return result ?? terms;
    }

    /// <summary>按增减差量原子更新术语的已发布内容数，避免并发保存时以绝对计数覆盖彼此增量。</summary>
    private async Task AdjustTermCountsAsync(List<long> increment, List<long> decrement, CancellationToken cancellationToken)
    {
        if (increment.Count > 0)
        {
            await _db.Terms.Where(t => increment.Contains(t.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(static t => t.Count, static t => t.Count + 1), cancellationToken);
        }

        if (decrement.Count > 0)
        {
            await _db.Terms.Where(t => decrement.Contains(t.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(static t => t.Count, static t => t.Count > 0 ? t.Count - 1 : 0), cancellationToken);
        }
    }

    /// <summary>术语过滤先把 slug 解析成 ID（分层分类法连后代一起），结果按分类法与术语缓存（任何术语变动都失效）。包含与排除共用解析结果。</summary>
    private async Task<IReadOnlyList<long>> ResolveTermIdsAsync(TermFilter filter, CancellationToken cancellationToken, bool bypass = false, NetPressDbContext? database = null)
    {
        var source = database ?? _db;
        var taxonomy = _taxonomies.Find(filter.Taxonomy) ?? throw new ContentException($"分类法 {filter.Taxonomy} 没有注册");
        var keyBuilder = new StringBuilder(64);
        keyBuilder.Append("terms:resolve:")
            .Append(taxonomy.Name.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(taxonomy.Name).Append('|')
            .Append(filter.IncludeChildren ? '1' : '0').Append('|');
        foreach (var slug in filter.Slugs)
        {
            keyBuilder.Append(slug.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(slug).Append(',');
        }

        keyBuilder.Append('|').AppendJoin(',', filter.Ids.Select(static id => id.ToString(CultureInfo.InvariantCulture)));
        var key = keyBuilder.ToString();
        return bypass ? await ReadAsync(cancellationToken) : await _cache.GetOrCreateAsync(key, ReadAsync, [CacheTags.Terms], TermResolveTtl, cancellationToken);

        async ValueTask<IReadOnlyList<long>> ReadAsync(CancellationToken ct)
        {
            var taxonomyName = taxonomy.Name;
            var ids = new HashSet<long>();
            if (filter.Ids.Count > 0)
            {
                var requestedIds = filter.Ids;
                ids.UnionWith(await source.Terms.AsNoTracking().Where(t => t.Taxonomy == taxonomyName && requestedIds.Contains(t.Id)).Select(static t => t.Id).ToListAsync(ct));
            }
            if (filter.Slugs.Count > 0)
            {
                var slugs = filter.Slugs;
                ids.UnionWith(await source.Terms.AsNoTracking().Where(t => t.Taxonomy == taxonomyName && slugs.Contains(t.Slug)).Select(static t => t.Id).ToListAsync(ct));
            }

            if (ids.Count > 0 && filter.IncludeChildren && taxonomy.Hierarchical)
            {
                var parents = await source.Terms.AsNoTracking().Where(t => t.Taxonomy == taxonomyName && t.ParentId != null).Select(static t => new { t.Id, ParentId = t.ParentId!.Value }).ToListAsync(ct);
                var byParent = parents.ToLookup(static t => t.ParentId, static t => t.Id);
                var frontier = new Queue<long>(ids);
                while (frontier.Count > 0)
                {
                    foreach (var child in byParent[frontier.Dequeue()])
                    {
                        if (ids.Add(child))
                        {
                            frontier.Enqueue(child);
                        }
                    }
                }
            }

            return [.. ids.Order()];
        }
    }

    /// <summary>术语过滤翻译成关联表的 EXISTS / NOT EXISTS 子查询。</summary>
    private static IQueryable<IContentRow> ApplyTermFilter(NetPressDbContext database, IQueryable<IContentRow> rows, IReadOnlyList<long> ids, TermFilter filter)
    {
        var exclude = filter.Exclude;
        if (filter.MatchUnassigned)
        {
            var taxonomy = filter.Taxonomy;
            var assigned = database.ContentTerms.Join(database.Terms.Where(term => term.Taxonomy == taxonomy), static link => link.TermId, static term => term.Id, static (link, term) => link.ContentId);
            var matching = database.ContentTerms.Where(link => ids.Contains(link.TermId)).Select(static link => link.ContentId);
            return exclude
                ? rows.Where(row => assigned.Contains(row.Id) && !matching.Contains(row.Id))
                : rows.Where(row => !assigned.Contains(row.Id) || matching.Contains(row.Id));
        }
        if (ids.Count == 0)
        {
            return exclude ? rows : rows.Where(static c => false);
        }

        var matches = database.ContentTerms.Where(link => ids.Contains(link.TermId)).Select(link => link.ContentId);
        return exclude ? rows.Where(row => !matches.Contains(row.Id)) : rows.Where(row => matches.Contains(row.Id));
    }

    /// <summary>从属行（索引、术语关联、修订）只写不读：写完就不再跟踪，免得下次整体替换或删内容时跟踪器按旧行级联、与库里对不上。</summary>
    private void DetachSideRows()
    {
        foreach (var entry in _db.ChangeTracker.Entries().Where(static e => e.Entity is ContentFieldIndexRecord or ContentTermRecord or ContentRevisionRecord or ContentSlugHistoryRecord).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private static string SerializeFields(IReadOnlyDictionary<string, JsonElement> fields) =>
        fields.Count == 0 ? "{}" : JsonSerializer.Serialize(new Dictionary<string, JsonElement>(fields), BlockTreeJsonContext.Default.DictionaryStringJsonElement);

    internal static Dictionary<string, JsonElement> DeserializeFields(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}"
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(json, BlockTreeJsonContext.Default.DictionaryStringJsonElement) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>字段过滤翻译成索引表的子查询：存在一行（字段名相同、值满足比较）；「不等于」是不存在相等的行。</summary>
    [SuppressMessage("Globalization", "CA1309:使用序数字符串比较", Justification = "string.Compare 由 EF 翻译成 SQL 的比较，排序规则由数据库列决定")]
    private Expression<Func<IContentRow, bool>> FieldPredicate(NetPressDbContext database, IReadOnlyList<string> types, FieldFilter filter)
    {
        var kind = ResolveIndexKind(types, filter.Field);
        var field = filter.Field;
        // 先按 (内容类型、字段、索引值) 找出匹配 ID；重复字段值和缺失字段都遵循原有集合语义。
        var index = database.ContentFieldIndex.Where(i => i.Field == field);
        if (types.Count == 1)
        {
            var type = types[0];
            index = index.Where(i => i.Type == type);
        }
        else if (types.Count > 1)
        {
            index = index.Where(i => types.Contains(i.Type));
        }
        Expression<Func<ContentFieldIndexRecord, bool>> matches;
        switch (kind)
        {
            case FieldIndexKind.Text:
            {
                var value = filter.Value;
                var pattern = filter.Op switch
                {
                    FieldOp.Contains => "%" + DatabaseDialect.EscapeLike(value) + "%",
                    FieldOp.StartsWith => DatabaseDialect.EscapeLike(value) + "%",
                    _ => "",
                };
                matches = filter.Op switch
                {
                    FieldOp.Equal or FieldOp.NotEqual => i => i.ValueText == value,
                    FieldOp.Contains or FieldOp.StartsWith => i => i.ValueText != null && EF.Functions.Like(i.ValueText, pattern, DatabaseDialect.LikeEscape),
                    FieldOp.Greater => i => string.Compare(i.ValueText, value) > 0,
                    FieldOp.GreaterOrEqual => i => string.Compare(i.ValueText, value) >= 0,
                    FieldOp.Less => i => string.Compare(i.ValueText, value) < 0,
                    FieldOp.LessOrEqual => i => string.Compare(i.ValueText, value) <= 0,
                    _ => throw new ContentException($"字段「{field}」不支持比较符 {filter.Op}"),
                };
                break;
            }

            case FieldIndexKind.Number:
            {
                if (!decimal.TryParse(filter.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                {
                    throw new ContentException($"字段「{field}」按数字索引，「{filter.Value}」不是数字");
                }

                matches = filter.Op switch
                {
                    FieldOp.Equal or FieldOp.NotEqual => i => i.ValueNumber == value,
                    FieldOp.Greater => i => i.ValueNumber > value,
                    FieldOp.GreaterOrEqual => i => i.ValueNumber >= value,
                    FieldOp.Less => i => i.ValueNumber < value,
                    FieldOp.LessOrEqual => i => i.ValueNumber <= value,
                    _ => throw new ContentException($"字段「{field}」按数字索引，不支持比较符 {filter.Op}"),
                };
                break;
            }

            case FieldIndexKind.Time:
            {
                if (!DateTimeOffset.TryParse(filter.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var parsed))
                {
                    throw new ContentException($"字段「{field}」按时间索引，「{filter.Value}」不是 ISO 8601 时间");
                }

                var value = parsed.UtcDateTime;
                matches = filter.Op switch
                {
                    FieldOp.Equal or FieldOp.NotEqual => i => i.ValueTime == value,
                    FieldOp.Greater => i => i.ValueTime > value,
                    FieldOp.GreaterOrEqual => i => i.ValueTime >= value,
                    FieldOp.Less => i => i.ValueTime < value,
                    FieldOp.LessOrEqual => i => i.ValueTime <= value,
                    _ => throw new ContentException($"字段「{field}」按时间索引，不支持比较符 {filter.Op}"),
                };
                break;
            }

            case FieldIndexKind.Reference:
            {
                if (!long.TryParse(filter.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                {
                    throw new ContentException($"字段「{field}」按引用索引，「{filter.Value}」不是 ID");
                }

                matches = filter.Op switch
                {
                    FieldOp.Equal or FieldOp.NotEqual => i => i.ValueRef == value,
                    _ => throw new ContentException($"字段「{field}」按引用索引，只支持等于与不等于"),
                };
                break;
            }

            default:
                throw new ContentException($"字段「{field}」不可查询：没有在内容类型上声明为可索引，或字段类型不可索引");
        }
        var ids = index.Where(matches).Select(i => i.ContentId);
        return filter.Op == FieldOp.NotEqual ? row => !ids.Contains(row.Id) : row => ids.Contains(row.Id);
    }

    /// <summary>把表达式钩子留下的 <see cref="ContentFieldMatch.Matches"/> 占位换成索引表的子查询。</summary>
    private IQueryable<IContentRow> RewriteFieldMatches(NetPressDbContext database, IQueryable<IContentRow> rows, IReadOnlyList<string> types)
    {
        var rewritten = new FieldMatchRewriter(this, database, types).Visit(rows.Expression);
        return ReferenceEquals(rewritten, rows.Expression) ? rows : rows.Provider.CreateQuery<IContentRow>(rewritten);
    }

    /// <summary>按字段排序：取该内容此字段索引值里最小的一个做键（多值字段按最小值），没有索引行的排在一头，再按 ID 稳定。</summary>
    private IOrderedQueryable<IContentRow> OrderByField(NetPressDbContext database, IQueryable<IContentRow> rows, IReadOnlyList<string> types, FieldOrder order)
    {
        var field = order.Field;
        var index = database.ContentFieldIndex;
        return ResolveIndexKind(types, field) switch
        {
            FieldIndexKind.Text => Order(rows, c => index.Where(i => i.ContentId == c.Id && i.Field == field).Min(i => i.ValueText), order.Descending),
            FieldIndexKind.Number => Order(rows, c => index.Where(i => i.ContentId == c.Id && i.Field == field).Min(i => i.ValueNumber), order.Descending),
            FieldIndexKind.Time => Order(rows, c => index.Where(i => i.ContentId == c.Id && i.Field == field).Min(i => i.ValueTime), order.Descending),
            FieldIndexKind.Reference => Order(rows, c => index.Where(i => i.ContentId == c.Id && i.Field == field).Min(i => i.ValueRef), order.Descending),
            _ => throw new ContentException($"字段「{field}」不可排序：没有在内容类型上声明为可索引，或字段类型不可索引"),
        };
    }

    private static IOrderedQueryable<IContentRow> Order<TKey>(IQueryable<IContentRow> rows, Expression<Func<IContentRow, TKey>> key, bool descending) =>
        descending ? rows.OrderByDescending(key).ThenByDescending(static c => c.Id) : rows.OrderBy(key).ThenBy(static c => c.Id);

    /// <summary>字段过滤只对指定了类型的查询有意义：在查询的类型里找声明了该字段且可索引的定义。</summary>
    private FieldIndexKind ResolveIndexKind(IReadOnlyList<string> types, string field)
    {
        if (types.Count == 0)
        {
            throw new ContentException($"按字段「{field}」过滤或排序必须先指定内容类型");
        }

        foreach (var typeName in types)
        {
            if (_types.Find(typeName) is { } type && _fields.IndexKindOf(type, field) is var kind && kind != FieldIndexKind.None)
            {
                return kind;
            }
        }

        return FieldIndexKind.None;
    }

    /// <summary>把 <see cref="ContentFieldMatch.Matches"/> 调用换成对应的谓词体（参数替换成调用里的内容行）。字段名、比较符、值可以是常量或捕获的变量。</summary>
    private sealed class FieldMatchRewriter(ContentStore store, NetPressDbContext database, IReadOnlyList<string> types) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(ContentFieldMatch) && node.Method.Name == nameof(ContentFieldMatch.Matches))
            {
                var filter = new FieldFilter(Evaluate<string>(node.Arguments[1]), Evaluate<FieldOp>(node.Arguments[2]), Evaluate<string>(node.Arguments[3]));
                var predicate = store.FieldPredicate(database, types, filter);
                return new ParameterReplacer(predicate.Parameters[0], Visit(node.Arguments[0])).Visit(predicate.Body);
            }

            return base.VisitMethodCall(node);
        }

        private static T Evaluate<T>(Expression expression) =>
            expression is ConstantExpression constant ? (T)constant.Value! : Expression.Lambda<Func<T>>(expression).Compile()();
    }

    private sealed class ParameterReplacer(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? replacement : base.VisitParameter(node);
    }

    private async Task<string> SiteLocaleAsync(CancellationToken cancellationToken) =>
        _siteLocale ??= await _db.Sites.AsNoTracking().OrderBy(static s => s.Id).Select(static s => s.Locale).FirstOrDefaultAsync(cancellationToken) ?? DefaultLocale;

    /// <summary>同一类型内 slug 唯一：被占用就加 <c>-2</c>、<c>-3</c>……</summary>
    private Task<string> EnsureUniqueSlugAsync(string type, string slug, long? excludeId, CancellationToken cancellationToken)
    {
        var slugs = _db.Contents.Where(c => c.Type == type && (excludeId == null || c.Id != excludeId)).Select(static c => c.Slug);
        return UniqueSlug.FindAsync(slugs, slug, cancellationToken);
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ContentPage))]
[JsonSerializable(typeof(ContentOutlinePage))]
[JsonSerializable(typeof(ContentAncestorPath))]
[JsonSerializable(typeof(IReadOnlyList<ContentDateCount>), TypeInfoPropertyName = "DateCounts")]
internal sealed partial class PublicQueryJson : JsonSerializerContext;
