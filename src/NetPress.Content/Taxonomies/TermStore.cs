using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents.Fields;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;

namespace NetPress.Contents.Taxonomies;

/// <summary>
/// <see cref="ITermStore"/> 的 EF 实现，请求作用域。写入路径：校验分类法与父术语 → 生成 slug → 字段校验 → 保证 slug 唯一 →
/// <c>Term.Saving</c>（可否决）→ 并发检查并写库 → <c>Term.Saved</c>。术语的 <c>count</c> 由内容存储在保存 / 删除内容时重算。
/// </summary>
public sealed class TermStore : ITermStore
{
    private const string FallbackSlug = "term";

    private readonly NetPressDbContext _db;
    private readonly ITaxonomyRegistry _taxonomies;
    private readonly FieldValidator _fields;
    private readonly ISlugGenerator _slugs;
    private readonly IHooks _hooks;
    private readonly IObjectCache _cache;
    private readonly ILogger<TermStore> _logger;

    /// <summary>创建存储。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="taxonomies">分类法注册表。</param>
    /// <param name="fields">字段校验器。</param>
    /// <param name="slugs">slug 生成器。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="cache">对象缓存（术语变动让术语解析与内容查询失效）。</param>
    /// <param name="logger">日志。</param>
    public TermStore(NetPressDbContext db, ITaxonomyRegistry taxonomies, FieldValidator fields, ISlugGenerator slugs, IHooks hooks, IObjectCache cache, ILogger<TermStore> logger)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(taxonomies);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(slugs);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _taxonomies = taxonomies;
        _fields = fields;
        _slugs = slugs;
        _hooks = hooks;
        _cache = cache;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<TermSaveResult> SaveAsync(TermDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var taxonomy = _taxonomies.Find(draft.Taxonomy) ?? throw new ContentException($"分类法 {draft.Taxonomy} 没有注册");

        TermRecord? row = null;
        Term? before = null;
        if (draft.Id is { } id)
        {
            row = await _db.Terms.SingleOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw new ContentNotFoundException($"术语 {id} 不存在");
            if (row.Taxonomy != draft.Taxonomy)
            {
                throw new ContentException($"术语 {id} 属于分类法 {row.Taxonomy}，不能改成 {draft.Taxonomy}");
            }

            if (row.Version != draft.Version)
            {
                throw new ContentConflictException($"术语 {id} 已被别人修改（草稿里的版本号 {draft.Version} 已过时），请重新读取后再改");
            }

            before = Map(row);
        }

        var errors = new List<string>();
        var name = draft.Name.Trim();
        if (name.Length == 0)
        {
            errors.Add("术语名称不能为空");
        }

        var slug = draft.Slug?.Trim();
        if (string.IsNullOrEmpty(slug))
        {
            slug = before?.Slug ?? _slugs.Generate(name);
            if (slug.Length == 0)
            {
                slug = FallbackSlug;
            }
        }

        if (!DefaultSlugGenerator.IsValid(slug))
        {
            throw new ContentException($"slug「{slug}」不合法：不能为空，不能含空白、斜杠、?、#、%");
        }

        if (draft.ParentId is { } parentId)
        {
            if (!taxonomy.Hierarchical)
            {
                errors.Add($"分类法 {taxonomy.Name} 不分层，术语不能有父术语");
            }
            else if (draft.Id == parentId)
            {
                errors.Add("术语不能以自己为父术语");
            }
            else
            {
                var parent = await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == parentId, cancellationToken);
                if (parent is null || parent.Taxonomy != taxonomy.Name)
                {
                    errors.Add($"父术语 {parentId} 不存在或不属于分类法 {taxonomy.Name}");
                }
                else if (draft.Id is { } self && await IsDescendantAsync(taxonomy.Name, parentId, self, cancellationToken))
                {
                    errors.Add($"父术语 {parentId} 是本术语的后代，会成环");
                }
            }
        }

        var validation = _fields.Validate($"分类法 {taxonomy.Name}", taxonomy.Name, taxonomy.Fields, draft.Fields);
        errors.AddRange(validation.Errors);
        if (errors.Count > 0)
        {
            ContentLog.TermRejected(_logger, taxonomy.Name, errors.Count);
            return TermSaveResult.Rejected(errors);
        }

        draft = draft with
        {
            Name = name,
            Slug = await EnsureUniqueSlugAsync(taxonomy.Name, slug, draft.Id, cancellationToken),
            Description = string.IsNullOrWhiteSpace(draft.Description) ? null : draft.Description.Trim(),
            Fields = validation.Fields,
        };

