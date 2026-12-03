using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents.Fields;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Settings;

namespace NetPress.Contents.Taxonomies;

/// <summary>
/// <see cref="ITermStore"/> 的 EF 实现，请求作用域。写入路径：校验分类法与父术语 → 生成 slug → 字段校验 → 保证 slug 唯一 →
/// <c>Term.Saving</c>（可否决）→ 并发检查并写库 → <c>Term.Saved</c>。术语的 <c>count</c> 由内容存储在保存 / 删除内容时重算。
/// 默认术语（<see cref="TaxonomyDefinition.DefaultTerm"/>）选的是哪一条记在设置 <see cref="DefaultTermsKey"/>（分类法 → 术语 ID）。
/// </summary>
public sealed partial class TermStore : ITermStore, ITermAncestryStore
{
    /// <summary>各分类法默认术语的设置键：JSON 对象，分类法名 → 术语 ID（同 WordPress 的 <c>default_category</c> / <c>default_term_{taxonomy}</c>）。</summary>
    public const string DefaultTermsKey = "netpress.default-terms";

    private const string FallbackSlug = "term";
    private static readonly TimeSpan PublishedCountsTtl = TimeSpan.FromMinutes(5);

    private readonly NetPressDbContext _db;
    private readonly ITaxonomyRegistry _taxonomies;
    private readonly FieldValidator _fields;
    private readonly ISlugGenerator _slugs;
    private readonly IHooks _hooks;
    private readonly IObjectCache _cache;
    private readonly IGroupedObjectCache? _groupedCache;
    private readonly IHttpContextAccessor? _http;
    private readonly ILogger<TermStore> _logger;
    private readonly ISettingStore? _settings;

