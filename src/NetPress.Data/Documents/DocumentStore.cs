using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.EntityFrameworkCore;
using NetPress.Data.Entities;
using NetPress.Documents;

namespace NetPress.Data.Documents;

/// <summary><see cref="IDocumentStoreFactory"/> 的 EF 实现（请求作用域）。</summary>
public sealed class DocumentStoreFactory(NetPressDbContext db, IDatabaseProvider? provider = null) : IDocumentStoreFactory
{
    /// <inheritdoc />
    public IDocumentStore<T> Create<T>(string pluginId, JsonTypeInfo<T> typeInfo, DocumentIndexes<T> indexes)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(indexes);
        return new DocumentStore<T>(db, pluginId, typeInfo, indexes, provider);
    }
}

/// <summary>一个插件、一种文档的存储。</summary>
/// <typeparam name="T">文档类型。</typeparam>
internal sealed class DocumentStore<T>(NetPressDbContext db, string pluginId, JsonTypeInfo<T> typeInfo, DocumentIndexes<T> indexes, IDatabaseProvider? provider) : IDocumentStore<T>
    where T : class
{
    private const int MaxKeyLength = 200;

    public async Task<T?> GetAsync(string collection, string key, CancellationToken cancellationToken = default)
    {
        Check(collection, key);
        var json = await db.Documents.AsNoTracking()
            .Where(d => d.PluginId == pluginId && d.Collection == collection && d.Key == key)
            .Select(static d => d.Json)
            .FirstOrDefaultAsync(cancellationToken);
        return json is null ? null : JsonSerializer.Deserialize(json, typeInfo);
    }

    public async Task SaveAsync(string collection, string key, T document, CancellationToken cancellationToken = default)
    {
        Check(collection, key);
        ArgumentNullException.ThrowIfNull(document);
        // 先完成插件提供的序列化和索引取值，失败时不能把半成品留给下一次 SaveChanges。
        var json = JsonSerializer.Serialize(document, typeInfo);
        var fields = indexes.Fields;
        var index1 = fields.Count > 0 ? Truncate(fields[0].Selector(document)) : null;
        var index2 = fields.Count > 1 ? Truncate(fields[1].Selector(document)) : null;
        var index3 = fields.Count > 2 ? Truncate(fields[2].Selector(document)) : null;
        var row = await db.Documents.FirstOrDefaultAsync(d => d.PluginId == pluginId && d.Collection == collection && d.Key == key, cancellationToken);
        var inserted = row is null;
        if (row is null)
        {
            row = new DocumentRecord { PluginId = pluginId, Collection = collection, Key = key, Json = "" };
            db.Documents.Add(row);
        }

        row.Json = json;
        row.Index1 = index1;
        row.Index2 = index2;
        row.Index3 = index3;
        try
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (inserted && provider?.IsUniqueViolation(ex) == true)
            {
                db.Entry(row).State = EntityState.Detached;
                row = await db.Documents.FirstOrDefaultAsync(d => d.PluginId == pluginId && d.Collection == collection && d.Key == key, cancellationToken);
                if (row is null)
                    throw;
                row.Json = json;
                row.Index1 = index1;
                row.Index2 = index2;
                row.Index3 = index3;
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        finally
        {
            // 每次保存重新读取数据库，避免旧快照漏写，也避免批量操作累积跟踪实体。
            if (row is not null)
                db.Entry(row).State = EntityState.Detached;
        }
    }

    public async Task<bool> DeleteAsync(string collection, string key, CancellationToken cancellationToken = default)
    {
        Check(collection, key);
        using var _ = PublicOutputRevisionTables.IsOperationalDocument(pluginId, collection, key)
            ? RevisionSuppressionScope.SuppressPublic()
            : default;
        return await db.Documents.Where(d => d.PluginId == pluginId && d.Collection == collection && d.Key == key).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<DocumentEntry<T>>> QueryAsync(string collection, DocumentQuery? query = null, CancellationToken cancellationToken = default)
    {
        Check(collection, "_");
        query ??= new DocumentQuery();
        var rows = Filter(collection, query);
        rows = query.OrderByKey ? rows.OrderBy(static d => d.Key) : rows.OrderByDescending(static d => d.UpdatedAt).ThenBy(static d => d.Id);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);
        var page = Math.Max(1, query.Page);
        var items = await rows.AsNoTracking().Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var result = new List<DocumentEntry<T>>(items.Count);
        foreach (var item in items)
        {
            if (JsonSerializer.Deserialize(item.Json, typeInfo) is { } document)
            {
                result.Add(new DocumentEntry<T>(item.Collection, item.Key, document, new DateTimeOffset(item.UpdatedAt, TimeSpan.Zero)));
            }
        }

        return result;
    }

    public Task<int> CountAsync(string collection, DocumentQuery? query = null, CancellationToken cancellationToken = default)
    {
        Check(collection, "_");
        return Filter(collection, query ?? new DocumentQuery()).CountAsync(cancellationToken);
    }

    private IQueryable<DocumentRecord> Filter(string collection, DocumentQuery query)
    {
        var rows = db.Documents.Where(d => d.PluginId == pluginId && d.Collection == collection);
        if (query.Field is not { Length: > 0 } field)
        {
            return rows;
        }

        var slot = indexes.SlotOf(field);
        if (slot < 0)
        {
            throw new ArgumentException($"文档没有声明索引字段「{field}」", nameof(query));
        }

        if (query.EqualTo is { } equalTo)
        {
            rows = slot switch
            {
                0 => rows.Where(d => d.Index1 == equalTo),
                1 => rows.Where(d => d.Index2 == equalTo),
                _ => rows.Where(d => d.Index3 == equalTo),
            };
        }

        if (query.StartsWith is { Length: > 0 } prefix)
        {
            rows = slot switch
            {
                0 => rows.Where(d => d.Index1 != null && d.Index1.StartsWith(prefix)),
                1 => rows.Where(d => d.Index2 != null && d.Index2.StartsWith(prefix)),
                _ => rows.Where(d => d.Index3 != null && d.Index3.StartsWith(prefix)),
            };
        }

        return rows;
    }

    private static string? Truncate(string? value) => value is null ? null : value.Length <= MaxKeyLength ? value : value[..MaxKeyLength];

    private static void Check(string collection, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collection);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (collection.Length > 100 || key.Length > MaxKeyLength)
        {
            throw new ArgumentException("集合名最长 100、键最长 200");
        }
    }
}
