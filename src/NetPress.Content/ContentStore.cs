using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Media;

namespace NetPress.Contents;

/// <summary>
/// <see cref="IContentStore"/> 的 EF 实现，请求作用域。写入路径：校验类型与状态 → 生成 slug → <c>Content.Normalize</c> →
/// 字段与术语校验、区块树清洗 → 保证 slug 唯一 → <c>Content.Saving</c>（可否决）→ 并发检查并写库（内容行、字段索引行、术语关联、
/// 旧 slug、修订同一事务）→ <c>Content.Saved</c> / <c>StatusChanged</c> / <c>Published</c> / <c>RevisionCreated</c>。
/// 字段或术语校验不通过按「被拒绝」返回，原因列在 <see cref="ContentSaveResult.Messages"/>。
/// </summary>
public sealed class ContentStore : IContentStore
{
    private const string FallbackSlug = "untitled";
    private const string DefaultLocale = "zh-CN";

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
    private readonly ILogger<ContentStore> _logger;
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
    /// <param name="logger">日志。</param>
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
        ILogger<ContentStore> logger)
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
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ContentSaveResult> SaveAsync(ContentDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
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

            before = Map(row);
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

        var validation = _fields.Validate(type, draft.Fields);
        var (terms, termErrors) = await NormalizeTermsAsync(type, draft.Terms, cancellationToken);
        var featuredErrors = new List<string>();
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

        if (validation.Errors.Count > 0 || termErrors.Count > 0 || featuredErrors.Count > 0)
        {
            ContentLog.FieldsRejected(_logger, type.Name, validation.Errors.Count + termErrors.Count + featuredErrors.Count);
            return ContentSaveResult.Rejected([.. validation.Errors, .. termErrors, .. featuredErrors]);
        }

        draft = draft with
        {
            Fields = validation.Fields,
            Terms = terms,
            Body = _blockSanitizer.Sanitize(draft.Body, new SanitizeContext(draft.AllowUnfilteredHtml)),
            Slug = await EnsureUniqueSlugAsync(type.Name, draft.Slug!, draft.Id, cancellationToken),
        };

        var saving = new ContentSaving(draft, before);
        await _hooks.DoAsync(ContentHooks.Saving.For(type.Name), saving, cancellationToken);
        if (saving.IsVetoed)
        {
            return ContentSaveResult.Rejected(saving.VetoReasons);
        }

        draft = saving.Draft;
        var now = _time.GetUtcNow();
        var publishedAt = draft.PublishedAt ?? (draft.Status == ContentStatus.Published ? before?.PublishedAt ?? now : null);

        if (row is null)
        {
            row = new ContentRecord
            {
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

        row.Excerpt = string.IsNullOrWhiteSpace(draft.Excerpt) ? null : draft.Excerpt.Trim();
        row.FeaturedMediaId = draft.FeaturedMediaId;
        row.AuthorId = draft.AuthorId;
        row.ParentId = draft.ParentId;
        row.SortOrder = draft.SortOrder;
        row.Template = draft.Template;
        row.PublishedAt = publishedAt?.UtcDateTime;

        var indexRows = _fields.IndexValues(type, draft.Fields).ToList();
        var affectedTerms = new HashSet<long>(draft.Terms.Values.SelectMany(static ids => ids));
        if (before is not null)
        {
            affectedTerms.UnionWith(before.Terms.Values.SelectMany(static ids => ids));
        }

        ContentRevisionRecord? revisionRow = null;
        try
        {
            // 内容行、索引行、术语关联、旧 slug、修订同一事务：先存内容拿到 ID，再整体替换从属行
            await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
            await _db.SaveChangesAsync(cancellationToken);
            var contentId = row.Id;
            if (before is not null)
            {
                await _db.ContentFieldIndex.Where(i => i.ContentId == contentId).ExecuteDeleteAsync(cancellationToken);
                await _db.ContentTerms.Where(l => l.ContentId == contentId).ExecuteDeleteAsync(cancellationToken);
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

            foreach (var (_, ids) in draft.Terms)
            {
                for (var i = 0; i < ids.Count; i++)
                {
                    _db.ContentTerms.Add(new ContentTermRecord { ContentId = contentId, TermId = ids[i], SortOrder = i });
                }
            }

            // 旧 slug：改了 slug 就记下旧的；新内容或新 slug 占用了别人的旧 slug，那条历史作废
            var currentSlug = row.Slug;
            var typeName = type.Name;
            await _db.ContentSlugHistory.Where(h => h.Type == typeName && h.Slug == currentSlug).ExecuteDeleteAsync(cancellationToken);
            if (before is not null && before.Slug != row.Slug)
            {
                _db.ContentSlugHistory.Add(new ContentSlugHistoryRecord { ContentId = contentId, Type = typeName, Slug = before.Slug, ChangedAt = now.UtcDateTime });
                ContentLog.SlugChanged(_logger, contentId, before.Slug, row.Slug);
            }

            // 修订：支持修订的类型，内容有变化或这次是发布时记一条；同一作者的自动保存作废；超出保留数的最旧的删掉
            if (type.Supports.HasFlag(ContentFeature.Revisions))
            {
                var publishing = row.Status == ContentStatus.Published && (before is null || !before.IsPublished);
                var changed = before is null || before.Title != row.Title || before.Excerpt != row.Excerpt || !before.Body.Equals(draft.Body) || !ContentFields.Equal(before.Fields, draft.Fields);
                if (changed || publishing)
                {
                    revisionRow = new ContentRevisionRecord
                    {
                        ContentId = contentId,
                        Kind = RevisionKindName(publishing ? RevisionKind.Publish : RevisionKind.Manual),
                        AuthorId = draft.AuthorId,
                        Title = row.Title,
                        Excerpt = row.Excerpt,
                        Body = row.Body,
                        Fields = row.Fields,
                        CreatedAt = now.UtcDateTime,
                    };
                    _db.ContentRevisions.Add(revisionRow);
                }

                var authorId = draft.AuthorId;
                var autosave = RevisionKindName(RevisionKind.Autosave);
                await _db.ContentRevisions.Where(r => r.ContentId == contentId && r.Kind == autosave && r.AuthorId == authorId).ExecuteDeleteAsync(cancellationToken);
            }

            await _db.SaveChangesAsync(cancellationToken);
            DetachSideRows();

            if (revisionRow is not null && type.RevisionsToKeep > 0)
            {
                var keep = type.RevisionsToKeep;
                var autosave = RevisionKindName(RevisionKind.Autosave);
                var stale = await _db.ContentRevisions.Where(r => r.ContentId == contentId && r.Kind != autosave)
                    .OrderByDescending(static r => r.CreatedAt).ThenByDescending(static r => r.Id).Skip(keep).Select(static r => r.Id).ToListAsync(cancellationToken);
                if (stale.Count > 0)
                {
                    await _db.ContentRevisions.Where(r => stale.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
                }
            }

            await RecountTermsAsync(affectedTerms, cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ContentConflictException($"内容 {row.Id} 已被别人修改，请重新读取后再改", ex);
        }
        catch (DbUpdateException ex)
        {
            throw new ContentException($"保存内容失败：{ex.GetBaseException().Message}", ex);
        }

        var content = Map(row, draft.Terms);
        ContentLog.Saved(_logger, content.Id, content.Type, content.Slug, content.Status);

        await _hooks.DoAsync(ContentHooks.Saved.For(type.Name), new ContentSaved(content, before, before is null), cancellationToken);
        if (before is null || before.Status != content.Status)
        {
            await _hooks.DoAsync(ContentHooks.StatusChanged.For(type.Name), new ContentStatusChanged(content, before?.Status, content.Status), cancellationToken);
            if (content.IsPublished)
            {
                await _hooks.DoAsync(ContentHooks.Published.For(type.Name), new ContentPublished(content), cancellationToken);
            }
        }

        if (revisionRow is not null)
        {
            await _hooks.DoAsync(ContentHooks.RevisionCreated.For(type.Name), new ContentRevisionCreated(MapRevision(revisionRow), content.Ref), cancellationToken);
        }

        return ContentSaveResult.Saved(content);
    }

    /// <inheritdoc />
    public async Task<Content?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Contents.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        return row is null ? null : await MapWithTermsAsync(row, cancellationToken);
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
    public async Task<ContentPage> QueryAsync(ContentQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, ContentQuery.MaxPageSize);
        if (query.Types.Count == 0 && query.Ids.Count == 0 && query.Slug is null && query.Search is null && query.ParentId is null && query.AuthorId is null && query.Statuses.Count == 0)
        {
            // 不限任何条件时仍然分页，不做特殊处理
        }

        var source = _db.Contents.AsNoTracking().AsQueryable();
        if (query.Types.Count > 0)
        {
            var types = query.Types;
            source = source.Where(c => types.Contains(c.Type));
        }

        if (query.Statuses.Count > 0)
        {
            var statuses = query.Statuses;
            source = source.Where(c => statuses.Contains(c.Status));
        }

        if (query.Slug is { } slug)
        {
            source = source.Where(c => c.Slug == slug);
        }

        if (query.Ids.Count > 0)
        {
            var ids = query.Ids;
            source = source.Where(c => ids.Contains(c.Id));
        }

        if (query.ParentId is { } parentId)
        {
            source = source.Where(c => c.ParentId == parentId);
        }

        if (query.AuthorId is { } authorId)
        {
            source = source.Where(c => c.AuthorId == authorId);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + EscapeLike(query.Search.Trim()) + "%";
            source = source.Where(c => EF.Functions.Like(c.Title, pattern, "\\") || (c.Excerpt != null && EF.Functions.Like(c.Excerpt, pattern, "\\")));
        }

        foreach (var filter in query.FieldFilters)
        {
            source = ApplyFieldFilter(source, query, filter);
        }

        foreach (var filter in query.TermFilters)
        {
            source = await ApplyTermFilterAsync(source, filter, cancellationToken);
        }

        var total = await source.CountAsync(cancellationToken);
        if (query.OrderByField is { } fieldOrder)
        {
            source = OrderByField(source, query, fieldOrder);
        }
        else
        {
            source = query.Order switch
            {
                ContentOrder.PublishedAscending => source.OrderBy(c => c.PublishedAt ?? c.CreatedAt).ThenBy(c => c.Id),
                ContentOrder.UpdatedDescending => source.OrderByDescending(c => c.UpdatedAt).ThenByDescending(c => c.Id),
                ContentOrder.TitleAscending => source.OrderBy(c => c.Title).ThenBy(c => c.Id),
                ContentOrder.SortOrder => source.OrderBy(c => c.SortOrder).ThenBy(c => c.Title).ThenBy(c => c.Id),
                _ => source.OrderByDescending(c => c.PublishedAt ?? c.CreatedAt).ThenByDescending(c => c.Id),
            };
        }

        var rows = await source.Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        var terms = await LoadTermsAsync([.. rows.Select(static r => r.Id)], cancellationToken);
        return new ContentPage([.. rows.Select(r => Map(r, terms.GetValueOrDefault(r.Id) ?? EmptyTerms))], page, size, total);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Contents.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (row is null)
        {
            return false;
        }

        var termIds = await _db.ContentTerms.AsNoTracking().Where(l => l.ContentId == id).Select(static l => l.TermId).ToListAsync(cancellationToken);
        _db.Contents.Remove(row);
        await _db.SaveChangesAsync(cancellationToken);
        await RecountTermsAsync(termIds, cancellationToken);
        await _hooks.DoAsync(ContentHooks.Deleted.For(row.Type), new ContentRef(row.Id, row.Type), cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Revision>> RevisionsAsync(long contentId, bool includeAutosaves = false, CancellationToken cancellationToken = default)
    {
        var source = _db.ContentRevisions.AsNoTracking().Where(r => r.ContentId == contentId);
        if (!includeAutosaves)
        {
            var autosave = RevisionKindName(RevisionKind.Autosave);
            source = source.Where(r => r.Kind != autosave);
        }

        var rows = await source.OrderByDescending(static r => r.CreatedAt).ThenByDescending(static r => r.Id).ToListAsync(cancellationToken);
        return [.. rows.Select(MapRevision)];
    }

    /// <inheritdoc />
    public async Task<Revision?> GetRevisionAsync(long revisionId, CancellationToken cancellationToken = default)
    {
        var row = await _db.ContentRevisions.AsNoTracking().SingleOrDefaultAsync(r => r.Id == revisionId, cancellationToken);
        return row is null ? null : MapRevision(row);
    }

    /// <inheritdoc />
    public async Task<ContentSaveResult> RestoreAsync(long contentId, long revisionId, int version, CancellationToken cancellationToken = default)
    {
        var content = await GetAsync(contentId, cancellationToken) ?? throw new ContentNotFoundException(contentId);
        var revision = await GetRevisionAsync(revisionId, cancellationToken);
        if (revision is null || revision.ContentId != contentId)
        {
            throw new ContentNotFoundException($"修订 {revisionId} 不存在或不属于内容 {contentId}");
        }

        var draft = content.ToDraft() with
        {
            Version = version,
            Title = revision.Title,
            Excerpt = revision.Excerpt,
            Body = revision.Body,
            Fields = revision.Fields,
            AuthorId = revision.AuthorId ?? content.AuthorId,
        };
        var result = await SaveAsync(draft, cancellationToken);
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

        if (!await _db.Contents.AsNoTracking().AnyAsync(c => c.Id == id && c.Type == type.Name, cancellationToken))
        {
            throw new ContentNotFoundException(id);
        }

        var autosave = RevisionKindName(RevisionKind.Autosave);
        var authorId = draft.AuthorId;
        var row = await _db.ContentRevisions.SingleOrDefaultAsync(r => r.ContentId == id && r.Kind == autosave && r.AuthorId == authorId, cancellationToken);
        if (row is null)
        {
            row = new ContentRevisionRecord { ContentId = id, Kind = autosave, AuthorId = authorId, Title = "", Body = "{}", Fields = "{}" };
            _db.ContentRevisions.Add(row);
        }

        row.Title = draft.Title.Trim();
        row.Excerpt = string.IsNullOrWhiteSpace(draft.Excerpt) ? null : draft.Excerpt.Trim();
        row.Body = draft.Body.ToJson();
        row.Fields = SerializeFields(draft.Fields);
        row.CreatedAt = _time.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync(cancellationToken);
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
            FeaturedMediaId = row.FeaturedMediaId,
            AuthorId = row.AuthorId,
            ParentId = row.ParentId,
            SortOrder = row.SortOrder,
            Template = row.Template,
            Locale = row.Locale,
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
            Kind = row.Kind switch
            {
                "publish" => RevisionKind.Publish,
                "autosave" => RevisionKind.Autosave,
                _ => RevisionKind.Manual,
            },
            AuthorId = row.AuthorId,
            Title = row.Title,
            Excerpt = row.Excerpt,
            Body = BlockTree.Parse(row.Body),
            Fields = DeserializeFields(row.Fields),
            CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)),
        };
    }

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

    /// <summary>一批内容的术语关联：内容 ID → 分类法 → 术语 ID（按关联顺序）。</summary>
    private async Task<Dictionary<long, IReadOnlyDictionary<string, IReadOnlyList<long>>>> LoadTermsAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<long, IReadOnlyDictionary<string, IReadOnlyList<long>>>();
        if (contentIds.Count == 0)
        {
            return result;
        }

        var rows = await _db.ContentTerms.AsNoTracking()
            .Where(l => contentIds.Contains(l.ContentId))
            .Join(_db.Terms.AsNoTracking(), static l => l.TermId, static t => t.Id, static (l, t) => new { l.ContentId, l.SortOrder, t.Taxonomy, TermId = t.Id })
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
    private async Task<(IReadOnlyDictionary<string, IReadOnlyList<long>> Terms, IReadOnlyList<string> Errors)> NormalizeTermsAsync(ContentTypeDefinition type, IReadOnlyDictionary<string, IReadOnlyList<long>> submitted, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var normalized = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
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
                normalized[taxonomyName] = distinct;
            }
        }

        return (normalized, errors);
    }

    /// <summary>重算这些术语挂着的已发布内容数。</summary>
    private async Task RecountTermsAsync(IReadOnlyCollection<long> termIds, CancellationToken cancellationToken)
    {
        if (termIds.Count == 0)
        {
            return;
        }

        var published = ContentStatus.Published;
        var counts = await _db.ContentTerms.AsNoTracking()
            .Where(l => termIds.Contains(l.TermId) && _db.Contents.Any(c => c.Id == l.ContentId && c.Status == published))
            .GroupBy(static l => l.TermId)
            .Select(static g => new { TermId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(static x => x.TermId, static x => x.Count, cancellationToken);
        foreach (var termId in termIds)
        {
            var count = counts.GetValueOrDefault(termId);
            await _db.Terms.Where(t => t.Id == termId && t.Count != count).ExecuteUpdateAsync(s => s.SetProperty(static t => t.Count, count), cancellationToken);
        }
    }

    /// <summary>术语过滤翻译成关联表的子查询：先把 slug 解析成 ID（分层分类法连后代一起），再 EXISTS。一个术语都解析不到就什么都不匹配。</summary>
    private async Task<IQueryable<ContentRecord>> ApplyTermFilterAsync(IQueryable<ContentRecord> source, TermFilter filter, CancellationToken cancellationToken)
    {
        var taxonomy = _taxonomies.Find(filter.Taxonomy) ?? throw new ContentException($"分类法 {filter.Taxonomy} 没有注册");
        var taxonomyName = taxonomy.Name;
        var ids = new HashSet<long>(filter.Ids);
        if (filter.Slugs.Count > 0)
        {
            var slugs = filter.Slugs;
            ids.UnionWith(await _db.Terms.AsNoTracking().Where(t => t.Taxonomy == taxonomyName && slugs.Contains(t.Slug)).Select(static t => t.Id).ToListAsync(cancellationToken));
        }

        if (ids.Count > 0 && filter.IncludeChildren && taxonomy.Hierarchical)
        {
            var parents = await _db.Terms.AsNoTracking().Where(t => t.Taxonomy == taxonomyName && t.ParentId != null).Select(static t => new { t.Id, ParentId = t.ParentId!.Value }).ToListAsync(cancellationToken);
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

        if (ids.Count == 0)
        {
            return source.Where(static c => false);
        }

        var links = _db.ContentTerms;
        var list = ids.ToList();
        return source.Where(c => links.Any(l => l.ContentId == c.Id && list.Contains(l.TermId)));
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

    private static Dictionary<string, JsonElement> DeserializeFields(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}"
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(json, BlockTreeJsonContext.Default.DictionaryStringJsonElement) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    /// <summary>字段过滤翻译成索引表的子查询：存在一行（字段名相同、值满足比较）；「不等于」是不存在相等的行。</summary>
    [SuppressMessage("Globalization", "CA1309:使用序数字符串比较", Justification = "string.Compare 由 EF 翻译成 SQL 的比较，排序规则由数据库列决定")]
    private IQueryable<ContentRecord> ApplyFieldFilter(IQueryable<ContentRecord> source, ContentQuery query, FieldFilter filter)
    {
        var kind = ResolveIndexKind(query, filter.Field);
        var field = filter.Field;
        var index = _db.ContentFieldIndex;
        switch (kind)
        {
            case FieldIndexKind.Text:
            {
                var value = filter.Value;
                return filter.Op switch
                {
                    FieldOp.Equal => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueText == value)),
                    FieldOp.NotEqual => source.Where(c => !index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueText == value)),
                    FieldOp.Contains => Like(source, field, "%" + EscapeLike(value) + "%"),
                    FieldOp.StartsWith => Like(source, field, EscapeLike(value) + "%"),
                    FieldOp.Greater => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && string.Compare(i.ValueText, value) > 0)),
                    FieldOp.GreaterOrEqual => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && string.Compare(i.ValueText, value) >= 0)),
                    FieldOp.Less => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && string.Compare(i.ValueText, value) < 0)),
                    FieldOp.LessOrEqual => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && string.Compare(i.ValueText, value) <= 0)),
                    _ => throw new ContentException($"字段「{field}」不支持比较符 {filter.Op}"),
                };
            }

            case FieldIndexKind.Number:
            {
                if (!decimal.TryParse(filter.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                {
                    throw new ContentException($"字段「{field}」按数字索引，「{filter.Value}」不是数字");
                }

                return filter.Op switch
                {
                    FieldOp.Equal => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueNumber == value)),
                    FieldOp.NotEqual => source.Where(c => !index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueNumber == value)),
                    FieldOp.Greater => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueNumber > value)),
                    FieldOp.GreaterOrEqual => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueNumber >= value)),
                    FieldOp.Less => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueNumber < value)),
                    FieldOp.LessOrEqual => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueNumber <= value)),
                    _ => throw new ContentException($"字段「{field}」按数字索引，不支持比较符 {filter.Op}"),
                };
            }

            case FieldIndexKind.Time:
            {
                if (!DateTimeOffset.TryParse(filter.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var parsed))
                {
                    throw new ContentException($"字段「{field}」按时间索引，「{filter.Value}」不是 ISO 8601 时间");
                }

                var value = parsed.UtcDateTime;
                return filter.Op switch
                {
                    FieldOp.Equal => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueTime == value)),
                    FieldOp.NotEqual => source.Where(c => !index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueTime == value)),
                    FieldOp.Greater => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueTime > value)),
                    FieldOp.GreaterOrEqual => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueTime >= value)),
                    FieldOp.Less => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueTime < value)),
                    FieldOp.LessOrEqual => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueTime <= value)),
                    _ => throw new ContentException($"字段「{field}」按时间索引，不支持比较符 {filter.Op}"),
                };
            }

            case FieldIndexKind.Reference:
            {
                if (!long.TryParse(filter.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                {
                    throw new ContentException($"字段「{field}」按引用索引，「{filter.Value}」不是 ID");
                }

                return filter.Op switch
                {
                    FieldOp.Equal => source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueRef == value)),
                    FieldOp.NotEqual => source.Where(c => !index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueRef == value)),
                    _ => throw new ContentException($"字段「{field}」按引用索引，只支持等于与不等于"),
                };
            }

            default:
                throw new ContentException($"字段「{field}」不可查询：没有在内容类型上声明为可索引，或字段类型不可索引");
        }
    }

    private IQueryable<ContentRecord> Like(IQueryable<ContentRecord> source, string field, string pattern)
    {
        var index = _db.ContentFieldIndex;
        return source.Where(c => index.Any(i => i.ContentId == c.Id && i.Field == field && i.ValueText != null && EF.Functions.Like(i.ValueText, pattern, "\\")));
    }

    /// <summary>按字段排序：取该内容此字段索引值里最小的一个做键（多值字段按最小值），没有索引行的排在一头，再按 ID 稳定。</summary>
    private IOrderedQueryable<ContentRecord> OrderByField(IQueryable<ContentRecord> source, ContentQuery query, FieldOrder order)
    {
        var field = order.Field;
        var index = _db.ContentFieldIndex;
        return ResolveIndexKind(query, field) switch
        {
            FieldIndexKind.Text => Order(source, c => index.Where(i => i.ContentId == c.Id && i.Field == field).Min(i => i.ValueText), order.Descending),
            FieldIndexKind.Number => Order(source, c => index.Where(i => i.ContentId == c.Id && i.Field == field).Min(i => i.ValueNumber), order.Descending),
            FieldIndexKind.Time => Order(source, c => index.Where(i => i.ContentId == c.Id && i.Field == field).Min(i => i.ValueTime), order.Descending),
            FieldIndexKind.Reference => Order(source, c => index.Where(i => i.ContentId == c.Id && i.Field == field).Min(i => i.ValueRef), order.Descending),
            _ => throw new ContentException($"字段「{field}」不可排序：没有在内容类型上声明为可索引，或字段类型不可索引"),
        };
    }

    private static IOrderedQueryable<ContentRecord> Order<TKey>(IQueryable<ContentRecord> source, Expression<Func<ContentRecord, TKey>> key, bool descending) =>
        descending ? source.OrderByDescending(key).ThenByDescending(static c => c.Id) : source.OrderBy(key).ThenBy(static c => c.Id);

    /// <summary>字段过滤只对指定了类型的查询有意义：在查询的类型里找声明了该字段且可索引的定义。</summary>
    private FieldIndexKind ResolveIndexKind(ContentQuery query, string field)
    {
        if (query.Types.Count == 0)
        {
            throw new ContentException($"按字段「{field}」过滤或排序必须先指定内容类型");
        }

        foreach (var typeName in query.Types)
        {
            if (_types.Find(typeName) is { } type && _fields.IndexKindOf(type, field) is var kind && kind != FieldIndexKind.None)
            {
                return kind;
            }
        }

        return FieldIndexKind.None;
    }

    private async Task<string> SiteLocaleAsync(CancellationToken cancellationToken) =>
        _siteLocale ??= await _db.Sites.AsNoTracking().OrderBy(static s => s.Id).Select(static s => s.Locale).FirstOrDefaultAsync(cancellationToken) ?? DefaultLocale;

    /// <summary>同一类型内 slug 唯一：被占用就加 <c>-2</c>、<c>-3</c>……</summary>
    private async Task<string> EnsureUniqueSlugAsync(string type, string slug, long? excludeId, CancellationToken cancellationToken)
    {
        var baseSlug = slug.Length > DefaultSlugGenerator.MaxLength - 4 ? slug[..(DefaultSlugGenerator.MaxLength - 4)] : slug;
        var prefix = baseSlug + "-";
        var taken = await _db.Contents.AsNoTracking()
            .Where(c => c.Type == type && (c.Slug == baseSlug || c.Slug.StartsWith(prefix)) && (excludeId == null || c.Id != excludeId))
            .Select(static c => c.Slug)
            .ToListAsync(cancellationToken);
        if (taken.Count == 0 || !taken.Contains(slug, StringComparer.Ordinal))
        {
            return slug;
        }

        var used = new HashSet<string>(taken, StringComparer.Ordinal);
        for (var i = 2; ; i++)
        {
            var candidate = prefix + i.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }
}
