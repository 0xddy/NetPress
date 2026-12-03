using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NetPress.Caching;
using NetPress.Contents.Fields;
using NetPress.Data;
using NetPress.Data.Entities;

namespace NetPress.Contents.Taxonomies;

/// <summary><see cref="ITermIndexer"/> 的实现：按 ID 分批读取（每批 200 条）并在事务外计算索引值，再逐条短事务行锁核对版本后重写索引行；做完让术语缓存失效。</summary>
public sealed class TermIndexer : ITermIndexer
{
    private const int BatchSize = 200;

    private readonly NetPressDbContext _db;
    private readonly ITaxonomyRegistry _taxonomies;
    private readonly FieldValidator _fields;
    private readonly IObjectCache _cache;

    /// <summary>创建回填器。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="taxonomies">分类法注册表。</param>
    /// <param name="fields">字段校验器（算索引值）。</param>
    /// <param name="cache">对象缓存。</param>
    public TermIndexer(NetPressDbContext db, ITaxonomyRegistry taxonomies, FieldValidator fields, IObjectCache cache)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(taxonomies);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(cache);
        _db = db;
        _taxonomies = taxonomies;
        _fields = fields;
        _cache = cache;
    }

    /// <inheritdoc />
    public async Task<int> ReindexAsync(string taxonomy, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        var definition = _taxonomies.Find(taxonomy) ?? throw new ContentException($"分类法 {taxonomy} 没有注册");
        var taxonomyName = definition.Name;
        var processed = 0;
        var lastId = 0L;
        try
        {
            while (true)
            {
                var batch = await _db.Terms.AsNoTracking()
                    .Where(t => t.Taxonomy == taxonomyName && t.Id > lastId)
                    .OrderBy(static t => t.Id)
                    .Take(BatchSize)
                    .Select(static t => new { t.Id, t.Version, t.Fields })
                    .ToListAsync(cancellationToken);
                if (batch.Count == 0)
                {
                    break;
                }

                var prepared = batch.Select(item => (
                    item.Id,
                    item.Version,
                    Rows: _fields.IndexValues(definition, TermStore.DeserializeFields(item.Fields)).ToList()
                )).ToList();

                foreach (var item in prepared)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    IDbContextTransaction? ownedTx = null;
                    IDbContextTransaction? ambientTx = null;
                    string? savepoint = null;
                    try
                    {
                        if (_db.Database.CurrentTransaction is { } current)
                        {
                            ambientTx = current;
                            if (current.SupportsSavepoints)
                            {
                                var candidate = $"np_term_idx_{Guid.NewGuid():N}";
                                await current.CreateSavepointAsync(candidate, cancellationToken);
                                savepoint = candidate;
                            }
                        }
                        else
                        {
                            ownedTx = await _db.Database.BeginTransactionAsync(cancellationToken);
                        }

                        var currentVersion = await _db.LockTermForUpdateAsync(item.Id, taxonomyName, cancellationToken);
                        if (currentVersion != item.Version)
                        {
                            // 快照后术语已删除或被并发保存，保存方已写入新索引；跳过避免旧快照覆盖新索引。
                            if (savepoint is not null)
                            {
                                await ambientTx!.ReleaseSavepointAsync(savepoint, cancellationToken);
                                savepoint = null;
                            }

                            continue;
                        }

                        await _db.TermFieldIndex.Where(i => i.TermId == item.Id).ExecuteDeleteAsync(cancellationToken);
                        if (item.Rows.Count > 0)
                        {
                            // 直接 SQL 写入索引行，不触发 SaveChanges/AcceptAllChanges，避免附带提交调用方上下文里的无关待保存实体。
                            var records = new List<TermFieldIndexRecord>(item.Rows.Count);
                            foreach (var (field, value) in item.Rows)
                            {
                                records.Add(new TermFieldIndexRecord
                                {
                                    TermId = item.Id,
                                    Taxonomy = taxonomyName,
                                    Field = field,
                                    ValueText = TermStore.NormalizeIndexText(value.Text),
                                    ValueNumber = value.Number,
                                    ValueTime = value.Time?.UtcDateTime,
                                    ValueRef = value.Reference,
                                });
                            }

                            await _db.InsertTermFieldIndexAsync(records, cancellationToken);
                        }

                        if (ownedTx is not null)
                        {
                            await ownedTx.CommitAsync(cancellationToken);
                        }
                        else if (savepoint is not null)
                        {
                            await ambientTx!.ReleaseSavepointAsync(savepoint, cancellationToken);
                            savepoint = null;
                        }

                        processed++;
                    }
                    catch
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

                        throw;
                    }
                    finally
                    {
                        if (ownedTx is not null)
                        {
                            await ownedTx.DisposeAsync();
                        }
                    }
                }

                lastId = batch[^1].Id;
            }
        }
        finally
        {
            if (processed > 0)
            {
                _cache.RemoveByTag(CacheTags.Terms);
            }
        }

        return processed;
    }
}
