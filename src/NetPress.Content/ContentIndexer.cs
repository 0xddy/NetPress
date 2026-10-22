using Microsoft.EntityFrameworkCore;
using NetPress.Caching;
using NetPress.Contents.Fields;
using NetPress.Data;
using NetPress.Data.Entities;

namespace NetPress.Contents;

/// <summary><see cref="IContentIndexer"/> 的实现：按 ID 分批（每批 200 条）整体重写一个内容类型的字段索引行，每批一个事务；做完让该类型的查询缓存失效。</summary>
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
                .Select(static c => new { c.Id, c.Fields })
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            var ids = batch.Select(static b => b.Id).ToList();
            await using (var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null)
            {
                await _db.ContentFieldIndex.Where(i => ids.Contains(i.ContentId)).ExecuteDeleteAsync(cancellationToken);
                foreach (var item in batch)
                {
                    foreach (var (field, value) in _fields.IndexValues(definition, ContentStore.DeserializeFields(item.Fields)))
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
                }

                await _db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }

            _db.ChangeTracker.Clear();
            processed += batch.Count;
            lastId = ids[^1];
        }

        _cache.RemoveByTag(CacheTags.Type(typeName));
        _cache.RemoveByTag(CacheTags.AnyType);
        return processed;
    }
}