    /// <summary>创建存储。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="taxonomies">分类法注册表。</param>
    /// <param name="fields">字段校验器。</param>
    /// <param name="slugs">slug 生成器。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="cache">对象缓存（术语变动让术语解析与内容查询失效）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="settings">设置存储（记各分类法选的默认术语）；没有时默认术语按声明的 slug 找。</param>
    public TermStore(NetPressDbContext db, ITaxonomyRegistry taxonomies, FieldValidator fields, ISlugGenerator slugs, IHooks hooks, IObjectCache cache, ILogger<TermStore> logger, ISettingStore? settings = null)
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
        _settings = settings;
    }

    /// <summary>创建支持共享祖先路径的术语存储。</summary>
    public TermStore(NetPressDbContext db, ITaxonomyRegistry taxonomies, FieldValidator fields, ISlugGenerator slugs, IHooks hooks,
        IObjectCache cache, ILogger<TermStore> logger, ISettingStore? settings, IGroupedObjectCache groupedCache, IHttpContextAccessor? http = null)
        : this(db, taxonomies, fields, slugs, hooks, cache, logger, settings)
    {
        _groupedCache = groupedCache;
        _http = http;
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
        else if (name.Length > 200)
        {
            errors.Add("术语名称不能超过 200 个字符");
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

        var validation = _fields.Validate($"分类法 {taxonomy.Name}", taxonomy.Name, taxonomy.Fields, draft.Fields, before?.Fields);
        errors.AddRange(validation.Errors);
        if (errors.Count > 0)
        {
            ContentLog.TermRejected(_logger, taxonomy.Name, errors.Count);
            return TermSaveResult.Rejected(errors);
        }

        var format = taxonomy.Name == PostFormats.Taxonomy;
        if (format)
        {
            if (PostFormats.FromSlug(slug) == PostFormats.Standard || (before is not null && before.Slug != slug))
                return TermSaveResult.Rejected(["文章形式需要已定义的固定术语别名。"]);
            if (before is null && await FindAsync(taxonomy.Name, slug, cancellationToken) is { } existing)
                return TermSaveResult.Saved(existing);
        }
        draft = draft with
        {
            Name = name,
            Slug = format ? slug : await EnsureUniqueSlugAsync(taxonomy.Name, slug, draft.Id, cancellationToken),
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
        if (format && draft.Slug != slug)
            return TermSaveResult.Rejected(["文章形式的术语别名不可修改。"]);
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

        await using var tx = draft.ParentId is not null && draft.Id is not null && _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        if (tx is not null && taxonomy.Hierarchical && draft.ParentId is { } targetParentId && draft.Id is { } selfId)
        {
            var latestParent = await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == targetParentId, cancellationToken);
            if (latestParent is null || latestParent.Taxonomy != taxonomy.Name || await IsDescendantAsync(taxonomy.Name, targetParentId, selfId, cancellationToken))
            {
                _db.Entry(row).State = EntityState.Detached;
                return TermSaveResult.Rejected([$"父术语 {targetParentId} 已变更或会成环"]);
            }
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            if (tx is not null)
            {
                await tx.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _db.Entry(row).State = EntityState.Detached;
            throw new ContentConflictException($"术语 {row.Id} 已被别人修改，请重新读取后再改", ex);
        }
        catch (DbUpdateException ex)
        {
            _db.Entry(row).State = EntityState.Detached;
            // 两个作者同时第一次选择同一形式，共用数据库唯一约束决定的那一条术语。
            if (format && before is null)
            {
                if (await FindAsync(taxonomy.Name, slug, cancellationToken) is { } winner)
                    return TermSaveResult.Saved(winner);
            }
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
            var pattern = "%" + DatabaseDialect.EscapeLike(query.Search.Trim().ToLowerInvariant()) + "%";
            source = source.Where(t => EF.Functions.Like(ContentSearchFunctions.Fold(t.Name)!, pattern, DatabaseDialect.LikeEscape));
        }

        if (query.AncestorId.HasValue || query.HideEmpty && query.IncludeEmptyAncestors)
        {
            // 只加载轻量层级一次，不逐术语查询后代或加载描述与自定义字段。
            var hierarchy = await _db.Terms.AsNoTracking().Where(term => query.Taxonomy == null || term.Taxonomy == query.Taxonomy)
                .Select(static term => new { term.Id, term.ParentId, term.Count }).ToListAsync(cancellationToken);
            if (query.AncestorId is { } ancestor)
            {
                var children = hierarchy.Where(static term => term.ParentId.HasValue).ToLookup(static term => term.ParentId!.Value, static term => term.Id);
                var descendants = new HashSet<long>();
                var pending = new Queue<long>();
                pending.Enqueue(ancestor);
                while (pending.TryDequeue(out var id))
                {
                    foreach (var child in children[id])
                    {
                        if (child != ancestor && descendants.Add(child))
                            pending.Enqueue(child);
                    }
                }
                var ids = descendants.ToArray();
                source = source.Where(term => ids.Contains(term.Id));
            }
            if (query.HideEmpty && query.IncludeEmptyAncestors)
            {
                var parents = hierarchy.ToDictionary(static term => term.Id, static term => term.ParentId);
                var nonEmptyAncestors = new HashSet<long>();
                foreach (var term in hierarchy.Where(static term => term.Count > 0))
                {
                    var parent = term.ParentId;
                    while (parent.HasValue && nonEmptyAncestors.Add(parent.Value) && parents.TryGetValue(parent.Value, out var next))
                        parent = next;
                }
                var ids = nonEmptyAncestors.ToArray();
                source = source.Where(term => term.Count > 0 || ids.Contains(term.Id));
            }
            else if (query.HideEmpty)
            {
                source = source.Where(static term => term.Count > 0);
            }
        }
        else if (query.HideEmpty)
        {
            source = source.Where(t => t.Count > 0);
        }

        if (query.Order == TermOrder.Include && query.Ids.Count > 0)
        {
            // 使用标量候选集求顺序再查当前页；避免不可移植的 SQL 数组排序或巨型 CASE 表达式。
            var available = (await source.Select(static term => term.Id).ToArrayAsync(cancellationToken)).ToHashSet();
            var ordered = query.Ids.Distinct().Where(available.Contains).ToArray();
            var offset = (long)(page - 1) * size;
            var selected = query.Unpaged ? ordered : offset >= ordered.Length ? [] : ordered.Skip((int)offset).Take(size).ToArray();
            var selectedRows = await source.Where(term => selected.Contains(term.Id)).ToDictionaryAsync(static term => term.Id, cancellationToken);
            return new TermPage([.. selected.Where(selectedRows.ContainsKey).Select(id => Map(selectedRows[id]))], query.Unpaged ? 1 : page,
                query.Unpaged ? Math.Max(ordered.Length, 1) : size, ordered.Length);
        }

        var sorted = query.Order switch
        {
            TermOrder.Id => source.OrderBy(static term => term.Id),
            TermOrder.IdDescending => source.OrderByDescending(static term => term.Id),
            TermOrder.CountDescending => source.OrderByDescending(t => t.Count).ThenBy(t => t.Name).ThenBy(t => t.Id),
            TermOrder.Count => source.OrderBy(t => t.Count).ThenBy(t => t.Name).ThenBy(t => t.Id),
            TermOrder.NameDescending => source.OrderByDescending(t => t.Name).ThenByDescending(t => t.Id),
            TermOrder.Slug => source.OrderBy(t => t.Slug).ThenBy(t => t.Id),
            TermOrder.SlugDescending => source.OrderByDescending(t => t.Slug).ThenByDescending(t => t.Id),
            TermOrder.Description => source.OrderBy(t => t.Description).ThenBy(t => t.Name).ThenBy(t => t.Id),
            TermOrder.DescriptionDescending => source.OrderByDescending(t => t.Description).ThenBy(t => t.Name).ThenBy(t => t.Id),
            _ => source.OrderBy(t => t.Name).ThenBy(t => t.Id),
        };
        if (query.Unpaged)
        {
            var allRows = await sorted.ToListAsync(cancellationToken);
            return new TermPage([.. allRows.Select(Map)], 1, Math.Max(allRows.Count, 1), allRows.Count);
        }

        // 第 1 页直接取前 size 条：未满一页即总数已确定，免去一次多余的 COUNT(*) 往返。
        if (page == 1)
        {
            var firstRows = await sorted.Take(size).ToListAsync(cancellationToken);
            var firstTotal = firstRows.Count < size ? firstRows.Count : await source.CountAsync(cancellationToken);
            return new TermPage([.. firstRows.Select(Map)], 1, size, firstTotal);
        }

        var total = await source.CountAsync(cancellationToken);
        if ((long)(page - 1) * size >= total)
        {
            return new TermPage([], page, size, total);
        }

        var rows = await sorted.Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new TermPage([.. rows.Select(Map)], page, size, total);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<long, int>> PublishedCountsAsync(string taxonomy, bool includeDescendants = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        var aggregateDescendants = includeDescendants && _taxonomies.Find(taxonomy)?.Hierarchical == true;
        if (!aggregateDescendants)
        {
            return await ComputePublishedCountsAsync(taxonomy, aggregateDescendants: false, cancellationToken);
        }

        // 活跃事务内绕过共享缓存，避免缓存未提交计数或掩盖事务内改动。
        if (_db.Database.CurrentTransaction is not null)
        {
            return await ComputePublishedCountsAsync(taxonomy, aggregateDescendants: true, cancellationToken);
        }

        var cacheKey = $"terms:published-counts:{taxonomy}:desc";
        return await _cache.GetOrCreateAsync<IReadOnlyDictionary<long, int>>(
            cacheKey,
            async ct => await ComputePublishedCountsAsync(taxonomy, aggregateDescendants: true, ct),
            [CacheTags.Terms, CacheTags.AnyType],
            PublishedCountsTtl,
            cancellationToken);
    }

    private async Task<IReadOnlyDictionary<long, int>> ComputePublishedCountsAsync(string taxonomy, bool aggregateDescendants, CancellationToken cancellationToken)
    {
        var terms = await _db.Terms.AsNoTracking().Where(term => term.Taxonomy == taxonomy)
            .Select(term => new { term.Id, term.ParentId, term.Count }).ToListAsync(cancellationToken);
        var result = terms.ToDictionary(static term => term.Id, static term => term.Count);
        if (!aggregateDescendants)
            return result.AsReadOnly();
        var parents = terms.ToDictionary(static term => term.Id, static term => term.ParentId);
        var totals = terms.Where(term => term.ParentId.HasValue && parents.ContainsKey(term.ParentId.Value))
            .Select(static term => term.ParentId!.Value).Distinct().ToDictionary(static id => id, static _ => new HashSet<long>());
        if (totals.Count == 0)
            return result.AsReadOnly();
        var ancestors = terms.ToDictionary(static term => term.Id, term =>
        {
            var path = new List<long>();
            var seen = new HashSet<long>();
            long? id = term.Id;
            while (id.HasValue && seen.Add(id.Value) && parents.TryGetValue(id.Value, out var parent))
            {
                if (totals.ContainsKey(id.Value))
                    path.Add(id.Value);
                id = parent;
            }
            return path;
        });
        // 只取关联主键，不加载正文；每个祖先使用集合，父子同时关联同一篇文章也不会重复计数。
        var links = _db.ContentTerms.AsNoTracking()
            .Where(link => _db.Contents.Any(content => content.Id == link.ContentId && content.Status == ContentStatus.Published))
            .Join(_db.Terms.AsNoTracking().Where(term => term.Taxonomy == taxonomy), static link => link.TermId, static term => term.Id,
                static (link, _) => new { link.TermId, link.ContentId }).AsAsyncEnumerable();
        await foreach (var link in links.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (!ancestors.TryGetValue(link.TermId, out var path))
                continue;
            foreach (var id in path)
                totals[id].Add(link.ContentId);
        }
        foreach (var (id, contentIds) in totals)
            result[id] = contentIds.Count;
        return result.AsReadOnly();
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
        var visited = new HashSet<long> { id };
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
                if (visited.Add(child.Id))
                {
                    result.Add(Map(child));
                    frontier.Enqueue(child.Id);
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var existing = await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (existing is null)
        {
            return false;
        }

        // 默认术语不能删；删别的时，只挂着这一条的内容改挂默认术语（同 WordPress wp_delete_term）
        long? fallback = null;
        if (_taxonomies.Find(existing.Taxonomy) is { DefaultTerm: not null } taxonomy)
        {
            var current = await DefaultAsync(taxonomy.Name, cancellationToken);
            if (current?.Id == id)
            {
                throw new ContentException($"「{existing.Name}」是默认{ItemLabel(taxonomy)}，不能删除。");
            }

            fallback = current?.Id;
        }

        var row = await _db.Terms.SingleAsync(t => t.Id == id, cancellationToken);
        await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
        var parentId = row.ParentId;
        await _db.Terms.Where(t => t.ParentId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.ParentId, parentId), cancellationToken);

        // 被跟踪的子术语先放开：EF 对 Restrict 关系在内存里按 ClientSetNull 处理，会把刚改好的父级再清成 null
        foreach (var child in _db.ChangeTracker.Entries<TermRecord>().Where(e => e.Entity.ParentId == id).ToList())
        {
            child.State = EntityState.Detached;
        }

        var reassignedPublished = fallback is { } defaultId ? await ReassignToDefaultAsync(row.Taxonomy, id, defaultId, cancellationToken) : 0;
        _db.Terms.Remove(row);
        await _db.SaveChangesAsync(cancellationToken);
        if (reassignedPublished > 0)
        {
            await _db.Terms.Where(t => t.Id == fallback!.Value)
                .ExecuteUpdateAsync(s => s.SetProperty(static t => t.Count, t => t.Count + reassignedPublished), cancellationToken);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        Invalidate(row.Id, membershipChanged: true);
        await _hooks.DoAsync(TermHooks.Deleted.For(row.Taxonomy), new TermRef(row.Id, row.Taxonomy), cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task<Term?> DefaultAsync(string taxonomy, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        if (_taxonomies.Find(taxonomy) is not { DefaultTerm: { } declared })
        {
            return null;
        }

        // 设置里选的那一条还在就用它
        if (await ChosenDefaultAsync(taxonomy, cancellationToken) is { } chosenId
            && await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == chosenId && t.Taxonomy == taxonomy, cancellationToken) is { } chosen)
        {
            return Map(chosen);
        }

        // 没选过（新站点、这个版本之前的站点）或选的那条不在了：按声明的 slug 找，找不到按站点语言的名称建
        var row = await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Taxonomy == taxonomy && t.Slug == declared.Slug, cancellationToken);
        if (row is null)
        {
            // 安装时 Shell 可能已经可用，站点行里的语言仍未写入。
            var locale = await _db.Sites.AsNoTracking().OrderBy(static s => s.Id).Select(static s => s.Locale).FirstOrDefaultAsync(cancellationToken);
            if (locale is null)
                return null;

            var name = declared.NameFor(locale);
            try
            {
                var created = await SaveAsync(new TermDraft(taxonomy) { Name = name, Slug = declared.Slug }, cancellationToken);
                if (created.Term is { } term && term.Slug == declared.Slug)
                {
                    await RememberDefaultAsync(taxonomy, term.Id, cancellationToken);
                    ContentLog.DefaultTermCreated(_logger, term.Id, taxonomy, term.Slug);
                    return term;
                }

                if (created.Term is { } duplicate)
                {
                    // 并发：别的请求刚建了同 slug 的那条，自己这条拿到了 -2 后缀，删掉
                    await _db.Terms.Where(t => t.Id == duplicate.Id).ExecuteDeleteAsync(cancellationToken);
                    DetachTerms(e => e.Entity.Id == duplicate.Id);
                    Invalidate(duplicate.Id, membershipChanged: true);
                }
            }
            catch (ContentException)
            {
                // 并发建同一条撞了唯一索引：没写进去的那条放开，下面再找一次（只放开术语，调用方跟踪的别的行不动）
                DetachTerms(static e => e.State == EntityState.Added);
            }

            row = await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Taxonomy == taxonomy && t.Slug == declared.Slug, cancellationToken);
            if (row is null)
            {
                return null;
            }
        }

        await RememberDefaultAsync(taxonomy, row.Id, cancellationToken);
        return Map(row);
    }

    /// <inheritdoc />
    public async Task SetDefaultAsync(string taxonomy, long termId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        if (_taxonomies.Find(taxonomy) is not { DefaultTerm: not null })
        {
            throw new ContentException($"分类法 {taxonomy} 没有默认术语");
        }

        if (!await _db.Terms.AsNoTracking().AnyAsync(t => t.Id == termId && t.Taxonomy == taxonomy, cancellationToken))
        {
            throw new ContentException($"术语 {termId} 不存在或不属于分类法 {taxonomy}");
        }

        await RememberDefaultAsync(taxonomy, termId, cancellationToken);
    }

    private void DetachTerms(Func<Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<TermRecord>, bool> predicate)
    {
        foreach (var entry in _db.ChangeTracker.Entries<TermRecord>().Where(predicate).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>短语里用的名词（「默认分类」里的「分类」）。</summary>
    private static string ItemLabel(TaxonomyDefinition taxonomy) =>
        NetPress.Localization.I18n.Source[taxonomy.ItemLabel.Length > 0 ? taxonomy.ItemLabel : taxonomy.Label.Length > 0 ? taxonomy.Label : taxonomy.Name].Value;

    /// <summary>设置里记的默认术语 ID。</summary>
    private async Task<long?> ChosenDefaultAsync(string taxonomy, CancellationToken cancellationToken)
    {
        if (_settings is null)
        {
            return null;
        }

        var stored = await _settings.GetAsync(DefaultTermsKey, cancellationToken);
        return stored is { ValueKind: JsonValueKind.Object } map && map.TryGetProperty(taxonomy, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) ? id : null;
    }

    /// <summary>把默认术语记进设置（值没变就不写）。</summary>
    private async Task RememberDefaultAsync(string taxonomy, long termId, CancellationToken cancellationToken)
    {
        if (_settings is null)
        {
            return;
        }

        var stored = await _settings.GetAsync(DefaultTermsKey, cancellationToken);
        var map = new SortedDictionary<string, long>(StringComparer.Ordinal);
        if (stored is { ValueKind: JsonValueKind.Object } existing)
        {
            foreach (var property in existing.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt64(out var id))
                {
                    map[property.Name] = id;
                }
            }
        }

        if (map.TryGetValue(taxonomy, out var current) && current == termId)
        {
            return;
        }

        map[taxonomy] = termId;
        using var buffer = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, id) in map)
            {
                writer.WriteNumber(name, id);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        await _settings.SaveAsync(DefaultTermsKey, document.RootElement.Clone(), cancellationToken: cancellationToken);
    }

    /// <summary>删一个术语前：同一分类法里只挂着它的内容改挂默认术语。返回改挂内容中已发布的数量。</summary>
    private async Task<int> ReassignToDefaultAsync(string taxonomy, long termId, long defaultId, CancellationToken cancellationToken)
    {
        var linked = await _db.ContentTerms.AsNoTracking().Where(l => l.TermId == termId).Select(static l => l.ContentId).ToListAsync(cancellationToken);
        if (linked.Count == 0)
        {
            return 0;
        }

        var stillTagged = await _db.ContentTerms.AsNoTracking()
            .Where(l => linked.Contains(l.ContentId) && l.TermId != termId)
            .Join(_db.Terms.AsNoTracking().Where(t => t.Taxonomy == taxonomy), static l => l.TermId, static t => t.Id, static (l, _) => l.ContentId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var orphans = linked.Except(stillTagged).ToList();
        if (orphans.Count == 0)
        {
            return 0;
        }

        foreach (var contentId in orphans)
        {
            _db.ContentTerms.Add(new ContentTermRecord { ContentId = contentId, TermId = defaultId, SortOrder = 0 });
        }

        var published = ContentStatus.Published;
        return await _db.Contents.AsNoTracking().CountAsync(c => orphans.Contains(c.Id) && c.Status == published, cancellationToken);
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
    private Task<string> EnsureUniqueSlugAsync(string taxonomy, string slug, long? excludeId, CancellationToken cancellationToken)
    {
        var slugs = _db.Terms.Where(t => t.Taxonomy == taxonomy && (excludeId == null || t.Id != excludeId)).Select(static t => t.Slug);
        return UniqueSlug.FindAsync(slugs, slug, cancellationToken);
    }
}
