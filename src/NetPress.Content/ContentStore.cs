using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Contents.Fields;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;

namespace NetPress.Contents;

/// <summary>
/// <see cref="IContentStore"/> 的 EF 实现，请求作用域。写入路径：校验类型与状态 → 生成 slug → <c>Content.Normalize</c> →
/// 字段校验与归一化、区块树清洗 → 保证 slug 唯一 → <c>Content.Saving</c>（可否决）→ 并发检查并写库（内容行与字段索引行同一事务）→
/// <c>Content.Saved</c> / <c>StatusChanged</c> / <c>Published</c>。字段校验不通过按「被拒绝」返回，原因列在 <see cref="ContentSaveResult.Messages"/>。
/// </summary>
public sealed class ContentStore : IContentStore
{
    private const string FallbackSlug = "untitled";
    private const string DefaultLocale = "zh-CN";

    private readonly NetPressDbContext _db;
    private readonly IContentTypeRegistry _types;
    private readonly IContentStatusRegistry _statuses;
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
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(blockSanitizer);
        ArgumentNullException.ThrowIfNull(slugs);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _types = types;
        _statuses = statuses;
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
        if (validation.Errors.Count > 0)
        {
            ContentLog.FieldsRejected(_logger, type.Name, validation.Errors.Count);
            return ContentSaveResult.Rejected(validation.Errors);
        }

        draft = draft with
        {
            Fields = validation.Fields,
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
        row.AuthorId = draft.AuthorId;
        row.ParentId = draft.ParentId;
        row.SortOrder = draft.SortOrder;
        row.Template = draft.Template;
        row.PublishedAt = publishedAt?.UtcDateTime;

        var indexRows = _fields.IndexValues(type, draft.Fields).ToList();
        try
        {
            // 内容行与索引行同一事务：先存内容拿到 ID，再整体替换该内容的索引行
            await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
            await _db.SaveChangesAsync(cancellationToken);
            if (before is not null)
            {
                var contentId = row.Id;
                await _db.ContentFieldIndex.Where(i => i.ContentId == contentId).ExecuteDeleteAsync(cancellationToken);
            }

            if (indexRows.Count > 0)
            {
                foreach (var (field, value) in indexRows)
                {
                    _db.ContentFieldIndex.Add(new ContentFieldIndexRecord
                    {
                        ContentId = row.Id,
                        Type = type.Name,
                        Field = field,
                        ValueText = value.Text,
                        ValueNumber = value.Number,
                        ValueTime = value.Time?.UtcDateTime,
                        ValueRef = value.Reference,
                    });
                }

                await _db.SaveChangesAsync(cancellationToken);

                // 索引行只写不读：写完就不再跟踪，免得下次整体替换或删内容时跟踪器按旧行级联、与库里对不上
                foreach (var entry in _db.ChangeTracker.Entries<ContentFieldIndexRecord>().ToList())
                {
                    entry.State = EntityState.Detached;
                }
            }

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

        foreach (var filter in query.FieldFilters)
        {
            source = ApplyFieldFilter(source, query, filter);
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
