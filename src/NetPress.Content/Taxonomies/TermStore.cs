using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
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
public sealed partial class TermStore : ITermStore, ITermAncestryStore, ITermBatchStore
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
        TrackedTermSnapshot? trackedSnapshot = null;
        if (draft.Id is { } id)
        {
            var existingEntry = _db.ChangeTracker.Entries<TermRecord>().FirstOrDefault(e => e.Entity.Id == id);
            if (existingEntry is { State: EntityState.Deleted })
            {
                throw new ContentNotFoundException($"术语 {id} 已在当前上下文中标记删除");
            }

            row = await _db.Terms.SingleOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw new ContentNotFoundException($"术语 {id} 不存在");
            if (existingEntry is not null)
            {
                trackedSnapshot = TrackedTermSnapshot.Capture(existingEntry);
            }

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

        // 在修改或跟踪实体之前先计算索引投影，避免插件字段类型抛错时把脏实体留在当前作用域 ChangeTracker。
        var hasIndexedFields = taxonomy.Fields.Any(static f => f.Indexed);
        List<(string Field, FieldIndexValue Value)>? indexRows = hasIndexedFields ? _fields.IndexValues(taxonomy, draft.Fields).ToList() : null;
        var syncIndex = hasIndexedFields && (before is not null || indexRows!.Count > 0);
        var needsTx = syncIndex || (draft.ParentId is not null && draft.Id is not null);
        List<TermFieldIndexRecord>? addedIndexRecords = null;

        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? ownedTx = null;
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? ambientTx = null;
        string? savepoint = null;
        NetPressDbContext.VersionStampSnapshot? versionStamps = null;
        try
        {
            if (needsTx)
            {
                if (_db.Database.CurrentTransaction is { } current)
                {
                    ambientTx = current;
                    if (current.SupportsSavepoints)
                    {
                        var candidate = $"np_term_{Guid.NewGuid():N}";
                        await current.CreateSavepointAsync(candidate, cancellationToken);
                        savepoint = candidate;
                    }
                }
                else
                {
                    ownedTx = await _db.Database.BeginTransactionAsync(cancellationToken);
                }
            }

            if (needsTx && taxonomy.Hierarchical && draft.ParentId is { } targetParentId && draft.Id is { } selfId)
            {
                var latestParent = await _db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == targetParentId, cancellationToken);
                if (latestParent is null || latestParent.Taxonomy != taxonomy.Name || await IsDescendantAsync(taxonomy.Name, targetParentId, selfId, cancellationToken))
                {
                    if (savepoint is not null)
                    {
                        await ambientTx!.ReleaseSavepointAsync(savepoint, cancellationToken);
                        savepoint = null;
                    }

                    if (row is not null && trackedSnapshot is null)
                    {
                        _db.Entry(row).State = EntityState.Detached;
                    }

                    return TermSaveResult.Rejected([$"父术语 {targetParentId} 已变更或会成环"]);
                }
            }

            if (before is not null && syncIndex)
            {
                // 更新带索引字段的分类法时先锁术语主行并直接读最新已提交版本，再以写锁删除旧索引行，
                // 避免 MySQL REPEATABLE READ 快照读漏删并发回填的新索引，也避免 SQLite 数值转换比较误跳过重写。
                var currentVersion = await _db.LockTermForUpdateAsync(row!.Id, taxonomy.Name, cancellationToken)
                    ?? throw new ContentNotFoundException($"术语 {row.Id} 不存在");
                if (currentVersion != before.Version)
                {
                    throw new ContentConflictException($"术语 {row.Id} 已被别人修改，请重新读取后再改");
                }

                await _db.TermFieldIndex.Where(i => i.TermId == row.Id).ExecuteDeleteAsync(cancellationToken);
            }

            if (row is null)
            {
                row = new TermRecord
                {
                    Uid = Guid.CreateVersion7(),
                    Taxonomy = taxonomy.Name,
                    Name = draft.Name,
                    Slug = draft.Slug!,
                    Fields = SerializeFields(draft.Fields),
                    Description = draft.Description,
                    ParentId = draft.ParentId,
                };
                _db.Terms.Add(row);
            }
            else
            {
                row.Name = draft.Name;
                row.Slug = draft.Slug!;
                row.Fields = SerializeFields(draft.Fields);
                row.Description = draft.Description;
                row.ParentId = draft.ParentId;
            }

            if (syncIndex && indexRows!.Count > 0)
            {
                addedIndexRecords = new List<TermFieldIndexRecord>(indexRows.Count);
                foreach (var (field, value) in indexRows)
                {
                    var record = new TermFieldIndexRecord
                    {
                        TermId = before is null ? 0 : row.Id,
                        Term = before is null ? row : null,
                        Taxonomy = taxonomy.Name,
                        Field = field,
                        ValueText = NormalizeIndexText(value.Text),
                        ValueNumber = value.Number,
                        ValueTime = value.Time?.UtcDateTime,
                        ValueRef = value.Reference,
                    };
                    addedIndexRecords.Add(record);
                    _db.TermFieldIndex.Add(record);
                }
            }

            // 术语与索引行合并为单次延迟保存，提交或释放保存点成功后再 AcceptAllChanges；
            // 若提交或保存点释放失败，按本次加戳的精确三元组回退版本号，不污染外层调用方在同一 DbContext 上尚未提交的实体。
            versionStamps = await _db.SaveChangesDeferredAsync(cancellationToken);

            if (ownedTx is not null)
            {
                await ownedTx.CommitAsync(cancellationToken);
            }
            else if (savepoint is not null)
            {
                await ambientTx!.ReleaseSavepointAsync(savepoint, cancellationToken);
                savepoint = null;
            }

            _db.ChangeTracker.AcceptAllChanges();
            DetachRecords(addedIndexRecords);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            try
            {
                await RollbackAsync(ownedTx, ambientTx, savepoint);
            }
            finally
            {
                DetachFailedSave(row, trackedSnapshot, addedIndexRecords, versionStamps);
            }

            throw new ContentConflictException($"术语 {row?.Id ?? draft.Id} 已被别人修改，请重新读取后再改", ex);
        }
        catch (DbUpdateException ex)
        {
            try
            {
                await RollbackAsync(ownedTx, ambientTx, savepoint);
            }
            finally
            {
                DetachFailedSave(row, trackedSnapshot, addedIndexRecords, versionStamps);
            }

            // 已回滚本次写入后再查并发创建的 post-format，绝不会返回本次未提交/已回滚的行。
            if (format && before is null)
            {
                if (await FindAsync(taxonomy.Name, slug, cancellationToken) is { } winner)
                    return TermSaveResult.Saved(winner);
            }

            throw new ContentException($"保存术语失败：{ex.GetBaseException().Message}", ex);
        }
        catch
        {
            try
            {
                await RollbackAsync(ownedTx, ambientTx, savepoint);
            }
            finally
            {
                DetachFailedSave(row, trackedSnapshot, addedIndexRecords, versionStamps);
            }

            throw;
        }
        finally
        {
            if (ownedTx is not null)
            {
                await ownedTx.DisposeAsync();
            }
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
        if (query.Order == TermOrder.Include && query.OrderByField is not null)
        {
            throw new ContentException("按字段排序不能与 TermOrder.Include 同时使用");
        }

        TaxonomyDefinition? taxonomyDefinition = null;
        if (query.FieldFilters.Count > 0 || query.OrderByField is not null)
        {
            var fieldName = query.FieldFilters.Count > 0 ? query.FieldFilters[0].Field : query.OrderByField!.Field;
            if (string.IsNullOrWhiteSpace(query.Taxonomy))
            {
                throw new ContentException($"按字段「{fieldName}」过滤或排序必须先指定分类法");
            }

            taxonomyDefinition = _taxonomies.Find(query.Taxonomy) ?? throw new ContentException($"分类法 {query.Taxonomy} 没有注册");
        }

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

        if (taxonomyDefinition is not null && query.FieldFilters.Count > 0)
        {
            foreach (var filter in query.FieldFilters)
            {
                source = source.Where(TermFieldPredicate(taxonomyDefinition, filter));
            }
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

        var sorted = query.OrderByField is { } fieldOrder
            ? OrderByField(source, taxonomyDefinition!, fieldOrder)
            : query.Order switch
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

    internal static Dictionary<string, JsonElement> DeserializeFields(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}"
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(json, BlockTreeJsonContext.Default.DictionaryStringJsonElement) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    internal static string? NormalizeIndexText(string? value) =>
        value is { Length: > 500 } ? value[..500] : value;

    private static async Task RollbackAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? ownedTx,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? ambientTx,
        string? savepoint)
    {
        if (ownedTx is not null)
        {
            await ownedTx.RollbackAsync(CancellationToken.None);
        }
        else if (savepoint is not null && ambientTx is not null)
        {
            await ambientTx.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            await ambientTx.ReleaseSavepointAsync(savepoint, CancellationToken.None);
        }
    }

    private void DetachFailedSave(
        TermRecord? row,
        TrackedTermSnapshot? trackedSnapshot,
        List<TermFieldIndexRecord>? addedIndexRecords,
        NetPressDbContext.VersionStampSnapshot? versionStamps)
    {
        // 先按本次实际加戳的条目精准恢复版本三元组，再恢复目标术语字段与清理本次新增的索引行。
        versionStamps?.Revert();

        if (row is not null)
        {
            var entry = _db.Entry(row);
            if (trackedSnapshot is { } snapshot)
            {
                // 目标术语进入 SaveAsync 前已由调用方跟踪：恢复本次写入前状态，保留调用方在该行上的其他挂起改动。
                snapshot.Restore(entry);
            }
            else
            {
                entry.State = EntityState.Detached;
            }
        }

        DetachRecords(addedIndexRecords);
    }

    private readonly record struct TrackedTermSnapshot(
        EntityState State,
        string Name,
        bool NameModified,
        string Slug,
        bool SlugModified,
        string Fields,
        bool FieldsModified,
        string? Description,
        bool DescriptionModified,
        long? ParentId,
        bool ParentIdModified,
        DateTime UpdatedAt,
        bool UpdatedAtModified,
        int Version,
        int VersionOriginal,
        bool VersionModified)
    {
        public static TrackedTermSnapshot Capture(EntityEntry<TermRecord> entry)
        {
            var entity = entry.Entity;
            var versionProp = entry.Property(nameof(TermRecord.Version));
            return new TrackedTermSnapshot(
                entry.State,
                entity.Name,
                entry.Property(nameof(TermRecord.Name)).IsModified,
                entity.Slug,
                entry.Property(nameof(TermRecord.Slug)).IsModified,
                entity.Fields,
                entry.Property(nameof(TermRecord.Fields)).IsModified,
                entity.Description,
                entry.Property(nameof(TermRecord.Description)).IsModified,
                entity.ParentId,
                entry.Property(nameof(TermRecord.ParentId)).IsModified,
                entity.UpdatedAt,
                entry.Property(nameof(TermRecord.UpdatedAt)).IsModified,
                entity.Version,
                versionProp.OriginalValue is int original ? original : entity.Version,
                versionProp.IsModified);
        }

        public void Restore(EntityEntry<TermRecord> entry)
        {
            var entity = entry.Entity;
            entity.Name = Name;
            entity.Slug = Slug;
            entity.Fields = Fields;
            entity.Description = Description;
            entity.ParentId = ParentId;
            entity.UpdatedAt = UpdatedAt;
            entity.Version = Version;
            entry.Property(nameof(TermRecord.Version)).OriginalValue = VersionOriginal;

            if (State == EntityState.Modified)
            {
                entry.Property(nameof(TermRecord.Name)).IsModified = NameModified;
                entry.Property(nameof(TermRecord.Slug)).IsModified = SlugModified;
                entry.Property(nameof(TermRecord.Fields)).IsModified = FieldsModified;
                entry.Property(nameof(TermRecord.Description)).IsModified = DescriptionModified;
                entry.Property(nameof(TermRecord.ParentId)).IsModified = ParentIdModified;
                entry.Property(nameof(TermRecord.UpdatedAt)).IsModified = UpdatedAtModified;
                entry.Property(nameof(TermRecord.Version)).IsModified = VersionModified;
            }
            else
            {
                entry.State = State;
            }
        }
    }

    private void DetachRecords(List<TermFieldIndexRecord>? records)
    {
        if (records is null)
        {
            return;
        }

        foreach (var record in records)
        {
            _db.Entry(record).State = EntityState.Detached;
        }
    }

    /// <summary>按术语字段索引表过滤：按匹配术语 ID 集合过滤，避免多值字段产生重复行或影响计数。</summary>
    [SuppressMessage("Globalization", "CA1309:使用序数字符串比较", Justification = "string.Compare 由 EF 翻译成 SQL 的比较，排序规则由数据库列决定")]
    private Expression<Func<TermRecord, bool>> TermFieldPredicate(TaxonomyDefinition taxonomy, FieldFilter filter)
    {
        var field = filter.Field;
        var taxonomyName = taxonomy.Name;
        var kind = _fields.IndexKindOf(taxonomy, field);
        var index = _db.TermFieldIndex.Where(i => i.Taxonomy == taxonomyName && i.Field == field);
        Expression<Func<TermFieldIndexRecord, bool>> matches;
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
                throw new ContentException($"字段「{field}」不可查询：没有在分类法 {taxonomy.Name} 上声明为可索引，或字段类型不可索引");
        }

        var ids = index.Where(matches).Select(static i => i.TermId);
        return filter.Op == FieldOp.NotEqual ? row => !ids.Contains(row.Id) : row => ids.Contains(row.Id);
    }

    /// <summary>按术语字段排序：多值取最小值，升降序均缺失值排在末尾，同值按术语 ID 升序稳定排序。</summary>
    private IOrderedQueryable<TermRecord> OrderByField(IQueryable<TermRecord> rows, TaxonomyDefinition taxonomy, FieldOrder order)
    {
        var taxonomyName = taxonomy.Name;
        var field = order.Field;
        var index = _db.TermFieldIndex;
        return _fields.IndexKindOf(taxonomy, field) switch
        {
            FieldIndexKind.Text => OrderByIndexed(
                rows,
                t => index.Any(i => i.TermId == t.Id && i.Taxonomy == taxonomyName && i.Field == field && i.ValueText != null) ? 0 : 1,
                t => index.Where(i => i.TermId == t.Id && i.Taxonomy == taxonomyName && i.Field == field).Min(i => i.ValueText),
                order.Descending),
            FieldIndexKind.Number => OrderByIndexed(
                rows,
                t => index.Any(i => i.TermId == t.Id && i.Taxonomy == taxonomyName && i.Field == field && i.ValueNumber != null) ? 0 : 1,
                t => index.Where(i => i.TermId == t.Id && i.Taxonomy == taxonomyName && i.Field == field).Min(i => i.ValueNumber),
                order.Descending),
            FieldIndexKind.Time => OrderByIndexed(
                rows,
                t => index.Any(i => i.TermId == t.Id && i.Taxonomy == taxonomyName && i.Field == field && i.ValueTime != null) ? 0 : 1,
                t => index.Where(i => i.TermId == t.Id && i.Taxonomy == taxonomyName && i.Field == field).Min(i => i.ValueTime),
                order.Descending),
            FieldIndexKind.Reference => OrderByIndexed(
                rows,
                t => index.Any(i => i.TermId == t.Id && i.Taxonomy == taxonomyName && i.Field == field && i.ValueRef != null) ? 0 : 1,
                t => index.Where(i => i.TermId == t.Id && i.Taxonomy == taxonomyName && i.Field == field).Min(i => i.ValueRef),
                order.Descending),
            _ => throw new ContentException($"字段「{field}」不可排序：没有在分类法 {taxonomy.Name} 上声明为可索引，或字段类型不可索引"),
        };
    }

    private static IOrderedQueryable<TermRecord> OrderByIndexed<TKey>(
        IQueryable<TermRecord> rows,
        Expression<Func<TermRecord, int>> missingFlag,
        Expression<Func<TermRecord, TKey>> key,
        bool descending) =>
        descending
            ? rows.OrderBy(missingFlag).ThenByDescending(key).ThenBy(static t => t.Id)
            : rows.OrderBy(missingFlag).ThenBy(key).ThenBy(static t => t.Id);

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
