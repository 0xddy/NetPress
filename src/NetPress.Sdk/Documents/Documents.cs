using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Documents;

/// <summary>文档存储里的一条记录。</summary>
/// <typeparam name="T">文档类型。</typeparam>
/// <param name="Collection">集合。</param>
/// <param name="Key">键。</param>
/// <param name="Document">文档。</param>
/// <param name="UpdatedAt">最近写入时间。</param>
public sealed record DocumentEntry<T>(string Collection, string Key, T Document, DateTimeOffset UpdatedAt)
    where T : class;

/// <summary>按索引字段查集合里的文档。</summary>
public sealed class DocumentQuery
{
    /// <summary>索引字段名（登记时声明的）；空则不按字段过滤。</summary>
    public string? Field { get; set; }

    /// <summary>字段值相等。</summary>
    public string? EqualTo { get; set; }

    /// <summary>字段值前缀。</summary>
    public string? StartsWith { get; set; }

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; set; } = 1;

    /// <summary>每页条数（1–200）。</summary>
    public int PageSize { get; set; } = 50;

    /// <summary>按最近写入时间倒序（默认）还是按键正序。</summary>
    public bool OrderByKey { get; set; }
}

/// <summary>
/// 插件文档存储（相当于插件自己的小型 JSON 表，不用建表与迁移）：按（插件, 集合, 键）存一份 JSON，
/// 登记时可声明最多三个索引字段（从文档里取字符串），按它们过滤。数据随插件卸载（选择删除数据时）一起删除。
/// </summary>
/// <typeparam name="T">文档类型；用源生成的 <see cref="JsonTypeInfo{T}"/> 序列化。</typeparam>
public interface IDocumentStore<T>
    where T : class
{
    /// <summary>读一条。</summary>
    /// <param name="collection">集合。</param>
    /// <param name="key">键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>文档；没有为 <see langword="null"/>。</returns>
    Task<T?> GetAsync(string collection, string key, CancellationToken cancellationToken = default);

    /// <summary>写一条（存在就覆盖）。</summary>
    /// <param name="collection">集合。</param>
    /// <param name="key">键。</param>
    /// <param name="document">文档。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task SaveAsync(string collection, string key, T document, CancellationToken cancellationToken = default);

    /// <summary>删一条。</summary>
    /// <param name="collection">集合。</param>
    /// <param name="key">键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并删除。</returns>
    Task<bool> DeleteAsync(string collection, string key, CancellationToken cancellationToken = default);

    /// <summary>查一页。</summary>
    /// <param name="collection">集合。</param>
    /// <param name="query">条件；空为全部。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>这一页的记录。</returns>
    Task<IReadOnlyList<DocumentEntry<T>>> QueryAsync(string collection, DocumentQuery? query = null, CancellationToken cancellationToken = default);

    /// <summary>集合里的条数（可带条件）。</summary>
    /// <param name="collection">集合。</param>
    /// <param name="query">条件；空为全部。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>条数。</returns>
    Task<int> CountAsync(string collection, DocumentQuery? query = null, CancellationToken cancellationToken = default);
}

/// <summary>文档类型的索引声明：最多三个字段，每个给名字与取值函数。</summary>
/// <typeparam name="T">文档类型。</typeparam>
public sealed class DocumentIndexes<T>
    where T : class
{
    /// <summary>索引上限。</summary>
    public const int MaxIndexes = 3;

    private readonly List<(string Name, Func<T, string?> Selector)> _fields = [];

    /// <summary>已声明的索引。</summary>
    public IReadOnlyList<(string Name, Func<T, string?> Selector)> Fields => _fields;

    /// <summary>声明一个索引字段。</summary>
    /// <param name="name">字段名（查询时用）。</param>
    /// <param name="selector">从文档取值；<see langword="null"/> 表示没有值。</param>
    /// <returns>自身。</returns>
    public DocumentIndexes<T> Add(string name, Func<T, string?> selector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(selector);
        if (_fields.Count >= MaxIndexes)
        {
            throw new InvalidOperationException($"文档索引最多 {MaxIndexes} 个");
        }

        if (_fields.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"索引 {name} 已声明");
        }

        _fields.Add((name, selector));
        return this;
    }

    /// <summary>字段名对应的槽位（0–2）；没有为 -1。</summary>
    /// <param name="name">字段名。</param>
    /// <returns>槽位。</returns>
    public int SlotOf(string name) => _fields.FindIndex(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>由数据层提供：按插件创建文档存储。插件不直接用它，用 <see cref="DocumentStoreServiceCollectionExtensions.AddDocumentStore{T}"/>。</summary>
public interface IDocumentStoreFactory
{
    /// <summary>创建某个插件、某个文档类型的存储。</summary>
    /// <typeparam name="T">文档类型。</typeparam>
    /// <param name="pluginId">插件 ID（数据归属）。</param>
    /// <param name="typeInfo">序列化信息。</param>
    /// <param name="indexes">索引声明。</param>
    /// <returns>存储。</returns>
    IDocumentStore<T> Create<T>(string pluginId, JsonTypeInfo<T> typeInfo, DocumentIndexes<T> indexes)
        where T : class;
}

/// <summary>在 <see cref="Plugin.ConfigureServices"/> 里登记文档存储。</summary>
public static class DocumentStoreServiceCollectionExtensions
{
    /// <summary>
    /// 登记 <see cref="IDocumentStore{T}"/>（请求作用域）：<c>services.AddDocumentStore(context, MyJsonContext.Default.Signup, i =&gt; i.Add("email", s =&gt; s.Email))</c>。
    /// </summary>
    /// <typeparam name="T">文档类型。</typeparam>
    /// <param name="services">服务集合。</param>
    /// <param name="plugin">当前插件（数据记在它名下）。</param>
    /// <param name="typeInfo">源生成的序列化信息。</param>
    /// <param name="indexes">索引声明；空为没有索引。</param>
    /// <returns>服务集合。</returns>
    public static IServiceCollection AddDocumentStore<T>(this IServiceCollection services, PluginContext plugin, JsonTypeInfo<T> typeInfo, Action<DocumentIndexes<T>>? indexes = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(typeInfo);
        var declared = new DocumentIndexes<T>();
        indexes?.Invoke(declared);
        services.AddScoped(sp => sp.GetRequiredService<IDocumentStoreFactory>().Create(plugin.Id, typeInfo, declared));
        return services;
    }
}