        var saving = new TermSaving(draft, before);
        await _hooks.DoAsync(TermHooks.Saving.For(taxonomy.Name), saving, cancellationToken);
        if (saving.IsVetoed)
        {
            return TermSaveResult.Rejected(saving.VetoReasons);
        }

        draft = saving.Draft;
        if (row is null)
        {
            row = new TermRecord
            {
                Uid = Guid.CreateVersion7(),
                Taxonomy = taxonomy.Name,
                Name = draft.Name,
                Slug = draft.Slug!,
                Fields = SerializeFields(draft.Fields),
            };
            _db.Terms.Add(row);
        }
        else
        {
            row.Name = draft.Name;
            row.Slug = draft.Slug!;
            row.Fields = SerializeFields(draft.Fields);
        }

        row.Description = draft.Description;
        row.ParentId = draft.ParentId;

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ContentConflictException($"术语 {row.Id} 已被别人修改，请重新读取后再改", ex);
        }
        catch (DbUpdateException ex)
        {
            throw new ContentException($"保存术语失败：{ex.GetBaseException().Message}", ex);
        }

        var term = Map(row);
        Invalidate(term.Id, membershipChanged: before is null || before.ParentId != term.ParentId || before.Slug != term.Slug);
        ContentLog.TermSaved(_logger, term.Id, term.Taxonomy, term.Slug);
        await _hooks.DoAsync(TermHooks.Saved.For(taxonomy.Name), new TermSaved(term, before, before is null), cancellationToken);
        return TermSaveResult.Saved(term);
    }

    /// <inheritdoc />
    public async Task<Term?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
        return row is null ? null : Map(row);
    }

    /// <inheritdoc />
    public async Task<Term?> FindAsync(string taxonomy, string slug, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        var row = await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Taxonomy == taxonomy && t.Slug == slug, cancellationToken);
        return row is null ? null : Map(row);
    }

    /// <inheritdoc />
    public async Task<TermPage> QueryAsync(TermQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, TermQuery.MaxPageSize);
        var source = _db.Terms.AsNoTracking().AsQueryable();
        if (query.Taxonomy is { } taxonomy)
        {
            source = source.Where(t => t.Taxonomy == taxonomy);
        }

        if (query.TopLevel)
        {
            source = source.Where(t => t.ParentId == null);
        }
        else if (query.ParentId is { } parentId)
        {
            source = source.Where(t => t.ParentId == parentId);
        }

        if (query.Ids.Count > 0)
        {
            var ids = query.Ids;
            source = source.Where(t => ids.Contains(t.Id));
        }

        if (query.Slugs.Count > 0)
        {
            var slugs = query.Slugs;
            source = source.Where(t => slugs.Contains(t.Slug));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + EscapeLike(query.Search.Trim()) + "%";
            source = source.Where(t => EF.Functions.Like(t.Name, pattern, "\\"));
        }

        if (query.HideEmpty)
        {
            source = source.Where(t => t.Count > 0);
        }

        var total = await source.CountAsync(cancellationToken);
        source = query.Order switch
        {
            TermOrder.CountDescending => source.OrderByDescending(t => t.Count).ThenBy(t => t.Name).ThenBy(t => t.Id),
            _ => source.OrderBy(t => t.Name).ThenBy(t => t.Id),
        };
        var rows = await source.Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new TermPage([.. rows.Select(Map)], page, size, total);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Term>> DescendantsAsync(long id, CancellationToken cancellationToken = default)
    {
        var root = await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (root is null)
        {
            return [];
        }

        var taxonomy = root.Taxonomy;
        var all = await _db.Terms.AsNoTracking().Where(t => t.Taxonomy == taxonomy && t.ParentId != null).OrderBy(t => t.Name).ThenBy(t => t.Id).ToListAsync(cancellationToken);
        var byParent = all.GroupBy(static t => t.ParentId!.Value).ToDictionary(static g => g.Key, static g => g.ToList());
        var result = new List<Term>();
        var frontier = new Queue<long>();
        frontier.Enqueue(id);
        while (frontier.Count > 0)
        {
            var parent = frontier.Dequeue();
            if (!byParent.TryGetValue(parent, out var children))
            {
                continue;
            }

            foreach (var child in children)
            {
                result.Add(Map(child));
                frontier.Enqueue(child.Id);
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var row = await _db.Terms.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (row is null)
        {
            return false;
        }

        await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
        var parentId = row.ParentId;
        await _db.Terms.Where(t => t.ParentId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.ParentId, parentId), cancellationToken);

        // 被跟踪的子术语先放开：EF 对 Restrict 关系在内存里按 ClientSetNull 处理，会把刚改好的父级再清成 null
        foreach (var child in _db.ChangeTracker.Entries<TermRecord>().Where(e => e.Entity.ParentId == id).ToList())
        {
            child.State = EntityState.Detached;
        }

        _db.Terms.Remove(row);
        await _db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        Invalidate(row.Id, membershipChanged: true);
        await _hooks.DoAsync(TermHooks.Deleted.For(row.Taxonomy), new TermRef(row.Id, row.Taxonomy), cancellationToken);
        return true;
    }

    /// <summary>术语变动：解析缓存与按它过滤的查询失效；新建、改 slug、换父级或删除会改变别的术语解析到的集合，连内容查询一起失效。</summary>
    private void Invalidate(long termId, bool membershipChanged)
    {
        _cache.RemoveByTag(CacheTags.Terms);
        _cache.RemoveByTag(CacheTags.Term(termId));
        if (membershipChanged)
        {
            _cache.RemoveByTag(CacheTags.Contents);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<Term>>> ForContentAsync(long contentId, CancellationToken cancellationToken = default)
    {
        var all = await ForContentsAsync([contentId], cancellationToken);
        return all.TryGetValue(contentId, out var terms) ? terms : new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<long, IReadOnlyDictionary<string, IReadOnlyList<Term>>>> ForContentsAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentIds);
        var result = new Dictionary<long, IReadOnlyDictionary<string, IReadOnlyList<Term>>>();
        if (contentIds.Count == 0)
        {
            return result;
        }

        var rows = await _db.ContentTerms.AsNoTracking()
            .Where(l => contentIds.Contains(l.ContentId))
            .Join(_db.Terms.AsNoTracking(), static l => l.TermId, static t => t.Id, static (l, t) => new { l.ContentId, l.SortOrder, Term = t })
            .OrderBy(static x => x.ContentId).ThenBy(static x => x.Term.Taxonomy).ThenBy(static x => x.SortOrder)
            .ToListAsync(cancellationToken);

        foreach (var group in rows.GroupBy(static x => x.ContentId))
        {
            var byTaxonomy = new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal);
            foreach (var taxonomy in group.GroupBy(static x => x.Term.Taxonomy))
            {
                byTaxonomy[taxonomy.Key] = [.. taxonomy.Select(static x => Map(x.Term))];
            }

            result[group.Key] = byTaxonomy;
        }

        return result;
    }

    /// <summary>把持久化行转成术语。</summary>
    /// <param name="row">行。</param>
    /// <returns>术语。</returns>
    public static Term Map(TermRecord row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new Term
        {
            Id = row.Id,
            Uid = row.Uid,
            Taxonomy = row.Taxonomy,
            Name = row.Name,
            Slug = row.Slug,
            Description = row.Description,
            ParentId = row.ParentId,
            Fields = DeserializeFields(row.Fields),
            Count = row.Count,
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

    /// <summary><paramref name="candidate"/> 是否是 <paramref name="ancestor"/> 的后代（沿父链往上走）。</summary>
    private async Task<bool> IsDescendantAsync(string taxonomy, long candidate, long ancestor, CancellationToken cancellationToken)
    {
        var parents = await _db.Terms.AsNoTracking().Where(t => t.Taxonomy == taxonomy && t.ParentId != null).Select(static t => new { t.Id, t.ParentId }).ToDictionaryAsync(static t => t.Id, static t => t.ParentId!.Value, cancellationToken);
        var current = candidate;
        var guard = 0;
        while (parents.TryGetValue(current, out var parent) && guard++ < 10_000)
        {
            if (parent == ancestor)
            {
                return true;
            }

            current = parent;
        }

        return false;
    }

    /// <summary>同一分类法内 slug 唯一：被占用就加 <c>-2</c>、<c>-3</c>……</summary>
    private async Task<string> EnsureUniqueSlugAsync(string taxonomy, string slug, long? excludeId, CancellationToken cancellationToken)
    {
        var baseSlug = slug.Length > DefaultSlugGenerator.MaxLength - 4 ? slug[..(DefaultSlugGenerator.MaxLength - 4)] : slug;
        var prefix = baseSlug + "-";
        var taken = await _db.Terms.AsNoTracking()
            .Where(t => t.Taxonomy == taxonomy && (t.Slug == baseSlug || t.Slug.StartsWith(prefix)) && (excludeId == null || t.Id != excludeId))
            .Select(static t => t.Slug)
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
