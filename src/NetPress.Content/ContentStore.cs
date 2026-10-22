using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;

namespace NetPress.Contents;

/// <summary>
/// <see cref="IContentStore"/> 的 EF 实现，请求作用域。写入路径：校验类型与状态 → 生成 slug → <c>Content.Normalize</c> →
/// 保证 slug 唯一 → <c>Content.Saving</c>（可否决）→ 并发检查并写库 → <c>Content.Saved</c> / <c>StatusChanged</c> / <c>Published</c>。
/// </summary>
public sealed class ContentStore : IContentStore
{
    private const string FallbackSlug = "untitled";
    private const string DefaultLocale = "zh-CN";

    private readonly NetPressDbContext _db;
    private readonly IContentTypeRegistry _types;
    private readonly ISlugGenerator _slugs;
    private readonly IHooks _hooks;
    private readonly TimeProvider _time;
    private readonly ILogger<ContentStore> _logger;
    private string? _siteLocale;

    /// <summary>创建存储。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="slugs">slug 生成器。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="logger">日志。</param>
    public ContentStore(NetPressDbContext db, IContentTypeRegistry types, ISlugGenerator slugs, IHooks hooks, TimeProvider timeProvider, ILogger<ContentStore> logger)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(slugs);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _types = types;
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
        if (!ContentStatus.IsKnown(draft.Status))
        {
            throw new ContentException($"状态「{draft.Status}」未知");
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

        draft = draft with { Slug = await EnsureUniqueSlugAsync(type.Name, draft.Slug!, draft.Id, cancellationToken) };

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
        row.AuthorId = draft.AuthorId;
        row.ParentId = draft.ParentId;
        row.SortOrder = draft.SortOrder;
        row.Template = draft.Template;
        row.PublishedAt = publishedAt?.UtcDateTime;

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ContentConflictException($"内容 {row.Id} 已被别人修改，请重新读取后再改", ex);
        }
        catch (DbUpdateException ex)
        {
            throw new ContentException($"保存内容失败：{ex.GetBaseException().Message}", ex);
        }

        var content = Map(row);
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

        return ContentSaveResult.Saved(content);
    }

    /// <inheritdoc />
    public async Task<Content?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Contents.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        return row is null ? null : Map(row);
    }

    /// <inheritdoc />
    public async Task<Content?> FindAsync(string type, string slug, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        var row = await _db.Contents.AsNoTracking().SingleOrDefaultAsync(c => c.Type == type && c.Slug == slug, cancellationToken);
        return row is null ? null : Map(row);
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

        var total = await source.CountAsync(cancellationToken);
        source = query.Order switch
        {
            ContentOrder.PublishedAscending => source.OrderBy(c => c.PublishedAt ?? c.CreatedAt).ThenBy(c => c.Id),
            ContentOrder.UpdatedDescending => source.OrderByDescending(c => c.UpdatedAt).ThenByDescending(c => c.Id),
            ContentOrder.TitleAscending => source.OrderBy(c => c.Title).ThenBy(c => c.Id),
            ContentOrder.SortOrder => source.OrderBy(c => c.SortOrder).ThenBy(c => c.Title).ThenBy(c => c.Id),
            _ => source.OrderByDescending(c => c.PublishedAt ?? c.CreatedAt).ThenByDescending(c => c.Id),
        };

        var rows = await source.Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new ContentPage([.. rows.Select(Map)], page, size, total);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Contents.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (row is null)
        {
            return false;
        }

        _db.Contents.Remove(row);
        await _db.SaveChangesAsync(cancellationToken);
        await _hooks.DoAsync(ContentHooks.Deleted.For(row.Type), new ContentRef(row.Id, row.Type), cancellationToken);
        return true;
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

    private static string SerializeFields(IReadOnlyDictionary<string, JsonElement> fields) =>
        fields.Count == 0 ? "{}" : JsonSerializer.Serialize(new Dictionary<string, JsonElement>(fields), BlockTreeJsonContext.Default.DictionaryStringJsonElement);

    private static Dictionary<string, JsonElement> DeserializeFields(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}"
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(json, BlockTreeJsonContext.Default.DictionaryStringJsonElement) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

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
