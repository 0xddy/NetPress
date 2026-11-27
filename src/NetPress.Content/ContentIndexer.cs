using Microsoft.EntityFrameworkCore;
using NetPress.Caching;
using NetPress.Contents.Fields;
using NetPress.Data;
using NetPress.Data.Entities;

namespace NetPress.Contents;

/// <summary><see cref="IContentIndexer"/> 的实现：按 ID 分批读取（每批 200 条）并在事务外计算索引值，再逐条短事务行锁核对版本后重写索引行；做完让该类型的查询缓存失效。</summary>
public sealed class ContentIndexer : IContentIndexer
{
    private const int BatchSize = 200;

    private readonly NetPressDbContext _db;
    private readonly IContentTypeRegistry _types;
    private readonly FieldValidator _fields;
    private readonly IObjectCache _cache;

    /// <summary>创建回填器。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="fields">字段校验器（算索引值）。</param>
    /// <param name="cache">对象缓存。</param>
    public ContentIndexer(NetPressDbContext db, IContentTypeRegistry types, FieldValidator fields, IObjectCache cache)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(cache);
        _db = db;
        _types = types;
        _fields = fields;
        _cache = cache;
    }

    /// <inheritdoc />
    public async Task<int> ReindexAsync(string type, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        var definition = _types.Find(type) ?? throw new ContentException($"内容类型 {type} 没有注册");
        var typeName = definition.Name;
        var processed = 0;
        var lastId = 0L;
        while (true)
        {
            var batch = await _db.Contents.AsNoTracking()
                .Where(c => c.Type == typeName && c.Id > lastId)
                .OrderBy(static c => c.Id)
                .Take(BatchSize)
                .Select(static c => new { c.Id, c.Version, c.Fields })
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            var prepared = batch.Select(item => (
                item.Id,
                item.Version,
                Rows: _fields.IndexValues(definition, ContentStore.DeserializeFields(item.Fields)).ToList()
            )).ToList();

            foreach (var item in prepared)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
                if (!await _db.LockContentForAutosaveAsync(item.Id, typeName, cancellationToken))
                {
                    continue;
                }

                var currentVersion = await _db.Contents.AsNoTracking()
                    .Where(c => c.Id == item.Id && c.Type == typeName)
                    .Select(static c => (int?)c.Version)
                    .SingleOrDefaultAsync(cancellationToken);
                if (currentVersion != item.Version)
                {
                    // 快照后内容已被并发保存，保存方已写入新索引；跳过避免旧快照覆盖新索引。
                    continue;
                }

                await _db.ContentFieldIndex.Where(i => i.ContentId == item.Id).ExecuteDeleteAsync(cancellationToken);
                foreach (var (field, value) in item.Rows)
                {
                    _db.ContentFieldIndex.Add(new ContentFieldIndexRecord
                    {
                        ContentId = item.Id,
                        Type = typeName,
                        Field = field,
                        ValueText = value.Text,
                        ValueNumber = value.Number,
                        ValueTime = value.Time?.UtcDateTime,
                        ValueRef = value.Reference,
                    });
                }

                await _db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                foreach (var entry in _db.ChangeTracker.Entries<ContentFieldIndexRecord>().ToList())
                {
                    entry.State = EntityState.Detached;
                }

                processed++;
            }

            lastId = batch[^1].Id;
        }

        _cache.RemoveByTag(CacheTags.Type(typeName));
        _cache.RemoveByTag(CacheTags.AnyType);
        return processed;
    }
}
